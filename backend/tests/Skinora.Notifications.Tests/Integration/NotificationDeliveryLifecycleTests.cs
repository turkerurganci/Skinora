using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Skinora.Notifications;
using Skinora.Notifications.Application.Channels;
using Skinora.Notifications.Application.EventHandlers;
using Skinora.Notifications.Application.Notifications;
using Skinora.Notifications.Application.Templates;
using Skinora.Notifications.Domain.Entities;
using Skinora.Notifications.Infrastructure.Channels;
using Skinora.Notifications.Infrastructure.DeliveryJobs;
using Skinora.Notifications.Infrastructure.Persistence;
using Skinora.Notifications.Resources;
using Skinora.Notifications.Tests.TestSupport;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Notifications;
using Skinora.Shared.Persistence;
using Skinora.Shared.Tests.Integration;
using Skinora.Users.Domain.Entities;
using Skinora.Users.Infrastructure.Persistence;

namespace Skinora.Notifications.Tests.Integration;

/// <summary>
/// T172e — a delivery row is never lost and never sent twice: the job is
/// enqueued after the producer's commit (nothing on rollback / failed save), a
/// job that runs before the commit does not swallow the delivery, the sweeper
/// re-queues never-attempted rows and closes too-old ones unsent, and user
/// notifications and admin e-mails take the same path.
/// </summary>
public class NotificationDeliveryLifecycleTests : IntegrationTestBase
{
    static NotificationDeliveryLifecycleTests()
    {
        UsersModuleDbRegistration.RegisterUsersModule();
        NotificationsModuleDbRegistration.RegisterNotificationsModule();
    }

    private const string UserEmail = "user@example.com";
    private const string AdminEmail = "admin@example.com";

    private User _user = null!;
    private User _admin = null!;

    private readonly FakeBackgroundJobScheduler _scheduler = new();
    private readonly SpyNotificationChannelHandler _email = new(NotificationChannel.EMAIL);
    private readonly SpyNotificationDeliveryObserver _observer = new();

    protected override async Task SeedAsync(AppDbContext context)
    {
        _user = new User
        {
            Id = Guid.NewGuid(),
            SteamId = "76561198000000401",
            SteamDisplayName = "LifecycleUser",
            PreferredLanguage = "en",
        };
        _admin = new User
        {
            Id = Guid.NewGuid(),
            SteamId = "76561198000000402",
            SteamDisplayName = "LifecycleAdmin",
            PreferredLanguage = "en",
        };
        context.Set<User>().AddRange(_user, _admin);
        context.Set<UserNotificationPreference>().AddRange(
            new UserNotificationPreference
            {
                Id = Guid.NewGuid(),
                UserId = _user.Id,
                Channel = NotificationChannel.EMAIL,
                IsEnabled = true,
                ExternalId = UserEmail,
                VerifiedAt = DateTime.UtcNow,
            },
            new UserNotificationPreference
            {
                Id = Guid.NewGuid(),
                UserId = _admin.Id,
                Channel = NotificationChannel.EMAIL,
                IsEnabled = true,
                ExternalId = AdminEmail,
                VerifiedAt = DateTime.UtcNow,
            });
        await context.SaveChangesAsync();
    }

    // ---- helpers ----

    private AppDbContext CreateEnqueueingContext() =>
        DeliveryEnqueueTestSupport.CreateContext(ConnectionString, _scheduler);

    private static NotificationDispatcher CreateDispatcher(AppDbContext context)
    {
        var services = new ServiceCollection();
        services.AddLocalization();
        services.AddLogging();
        var localizer = services.BuildServiceProvider()
            .GetRequiredService<IStringLocalizer<NotificationTemplates>>();

        return new NotificationDispatcher(
            context,
            new ResxNotificationTemplateResolver(localizer, NullLogger<ResxNotificationTemplateResolver>.Instance),
            new RecordingNotificationRealtimePublisher(),
            NotificationChannelAvailability.FromConfiguration(_ => null),
            NullLogger<NotificationDispatcher>.Instance);
    }

    private Task DispatchToUserAsync(AppDbContext context) =>
        CreateDispatcher(context).DispatchAsync(
            new NotificationRequest
            {
                UserId = _user.Id,
                Type = NotificationType.BUYER_ACCEPTED,
                Parameters = new Dictionary<string, string> { ["BuyerName"] = "B" },
            },
            CancellationToken.None);

    /// <summary>Runs a delivery job on its own context, as a Hangfire worker would.</summary>
    private async Task RunJobAsync(Guid deliveryId, int attemptNumber = 1)
    {
        await using var context = CreateContext();
        await CreateJob(context).RunAsync(deliveryId, attemptNumber, CancellationToken.None);
    }

    private NotificationDeliveryJob CreateJob(AppDbContext context)
    {
        var services = new ServiceCollection();
        services.AddLocalization();
        services.AddLogging();
        var localizer = services.BuildServiceProvider()
            .GetRequiredService<IStringLocalizer<NotificationTemplates>>();

        return new NotificationDeliveryJob(
            context,
            new List<INotificationChannelHandler>
            {
                _email,
                new LoggingTelegramNotificationChannelHandler(NullLogger<LoggingTelegramNotificationChannelHandler>.Instance),
            },
            new ResxNotificationTemplateResolver(localizer, NullLogger<ResxNotificationTemplateResolver>.Instance),
            new SpyNotificationAdminAlertSink(),
            new FakeBackgroundJobScheduler(),
            _observer,
            NullLogger<NotificationDeliveryJob>.Instance);
    }

    private async Task<NotificationDeliverySweepResult> SweepAsync(
        TimeSpan elapsed,
        FakeBackgroundJobScheduler? scheduler = null,
        DbCommandInterceptor? racer = null,
        DateTimeOffset? at = null)
    {
        await using var context = racer is null
            ? CreateContext()
            : new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlServer(ConnectionString)
                .AddInterceptors(racer)
                .Options);
        var sweep = new NotificationDeliverySweepJob(
            context,
            scheduler ?? _scheduler,
            _observer,
            new NotificationDeliverySweepOptions(),
            new FakeTimeProvider(at ?? DateTimeOffset.UtcNow.Add(elapsed)),
            NullLogger<NotificationDeliverySweepJob>.Instance);
        return await sweep.RunAsync(CancellationToken.None);
    }

    /// <summary>A committed PENDING row whose job was lost (saved without the interceptor).</summary>
    private async Task<Guid> AddOrphanRowAsync(Action<NotificationDelivery>? shape = null)
    {
        await using var context = CreateContext();
        var notification = new Notification
        {
            Id = Guid.NewGuid(),
            UserId = _user.Id,
            Type = NotificationType.PAYMENT_WINDOW_OPEN,
            Title = "t",
            Body = "b",
        };
        var delivery = new NotificationDelivery
        {
            Id = Guid.NewGuid(),
            NotificationId = notification.Id,
            Channel = NotificationChannel.EMAIL,
            TargetExternalId = UserEmail,
            Status = DeliveryStatus.PENDING,
            AttemptCount = 0,
        };
        shape?.Invoke(delivery);
        context.AddRange(notification, delivery);
        await context.SaveChangesAsync();
        return delivery.Id;
    }

    private async Task<NotificationDelivery> ReloadAsync(Guid id)
    {
        await using var verify = CreateContext();
        return await verify.Set<NotificationDelivery>().AsNoTracking().SingleAsync(d => d.Id == id);
    }

    // ---- enqueue after commit ----

    [Fact]
    [Trait("Category", "Integration")]
    public async Task JobRunningBeforeCommit_FindsNoRow_ThenThePostCommitJobSendsOnce()
    {
        // The T172 rehearsal race: a worker picks the job up before the outbox
        // batch has committed. Pre-T172e that job was the only one — dropped.
        await using var producer = CreateEnqueueingContext();
        await DispatchToUserAsync(producer);
        var deliveryId = producer.ChangeTracker.Entries<NotificationDelivery>().Single().Entity.Id;

        await RunJobAsync(deliveryId); // before the commit
        Assert.Empty(_email.Sends);
        Assert.Equal(1, _observer.RowMissingCount);
        Assert.Empty(_scheduler.EnqueuedCalls);

        await producer.SaveChangesAsync();

        var enqueued = DeliveryEnqueueTestSupport.DeliveryIds(_scheduler.EnqueuedCalls);
        Assert.Equal(new[] { deliveryId }, enqueued);
        await RunJobAsync(enqueued[0]);

        var sent = Assert.Single(_email.Sends);
        Assert.Equal(UserEmail, sent.Target);
        var row = await ReloadAsync(deliveryId);
        Assert.Equal(DeliveryStatus.SENT, row.Status);
        Assert.Equal(1, row.AttemptCount);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task ExplicitTransaction_EnqueuesOnlyAtCommit()
    {
        await using var producer = CreateEnqueueingContext();
        await using var tx = await producer.Database.BeginTransactionAsync();
        await DispatchToUserAsync(producer);
        await producer.SaveChangesAsync();

        Assert.Empty(_scheduler.EnqueuedCalls); // written, not committed

        await tx.CommitAsync();

        Assert.Single(DeliveryEnqueueTestSupport.DeliveryIds(_scheduler.EnqueuedCalls));
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task RolledBackTransaction_EnqueuesNothing_SendsNothing_LeavesNothingToSweep()
    {
        await using (var producer = CreateEnqueueingContext())
        {
            await using var tx = await producer.Database.BeginTransactionAsync();
            await DispatchToUserAsync(producer);
            await producer.SaveChangesAsync();
            await tx.RollbackAsync();
        }

        Assert.Empty(_scheduler.EnqueuedCalls);
        await using (var verify = CreateContext())
        {
            Assert.Empty(await verify.Set<NotificationDelivery>().ToListAsync());
        }

        var result = await SweepAsync(TimeSpan.FromMinutes(5));
        Assert.Equal(0, result.Requeued);
        Assert.Empty(_scheduler.EnqueuedCalls);
        Assert.Empty(_email.Sends);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task TransactionDisposedWithoutCommit_ItsRowsAreNotEnqueuedByALaterCommit()
    {
        // EF raises no "rolled back" event when a transaction is disposed
        // without Commit/Rollback; the next transaction on the same context
        // must not carry the discarded ids into its commit.
        await using var producer = CreateEnqueueingContext();
        Guid discardedId;
        await using (var abandoned = await producer.Database.BeginTransactionAsync())
        {
            await DispatchToUserAsync(producer);
            discardedId = producer.ChangeTracker.Entries<NotificationDelivery>().Single().Entity.Id;
            await producer.SaveChangesAsync();
        }

        producer.ChangeTracker.Clear();
        await using (var next = await producer.Database.BeginTransactionAsync())
        {
            await DispatchToUserAsync(producer);
            await producer.SaveChangesAsync();
            await next.CommitAsync();
        }

        var enqueued = DeliveryEnqueueTestSupport.DeliveryIds(_scheduler.EnqueuedCalls);
        var committedId = Assert.Single(enqueued);
        Assert.NotEqual(discardedId, committedId);
        await using var verify = CreateContext();
        Assert.False(await verify.Set<NotificationDelivery>().AnyAsync(d => d.Id == discardedId));
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task FailedSave_EnqueuesNothing()
    {
        await using var producer = CreateEnqueueingContext();
        await DispatchToUserAsync(producer);
        // A delivery pointing at a notification that does not exist breaks the
        // whole save (FK) — the valid row rolls back with it.
        producer.Set<NotificationDelivery>().Add(new NotificationDelivery
        {
            Id = Guid.NewGuid(),
            NotificationId = Guid.NewGuid(),
            Channel = NotificationChannel.TELEGRAM,
            TargetExternalId = "1",
            Status = DeliveryStatus.PENDING,
        });

        await Assert.ThrowsAsync<DbUpdateException>(() => producer.SaveChangesAsync());

        Assert.Empty(_scheduler.EnqueuedCalls);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task FailedSave_ThenALaterSuccessfulSaveOnTheSameContext_DoesNotEnqueueTheFailedRows()
    {
        await using var producer = CreateEnqueueingContext();
        await DispatchToUserAsync(producer);
        producer.Set<NotificationDelivery>().Add(new NotificationDelivery
        {
            Id = Guid.NewGuid(),
            NotificationId = Guid.NewGuid(),
            Channel = NotificationChannel.TELEGRAM,
            TargetExternalId = "1",
            Status = DeliveryStatus.PENDING,
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => producer.SaveChangesAsync());

        // The caller gives up on that unit of work and saves something unrelated.
        producer.ChangeTracker.Clear();
        producer.Set<Notification>().Add(new Notification
        {
            Id = Guid.NewGuid(),
            UserId = _user.Id,
            Type = NotificationType.PAYMENT_WINDOW_OPEN,
            Title = "t",
            Body = "b",
        });
        await producer.SaveChangesAsync();

        Assert.Empty(_scheduler.EnqueuedCalls);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task UpdatingAnExistingPendingRow_DoesNotEnqueueAnotherJob()
    {
        // Only newly added rows get a commit-time job; a save that merely
        // modifies a PENDING row (e.g. a job's claim) must not queue a duplicate.
        var id = await AddOrphanRowAsync();

        await using var context = CreateEnqueueingContext();
        var row = await context.Set<NotificationDelivery>().SingleAsync(d => d.Id == id);
        row.TargetExternalId = "changed@example.com";
        await context.SaveChangesAsync();

        Assert.Empty(_scheduler.EnqueuedCalls);
    }

    // ---- sweeper ----

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Sweeper_RequeuesANeverAttemptedRow_AfterMinAge_OncePerMinAge()
    {
        var id = await AddOrphanRowAsync();

        var young = await SweepAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(0, young.Requeued);

        var first = await SweepAsync(TimeSpan.FromMinutes(3));
        Assert.Equal(1, first.Requeued);
        Assert.Equal(new[] { id }, DeliveryEnqueueTestSupport.DeliveryIds(_scheduler.EnqueuedCalls));
        Assert.Equal(1, _observer.RequeuedCount);

        // The sweep stamped the row: the next run at the same moment skips it…
        var again = await SweepAsync(TimeSpan.FromMinutes(3));
        Assert.Equal(0, again.Requeued);

        // …and a run MinAge later re-queues it again (its job went missing too).
        var later = await SweepAsync(TimeSpan.FromMinutes(6));
        Assert.Equal(1, later.Requeued);

        await RunJobAsync(id);
        Assert.Single(_email.Sends);
        Assert.Equal(DeliveryStatus.SENT, (await ReloadAsync(id)).Status);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Sweeper_IgnoresRowsThatLeftPending()
    {
        // FAILED with AttemptCount >= 1 is also the state between Hangfire
        // retries; DEFERRED belongs to the deferred tier; SENT is final.
        // (PENDING + AttemptCount >= 1 is covered by the interrupted tests.)
        var ids = new[]
        {
            await AddOrphanRowAsync(d => { d.Status = DeliveryStatus.FAILED; d.AttemptCount = 1; d.LastError = "x"; }),
            await AddOrphanRowAsync(d => { d.Status = DeliveryStatus.DEFERRED; d.AttemptCount = 4; d.LastError = "x"; }),
            await AddOrphanRowAsync(d => { d.Status = DeliveryStatus.SENT; d.AttemptCount = 1; d.SentAt = DateTime.UtcNow; }),
        };
        var before = new List<NotificationDelivery>();
        foreach (var id in ids)
            before.Add(await ReloadAsync(id));

        var soon = await SweepAsync(TimeSpan.FromMinutes(3));
        var late = await SweepAsync(TimeSpan.FromHours(13));

        Assert.Equal(new NotificationDeliverySweepResult(0, 0, 0), soon);
        Assert.Equal(new NotificationDeliverySweepResult(0, 0, 0), late);
        Assert.Empty(_scheduler.EnqueuedCalls);
        foreach (var expected in before)
        {
            var actual = await ReloadAsync(expected.Id);
            Assert.Equal(expected.Status, actual.Status);
            Assert.Equal(expected.AttemptCount, actual.AttemptCount);
            Assert.Equal(expected.UpdatedAt, actual.UpdatedAt);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Sweeper_ClosesNeverAttemptedRowsOlderThanMaxAge_Unsent()
    {
        var id = await AddOrphanRowAsync();

        var result = await SweepAsync(TimeSpan.FromHours(13));

        Assert.Equal(new NotificationDeliverySweepResult(0, 1, 0), result);
        Assert.Equal(1, _observer.ExpiredCount);
        Assert.Empty(_scheduler.EnqueuedCalls);

        var row = await ReloadAsync(id);
        Assert.Equal(DeliveryStatus.FAILED, row.Status);
        Assert.Equal(0, row.AttemptCount);
        Assert.Equal(NotificationDeliverySweepJob.ExpiredReason, row.LastError);

        // A job still in the queue for it does not send it either.
        await RunJobAsync(id);
        Assert.Empty(_email.Sends);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task CommitTimeJob_AndSweeperJob_ForTheSameRow_SendOnce()
    {
        // Worker backlog: the commit-time job is still queued when the sweeper
        // gives the row a second job. Either order, one send.
        await using var producer = CreateEnqueueingContext();
        await DispatchToUserAsync(producer);
        await producer.SaveChangesAsync();
        var commitJob = Assert.Single(DeliveryEnqueueTestSupport.DeliveryIds(_scheduler.EnqueuedCalls));

        var sweeperScheduler = new FakeBackgroundJobScheduler();
        var result = await SweepAsync(TimeSpan.FromMinutes(3), sweeperScheduler);
        Assert.Equal(1, result.Requeued);
        var sweeperJob = Assert.Single(DeliveryEnqueueTestSupport.DeliveryIds(sweeperScheduler.EnqueuedCalls));
        Assert.Equal(commitJob, sweeperJob);

        await RunJobAsync(sweeperJob);
        await RunJobAsync(commitJob);

        Assert.Single(_email.Sends);
        var row = await ReloadAsync(commitJob);
        Assert.Equal(DeliveryStatus.SENT, row.Status);
        Assert.Equal(1, row.AttemptCount);
    }

    // ---- interrupted first attempt (claimed, outcome never recorded) ----

    [Fact]
    [Trait("Category", "Integration")]
    public async Task InterruptedFirstAttempt_IsNotResent_AndTheSweeperClosesItAfterInterruptedAge()
    {
        await using (var producer = CreateEnqueueingContext())
        {
            await DispatchToUserAsync(producer);
            await producer.SaveChangesAsync();
        }
        var id = Assert.Single(DeliveryEnqueueTestSupport.DeliveryIds(_scheduler.EnqueuedCalls));

        // Shutdown mid-send: the send is cancelled and so is the outcome save.
        using (var shutdown = new CancellationTokenSource())
        {
            _email.ExceptionFactory = () =>
            {
                shutdown.Cancel();
                return new OperationCanceledException(shutdown.Token);
            };
            await using var context = CreateContext();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                CreateJob(context).RunAsync(id, 1, claimedAttempt: 0, onClaimed: null, shutdown.Token));
            _email.ExceptionFactory = null;
        }

        var stuck = await ReloadAsync(id);
        Assert.Equal(DeliveryStatus.PENDING, stuck.Status);
        Assert.Equal(1, stuck.AttemptCount);

        // Hangfire re-runs the job after the restart without counting a retry:
        // no resend (at-most-once), whether or not the job remembered its claim.
        await RunJobAsync(id);
        await using (var context = CreateContext())
        {
            await CreateJob(context).RunAsync(id, 1, claimedAttempt: 1, onClaimed: null, CancellationToken.None);
        }
        Assert.Single(_email.Sends);

        var early = await SweepAsync(TimeSpan.FromMinutes(20));
        Assert.Equal(new NotificationDeliverySweepResult(0, 0, 0), early);
        Assert.Equal(DeliveryStatus.PENDING, (await ReloadAsync(id)).Status);

        _scheduler.EnqueuedCalls.Clear();
        var result = await SweepAsync(TimeSpan.FromMinutes(31));
        Assert.Equal(new NotificationDeliverySweepResult(0, 0, 1), result);
        Assert.Equal(1, _observer.InterruptedCount);
        Assert.Empty(_scheduler.EnqueuedCalls);

        var row = await ReloadAsync(id);
        Assert.Equal(DeliveryStatus.FAILED, row.Status);
        Assert.Equal(1, row.AttemptCount);
        Assert.Equal(NotificationDeliverySweepJob.InterruptedReason, row.LastError);
        Assert.StartsWith("INTERRUPTED_UNKNOWN:", row.LastError);

        // A later Hangfire retry of the owner does not send it either.
        await RunJobAsync(id, attemptNumber: 2);
        Assert.Single(_email.Sends);

        var again = await SweepAsync(TimeSpan.FromHours(13));
        Assert.Equal(new NotificationDeliverySweepResult(0, 0, 0), again);
    }

    // ---- deterministic races: a job moves the row between the sweeper's select and update ----

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Sweeper_ExpiredClose_DoesNotOverwriteARowAJobClaimedAfterTheSelect()
    {
        var id = await AddOrphanRowAsync();
        var racer = new BeforeDeliveryUpdateInterceptor(() => RunJobAsync(id));

        var result = await SweepAsync(TimeSpan.FromHours(13), racer: racer);

        Assert.Equal(1, racer.Fired);
        Assert.Equal(new NotificationDeliverySweepResult(0, 0, 0), result);
        Assert.Equal(0, _observer.ExpiredCount);
        Assert.Single(_email.Sends);
        var row = await ReloadAsync(id);
        Assert.Equal(DeliveryStatus.SENT, row.Status);
        Assert.Equal(1, row.AttemptCount);
        Assert.Null(row.LastError);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Sweeper_InterruptedClose_DoesNotOverwriteARowWhoseSendFinishedAfterTheSelect()
    {
        var id = await AddOrphanRowAsync(d => d.AttemptCount = 1);
        var racer = new BeforeDeliveryUpdateInterceptor(async () =>
        {
            // The slow in-flight job records its outcome just now.
            await using var other = CreateContext();
            await other.Set<NotificationDelivery>()
                .Where(d => d.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.Status, DeliveryStatus.SENT)
                                          .SetProperty(d => d.SentAt, DateTime.UtcNow)
                                          .SetProperty(d => d.UpdatedAt, DateTime.UtcNow));
        });

        var result = await SweepAsync(TimeSpan.FromMinutes(31), racer: racer);

        Assert.Equal(1, racer.Fired);
        Assert.Equal(new NotificationDeliverySweepResult(0, 0, 0), result);
        Assert.Equal(0, _observer.InterruptedCount);
        var row = await ReloadAsync(id);
        Assert.Equal(DeliveryStatus.SENT, row.Status);
        Assert.Null(row.LastError);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Sweeper_RequeueStamp_SkipsARowAJobClaimedAfterTheSelect_AndEnqueuesNothing()
    {
        var id = await AddOrphanRowAsync();
        var racer = new BeforeDeliveryUpdateInterceptor(() => RunJobAsync(id));
        var sweeperScheduler = new FakeBackgroundJobScheduler();

        var result = await SweepAsync(TimeSpan.FromMinutes(3), sweeperScheduler, racer);

        Assert.Equal(1, racer.Fired);
        Assert.Equal(new NotificationDeliverySweepResult(0, 0, 0), result);
        Assert.Equal(0, _observer.RequeuedCount);
        Assert.Empty(sweeperScheduler.EnqueuedCalls);
        Assert.Single(_email.Sends);
        Assert.Equal(DeliveryStatus.SENT, (await ReloadAsync(id)).Status);
    }

    // ---- races with an in-flight row: a job has claimed the row and is still sending (T172e tur 2 S4-2) ----

    /// <summary>
    /// Starts a delivery job on its own context and returns once it has claimed
    /// the row and is inside the channel send; the send finishes (and the
    /// outcome is saved) only after <c>Release</c>.
    /// </summary>
    private async Task<InFlightJob> StartInFlightJobAsync(Guid deliveryId, int attemptNumber, int claimedAttempt)
    {
        var sending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _email.InFlight = () =>
        {
            sending.TrySetResult();
            return release.Task;
        };

        var job = Task.Run(async () =>
        {
            await using var context = CreateContext();
            await CreateJob(context).RunAsync(
                deliveryId, attemptNumber, claimedAttempt, onClaimed: null, CancellationToken.None);
        });

        var first = await Task.WhenAny(sending.Task, job, Task.Delay(TimeSpan.FromSeconds(30)));
        if (first != sending.Task)
        {
            await job;
            throw new InvalidOperationException("The job never reached the channel send.");
        }

        return new InFlightJob(job, release);
    }

    private sealed record InFlightJob(Task Job, TaskCompletionSource Release)
    {
        /// <summary>Lets the send finish and waits for the job to record its outcome.</summary>
        public async Task FinishAsync()
        {
            Release.TrySetResult();
            await Job.WaitAsync(TimeSpan.FromSeconds(30));
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Sweeper_ExpiredClose_LeavesARowThatAJobClaimedAfterTheSelectAndIsStillSending()
    {
        // The row is older than MaxAge and never attempted when the sweeper
        // selects it; before the close, a job claims it (AttemptCount 1) and is
        // mid-send. The close must not touch it: a FAILED row with
        // AttemptCount 1 and the expired code is not "closed by the sweeper"
        // for the job, so its SENT save would fail and its Hangfire retry would
        // claim and send again (double send).
        var id = await AddOrphanRowAsync();
        InFlightJob? job = null;
        var racer = new BeforeDeliveryUpdateInterceptor(async () =>
            job = await StartInFlightJobAsync(id, attemptNumber: 1, claimedAttempt: 0));

        var result = await SweepAsync(TimeSpan.FromHours(13), racer: racer);

        Assert.Equal(1, racer.Fired);
        Assert.Equal(new NotificationDeliverySweepResult(0, 0, 0), result);
        var inFlight = await ReloadAsync(id);
        Assert.Equal(DeliveryStatus.PENDING, inFlight.Status);
        Assert.Equal(1, inFlight.AttemptCount);
        Assert.Null(inFlight.LastError);

        await job!.FinishAsync();

        Assert.Single(_email.Sends);
        var row = await ReloadAsync(id);
        Assert.Equal(DeliveryStatus.SENT, row.Status);
        Assert.Equal(1, row.AttemptCount);
        Assert.Null(row.LastError);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Sweeper_InterruptedClose_LeavesARowThatTheOwnersRetryReclaimedAfterTheSelect()
    {
        // A first attempt claimed the row and its outcome save failed (PENDING,
        // AttemptCount 1, old claim) — the sweeper selects it as interrupted.
        // Before the close, the owner's Hangfire retry re-claims it
        // (AttemptCount 2, fresh UpdatedAt) and is mid-send. The close repeats
        // "claim older than InterruptedAge" and must leave it alone.
        var id = await AddOrphanRowAsync(d => d.AttemptCount = 1);
        await Task.Delay(50);
        var sweepAt = DateTimeOffset.UtcNow.Add(new NotificationDeliverySweepOptions().InterruptedAge);
        InFlightJob? job = null;
        var racer = new BeforeDeliveryUpdateInterceptor(async () =>
        {
            await Task.Delay(50); // the re-claim is stamped after the sweeper's cutoff
            job = await StartInFlightJobAsync(id, attemptNumber: 2, claimedAttempt: 1);
        });

        var result = await SweepAsync(TimeSpan.Zero, racer: racer, at: sweepAt);

        Assert.Equal(1, racer.Fired);
        Assert.Equal(new NotificationDeliverySweepResult(0, 0, 0), result);
        Assert.Equal(0, _observer.InterruptedCount);
        var inFlight = await ReloadAsync(id);
        Assert.Equal(DeliveryStatus.PENDING, inFlight.Status);
        Assert.Equal(2, inFlight.AttemptCount);
        Assert.Null(inFlight.LastError);

        await job!.FinishAsync();

        Assert.Single(_email.Sends);
        var row = await ReloadAsync(id);
        Assert.Equal(DeliveryStatus.SENT, row.Status);
        Assert.Equal(2, row.AttemptCount);
        Assert.Null(row.LastError);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Sweeper_InterruptedAge_IsMeasuredFromTheClaim_NotFromTheRowsCreation()
    {
        // A row created long before (its commit-time job was lost) is
        // re-queued and claimed just now; its send is in flight when the
        // sweeper runs. Measured from CreatedAt it would look interrupted;
        // measured from the claim (UpdatedAt) it is a live send.
        var id = await AddOrphanRowAsync();
        await Task.Delay(50);
        var sweepAt = DateTimeOffset.UtcNow.Add(new NotificationDeliverySweepOptions().InterruptedAge);
        await Task.Delay(50);
        var job = await StartInFlightJobAsync(id, attemptNumber: 1, claimedAttempt: 0);

        var result = await SweepAsync(TimeSpan.Zero, at: sweepAt);

        Assert.Equal(new NotificationDeliverySweepResult(0, 0, 0), result);
        Assert.Equal(0, _observer.InterruptedCount);
        var inFlight = await ReloadAsync(id);
        Assert.Equal(DeliveryStatus.PENDING, inFlight.Status);
        Assert.Equal(1, inFlight.AttemptCount);
        Assert.True(inFlight.CreatedAt < sweepAt.UtcDateTime - new NotificationDeliverySweepOptions().InterruptedAge);

        await job.FinishAsync();

        Assert.Single(_email.Sends);
        var row = await ReloadAsync(id);
        Assert.Equal(DeliveryStatus.SENT, row.Status);
        Assert.Null(row.LastError);
    }

    /// <summary>
    /// Runs <paramref name="race"/> once, right before the first UPDATE on
    /// <c>NotificationDeliveries</c> reaches the database — i.e. after the
    /// sweeper selected its rows and before its conditional update.
    /// </summary>
    private sealed class BeforeDeliveryUpdateInterceptor : DbCommandInterceptor
    {
        private readonly Func<Task> _race;

        public BeforeDeliveryUpdateInterceptor(Func<Task> race) => _race = race;

        public int Fired { get; private set; }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            await RaceAsync(command);
            return result;
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            await RaceAsync(command);
            return result;
        }

        private async Task RaceAsync(DbCommand command)
        {
            if (Fired > 0
                || !command.CommandText.TrimStart().StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase)
                || !command.CommandText.Contains("NotificationDeliveries", StringComparison.Ordinal))
                return;

            Fired++;
            await _race();
        }
    }

    // ---- admin e-mails take the same path ----

    [Fact]
    [Trait("Category", "Integration")]
    public async Task AdminPlatformOutageEmail_IsEnqueuedAfterCommit_AndSent()
    {
        await using var producer = CreateEnqueueingContext();
        var consumer = new PlatformOutageAdminNotificationConsumer(
            CreateDispatcher(producer),
            new InMemoryProcessedEventStore(),
            new FixedAdminRecipients(_admin.Id),
            NullLogger<PlatformOutageAdminNotificationConsumer>.Instance);

        // T172n — STEAM: no Grafana rule reads its probe state, so its outage
        // notice still goes out by e-mail (a network component's does not —
        // AdminPlatformOutage_NetworkComponent_NoTelegramOrEmail_InAppStays).
        await consumer.Handle(
            new PlatformOutageAlertEvent(Guid.NewGuid(), "STEAM", "DEGRADED", 3, DateTime.UtcNow),
            CancellationToken.None);

        Assert.Empty(_scheduler.EnqueuedCalls);
        await producer.SaveChangesAsync();

        var id = Assert.Single(DeliveryEnqueueTestSupport.DeliveryIds(_scheduler.EnqueuedCalls));
        await RunJobAsync(id);

        var sent = Assert.Single(_email.Sends);
        Assert.Equal(AdminEmail, sent.Target);
        await using var verify = CreateContext();
        var notification = await verify.Set<Notification>().SingleAsync(n => n.UserId == _admin.Id);
        Assert.Equal(NotificationType.ADMIN_PLATFORM_OUTAGE, notification.Type);
    }

    [Theory]
    [Trait("Category", "Integration")]
    [InlineData("BLOCKCHAIN_TRON")]
    [InlineData("BLOCKCHAIN_ETHEREUM")]
    public async Task AdminPlatformOutage_NetworkComponent_NoTelegramOrEmail_InAppStays(string component)
    {
        // T172n (owner's decision 2026-12-14) — Grafana's money alarm
        // blockchain-service-degraded already sends this outage to Telegram and
        // e-mail. The admin has both channels connected; neither gets a row.
        await using (var seed = CreateContext())
        {
            seed.Set<UserNotificationPreference>().Add(new UserNotificationPreference
            {
                Id = Guid.NewGuid(),
                UserId = _admin.Id,
                Channel = NotificationChannel.TELEGRAM,
                IsEnabled = true,
                ExternalId = "424242",
                VerifiedAt = DateTime.UtcNow,
            });
            await seed.SaveChangesAsync();
        }

        await using var producer = CreateEnqueueingContext();
        var consumer = new PlatformOutageAdminNotificationConsumer(
            CreateDispatcher(producer),
            new InMemoryProcessedEventStore(),
            new FixedAdminRecipients(_admin.Id),
            NullLogger<PlatformOutageAdminNotificationConsumer>.Instance);

        await consumer.Handle(
            new PlatformOutageAlertEvent(Guid.NewGuid(), component, "DEGRADED", 3, DateTime.UtcNow),
            CancellationToken.None);
        await consumer.Handle(
            new PlatformOutageAlertEvent(Guid.NewGuid(), component, "RECOVERED", 0, DateTime.UtcNow),
            CancellationToken.None);
        await producer.SaveChangesAsync();

        Assert.Empty(_scheduler.EnqueuedCalls);
        Assert.Empty(_email.Sends);
        await using var verify = CreateContext();
        Assert.Empty(await verify.Set<NotificationDelivery>().ToListAsync());
        var notifications = await verify.Set<Notification>().Where(n => n.UserId == _admin.Id).ToListAsync();
        Assert.Equal(2, notifications.Count);
        Assert.All(notifications, n => Assert.Equal(NotificationType.ADMIN_PLATFORM_OUTAGE, n.Type));
    }

    // ---- production wiring ----

    [Fact]
    [Trait("Category", "Integration")]
    public void NotificationsModule_PutsTheEnqueueInterceptorOnAppDbContext()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext>(o => o.UseSqlServer(ConnectionString));
        services.AddNotificationsModule(new ConfigurationBuilder().Build());

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var interceptors = context.GetService<IDbContextOptions>()
            .FindExtension<CoreOptionsExtension>()!
            .Interceptors ?? [];

        Assert.Contains(interceptors, i => i is NotificationDeliveryEnqueueInterceptor);
    }

    private sealed class FixedAdminRecipients : IAdminRecipientResolver
    {
        private readonly Guid[] _ids;

        public FixedAdminRecipients(params Guid[] ids) => _ids = ids;

        public Task<IReadOnlyList<Guid>> GetAdminUserIdsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Guid>>(_ids);
    }
}
