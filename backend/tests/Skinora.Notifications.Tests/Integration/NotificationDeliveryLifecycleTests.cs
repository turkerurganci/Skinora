using Microsoft.EntityFrameworkCore;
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
        var services = new ServiceCollection();
        services.AddLocalization();
        services.AddLogging();
        var localizer = services.BuildServiceProvider()
            .GetRequiredService<IStringLocalizer<NotificationTemplates>>();

        var job = new NotificationDeliveryJob(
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

        await job.RunAsync(deliveryId, attemptNumber, CancellationToken.None);
    }

    private async Task<NotificationDeliverySweepResult> SweepAsync(
        TimeSpan elapsed, FakeBackgroundJobScheduler? scheduler = null)
    {
        await using var context = CreateContext();
        var sweep = new NotificationDeliverySweepJob(
            context,
            scheduler ?? _scheduler,
            _observer,
            new NotificationDeliverySweepOptions(),
            new FakeTimeProvider(DateTimeOffset.UtcNow.Add(elapsed)),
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
    public async Task Sweeper_IgnoresRowsThatWereAttemptedOrFinished()
    {
        var ids = new[]
        {
            await AddOrphanRowAsync(d => d.AttemptCount = 1),
            await AddOrphanRowAsync(d => { d.Status = DeliveryStatus.FAILED; d.AttemptCount = 1; d.LastError = "x"; }),
            await AddOrphanRowAsync(d => { d.Status = DeliveryStatus.DEFERRED; d.AttemptCount = 4; d.LastError = "x"; }),
            await AddOrphanRowAsync(d => { d.Status = DeliveryStatus.SENT; d.AttemptCount = 1; d.SentAt = DateTime.UtcNow; }),
        };
        var before = new List<NotificationDelivery>();
        foreach (var id in ids)
            before.Add(await ReloadAsync(id));

        var soon = await SweepAsync(TimeSpan.FromMinutes(3));
        var late = await SweepAsync(TimeSpan.FromHours(13));

        Assert.Equal(new NotificationDeliverySweepResult(0, 0), soon);
        Assert.Equal(new NotificationDeliverySweepResult(0, 0), late);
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

        Assert.Equal(new NotificationDeliverySweepResult(0, 1), result);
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

        await consumer.Handle(
            new PlatformOutageAlertEvent(Guid.NewGuid(), "BLOCKCHAIN_ETHEREUM", "DOWN", 3, DateTime.UtcNow),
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
