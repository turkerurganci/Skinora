using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Skinora.Notifications.Application.Channels;
using Skinora.Notifications.Application.Templates;
using Skinora.Notifications.Domain.Entities;
using Skinora.Notifications.Infrastructure.Channels;
using Skinora.Notifications.Infrastructure.DeliveryJobs;
using Skinora.Notifications.Infrastructure.Persistence;
using Skinora.Notifications.Resources;
using Skinora.Notifications.Tests.TestSupport;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Shared.Tests.Integration;
using Skinora.Users.Domain.Entities;
using Skinora.Users.Infrastructure.Persistence;

namespace Skinora.Notifications.Tests.Integration;

/// <summary>
/// Integration coverage for <see cref="NotificationDeliveryJob"/> — verifies
/// retry semantics (05 §7.5), idempotency (already-SENT short circuit),
/// missing-row defensive no-op (09 §13.3) and admin alert on the final
/// attempt.
/// </summary>
public class NotificationDeliveryJobTests : IntegrationTestBase
{
    static NotificationDeliveryJobTests()
    {
        UsersModuleDbRegistration.RegisterUsersModule();
        NotificationsModuleDbRegistration.RegisterNotificationsModule();
    }

    private User _user = null!;
    private Notification _notification = null!;

    protected override async Task SeedAsync(AppDbContext context)
    {
        _user = new User
        {
            Id = Guid.NewGuid(),
            SteamId = "76561198000000301",
            SteamDisplayName = "DeliveryTester",
            PreferredLanguage = "en",
        };
        context.Set<User>().Add(_user);

        _notification = new Notification
        {
            Id = Guid.NewGuid(),
            UserId = _user.Id,
            Type = NotificationType.PAYMENT_RECEIVED,
            Title = "Payment received",
            Body = "We received 10 USDT for your transaction.",
            IsRead = false,
        };
        context.Set<Notification>().Add(_notification);

        await context.SaveChangesAsync();
    }

    private FakeBackgroundJobScheduler _lastScheduler = new();
    private readonly SpyNotificationDeliveryObserver _observer = new();

    private NotificationDeliveryJob CreateSut(
        SpyNotificationChannelHandler? spy = null,
        SpyNotificationAdminAlertSink? alertSink = null,
        FakeBackgroundJobScheduler? scheduler = null,
        AppDbContext? context = null)
    {
        var handlers = new List<INotificationChannelHandler>
        {
            spy ?? new SpyNotificationChannelHandler(NotificationChannel.EMAIL),
            new LoggingTelegramNotificationChannelHandler(NullLogger<LoggingTelegramNotificationChannelHandler>.Instance),
            new LoggingDiscordNotificationChannelHandler(NullLogger<LoggingDiscordNotificationChannelHandler>.Instance),
        };

        var services = new ServiceCollection();
        services.AddLocalization();
        services.AddLogging();
        var provider = services.BuildServiceProvider();
        var localizer = provider.GetRequiredService<IStringLocalizer<NotificationTemplates>>();
        var resolver = new ResxNotificationTemplateResolver(
            localizer,
            NullLogger<ResxNotificationTemplateResolver>.Instance);

        _lastScheduler = scheduler ?? new FakeBackgroundJobScheduler();

        return new NotificationDeliveryJob(
            context ?? Context,
            handlers,
            resolver,
            alertSink ?? new SpyNotificationAdminAlertSink(),
            _lastScheduler,
            _observer,
            NullLogger<NotificationDeliveryJob>.Instance);
    }

    private async Task<NotificationDelivery> AddDeliveryAsync(NotificationChannel channel, string target)
    {
        var delivery = new NotificationDelivery
        {
            Id = Guid.NewGuid(),
            NotificationId = _notification.Id,
            Channel = channel,
            TargetExternalId = target,
            Status = DeliveryStatus.PENDING,
            AttemptCount = 0,
        };
        Context.Set<NotificationDelivery>().Add(delivery);
        await Context.SaveChangesAsync();
        return delivery;
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task RunAsync_DeliveryMissing_NoOps()
    {
        var sut = CreateSut();

        // Random unknown id → producer transaction never committed (09 §13.3).
        await sut.RunAsync(Guid.NewGuid(), attemptNumber: 1, CancellationToken.None);

        // Should not have thrown; T172e — not silent either: the metric moved.
        Assert.Equal(1, _observer.RowMissingCount);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task RunAsync_AlreadySent_ShortCircuits()
    {
        var spy = new SpyNotificationChannelHandler(NotificationChannel.EMAIL);
        var delivery = await AddDeliveryAsync(NotificationChannel.EMAIL, "user@example.com");
        delivery.Status = DeliveryStatus.SENT;
        delivery.SentAt = DateTime.UtcNow;
        await Context.SaveChangesAsync();

        var sut = CreateSut(spy);
        await sut.RunAsync(delivery.Id, attemptNumber: 1, CancellationToken.None);

        Assert.Empty(spy.Sends);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task RunAsync_Success_MarksSentAndIncrementsAttempt()
    {
        var spy = new SpyNotificationChannelHandler(NotificationChannel.EMAIL);
        var delivery = await AddDeliveryAsync(NotificationChannel.EMAIL, "user@example.com");

        var sut = CreateSut(spy);
        await sut.RunAsync(delivery.Id, attemptNumber: 1, CancellationToken.None);

        Assert.Single(spy.Sends);
        Assert.Equal("user@example.com", spy.Sends[0].Target);

        await using var verify = CreateContext();
        var reloaded = await verify.Set<NotificationDelivery>().SingleAsync(d => d.Id == delivery.Id);
        Assert.Equal(DeliveryStatus.SENT, reloaded.Status);
        Assert.Equal(1, reloaded.AttemptCount);
        Assert.NotNull(reloaded.SentAt);
        Assert.Null(reloaded.LastError);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task RunAsync_TransientFailure_MarksFailedAndThrowsForRetry()
    {
        var spy = new SpyNotificationChannelHandler(NotificationChannel.EMAIL)
        {
            ExceptionFactory = () => new InvalidOperationException("smtp transient"),
        };
        var alertSink = new SpyNotificationAdminAlertSink();
        var delivery = await AddDeliveryAsync(NotificationChannel.EMAIL, "user@example.com");

        var sut = CreateSut(spy, alertSink);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sut.RunAsync(delivery.Id, attemptNumber: 1, CancellationToken.None));

        await using var verify = CreateContext();
        var reloaded = await verify.Set<NotificationDelivery>().SingleAsync(d => d.Id == delivery.Id);
        Assert.Equal(DeliveryStatus.FAILED, reloaded.Status);
        Assert.Equal(1, reloaded.AttemptCount);
        Assert.Contains("smtp transient", reloaded.LastError);
        Assert.Empty(alertSink.Alerts);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task RunAsync_FinalAttemptTransientFailure_DefersAndSchedulesDeferredJob()
    {
        // T78 — immediate-tier budget exhausted on a transient failure flips
        // the row to DEFERRED and hands off to the deferred-tier job. No
        // throw (Hangfire would mark "Failed"); no admin alert (deferred
        // tier may still succeed).
        var spy = new SpyNotificationChannelHandler(NotificationChannel.EMAIL)
        {
            ExceptionFactory = () => new InvalidOperationException("transient"),
        };
        var alertSink = new SpyNotificationAdminAlertSink();
        var delivery = await AddDeliveryAsync(NotificationChannel.EMAIL, "user@example.com");

        var sut = CreateSut(spy, alertSink);

        // Attempt MaxRetryAttempts + 1 = the run after the final retry —
        // the 1m/5m/15m budget is exhausted (05 §7.5).
        var finalAttempt = NotificationDeliveryJob.MaxRetryAttempts + 1;

        // Should NOT throw — the row is deferred, no Hangfire re-throw.
        await sut.RunAsync(delivery.Id, finalAttempt, CancellationToken.None);

        await using var verify = CreateContext();
        var reloaded = await verify.Set<NotificationDelivery>().SingleAsync(d => d.Id == delivery.Id);
        Assert.Equal(DeliveryStatus.DEFERRED, reloaded.Status);
        Assert.Contains("transient", reloaded.LastError);

        // No admin alert at this point — deferred tier may still recover.
        Assert.Empty(alertSink.Alerts);

        // Scheduler captured a DeferredNotificationDeliveryJob.Execute call.
        Assert.Single(_lastScheduler.ScheduledCalls);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task RunAsync_PermanentFailure_MarksFailedAlertsAndSwallows()
    {
        // T78 — PermanentChannelDeliveryException short-circuits both the
        // immediate retry tier (no re-throw) and the deferred tier (no
        // schedule). Admin alert fires immediately.
        var spy = new SpyNotificationChannelHandler(NotificationChannel.EMAIL)
        {
            ExceptionFactory = () => new PermanentChannelDeliveryException("invalid recipient"),
        };
        var alertSink = new SpyNotificationAdminAlertSink();
        var delivery = await AddDeliveryAsync(NotificationChannel.EMAIL, "user@example.com");

        var sut = CreateSut(spy, alertSink);

        await sut.RunAsync(delivery.Id, attemptNumber: 1, CancellationToken.None);

        await using var verify = CreateContext();
        var reloaded = await verify.Set<NotificationDelivery>().SingleAsync(d => d.Id == delivery.Id);
        Assert.Equal(DeliveryStatus.FAILED, reloaded.Status);
        Assert.Contains("invalid recipient", reloaded.LastError);

        Assert.Single(alertSink.Alerts);
        Assert.Empty(_lastScheduler.ScheduledCalls);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task RunAsync_ChannelSelectionMatchesDeliveryChannel()
    {
        var emailSpy = new SpyNotificationChannelHandler(NotificationChannel.EMAIL);
        var telegramSpy = new SpyNotificationChannelHandler(NotificationChannel.TELEGRAM);
        var alertSink = new SpyNotificationAdminAlertSink();

        var handlers = new List<INotificationChannelHandler> { emailSpy, telegramSpy };
        var services = new ServiceCollection();
        services.AddLocalization();
        services.AddLogging();
        var provider = services.BuildServiceProvider();
        var localizer = provider.GetRequiredService<IStringLocalizer<NotificationTemplates>>();
        var resolver = new ResxNotificationTemplateResolver(
            localizer,
            NullLogger<ResxNotificationTemplateResolver>.Instance);

        var sut = new NotificationDeliveryJob(
            Context,
            handlers,
            resolver,
            alertSink,
            new FakeBackgroundJobScheduler(),
            new SpyNotificationDeliveryObserver(),
            NullLogger<NotificationDeliveryJob>.Instance);

        var telegramDelivery = await AddDeliveryAsync(NotificationChannel.TELEGRAM, "12345");

        await sut.RunAsync(telegramDelivery.Id, attemptNumber: 1, CancellationToken.None);

        Assert.Empty(emailSpy.Sends);
        Assert.Single(telegramSpy.Sends);
        Assert.Equal("12345", telegramSpy.Sends[0].Target);
    }

    // ---- T172e — one row, one send ----

    [Fact]
    [Trait("Category", "Integration")]
    public async Task RunAsync_FirstAttempt_RowAlreadyAttempted_SkipsWithoutSending()
    {
        // The commit-time job and a sweeper job can both exist for one row:
        // whichever ran first took the attempt; the other first-attempt job stops.
        var spy = new SpyNotificationChannelHandler(NotificationChannel.EMAIL);
        var delivery = await AddDeliveryAsync(NotificationChannel.EMAIL, "user@example.com");
        delivery.AttemptCount = 1;
        await Context.SaveChangesAsync();

        var sut = CreateSut(spy);
        await sut.RunAsync(delivery.Id, attemptNumber: 1, CancellationToken.None);

        Assert.Empty(spy.Sends);
        await using var verify = CreateContext();
        var reloaded = await verify.Set<NotificationDelivery>().SingleAsync(d => d.Id == delivery.Id);
        Assert.Equal(1, reloaded.AttemptCount);
        Assert.Equal(DeliveryStatus.PENDING, reloaded.Status);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task RunAsync_RowClosedUnsentBySweeper_IsNeverSent_EvenOnARetryRun()
    {
        var spy = new SpyNotificationChannelHandler(NotificationChannel.EMAIL);
        var delivery = await AddDeliveryAsync(NotificationChannel.EMAIL, "user@example.com");
        delivery.Status = DeliveryStatus.FAILED;
        delivery.LastError = NotificationDeliverySweepJob.ExpiredReason;
        await Context.SaveChangesAsync();

        var sut = CreateSut(spy);
        // attemptNumber 2: a Hangfire retry run is not covered by the
        // first-attempt rule — the closed-row check must stop it on its own.
        await sut.RunAsync(delivery.Id, attemptNumber: 2, CancellationToken.None);

        Assert.Empty(spy.Sends);
        await using var verify = CreateContext();
        var reloaded = await verify.Set<NotificationDelivery>().SingleAsync(d => d.Id == delivery.Id);
        Assert.Equal(DeliveryStatus.FAILED, reloaded.Status);
        Assert.Equal(0, reloaded.AttemptCount);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task RunAsync_RowChangedBetweenReadAndClaim_ClaimFailsAndNothingIsSent()
    {
        // Deterministic race: right before this job's claim is written, another
        // writer (a concurrent job, or the sweeper's stamp) changes the row.
        // The RowVersion-guarded claim must lose and the job must not send.
        var spy = new SpyNotificationChannelHandler(NotificationChannel.EMAIL);
        var delivery = await AddDeliveryAsync(NotificationChannel.EMAIL, "user@example.com");

        var racer = new TouchRowBeforeSaveInterceptor(ConnectionString, delivery.Id);
        await using var jobContext = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlServer(ConnectionString)
                .AddInterceptors(racer)
                .Options);

        var sut = CreateSut(spy, context: jobContext);
        await sut.RunAsync(delivery.Id, attemptNumber: 1, CancellationToken.None);

        Assert.True(racer.Touched);
        Assert.Empty(spy.Sends);
        await using var verify = CreateContext();
        var reloaded = await verify.Set<NotificationDelivery>().SingleAsync(d => d.Id == delivery.Id);
        Assert.Equal(0, reloaded.AttemptCount);
        Assert.Equal(DeliveryStatus.PENDING, reloaded.Status);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task RunAsync_ManyConcurrentFirstAttemptJobs_SendExactlyOnce()
    {
        var spy = new SpyNotificationChannelHandler(NotificationChannel.EMAIL);
        var delivery = await AddDeliveryAsync(NotificationChannel.EMAIL, "user@example.com");

        var contexts = Enumerable.Range(0, 8).Select(_ => CreateContext()).ToList();
        var jobs = contexts.Select(c => CreateSut(spy, context: c)).ToList();

        await Task.WhenAll(jobs.Select(job =>
            Task.Run(() => job.RunAsync(delivery.Id, attemptNumber: 1, CancellationToken.None))));

        foreach (var c in contexts)
            await c.DisposeAsync();

        Assert.Single(spy.Sends);
        await using var verify = CreateContext();
        var reloaded = await verify.Set<NotificationDelivery>().SingleAsync(d => d.Id == delivery.Id);
        Assert.Equal(DeliveryStatus.SENT, reloaded.Status);
        Assert.Equal(1, reloaded.AttemptCount);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task RunAsync_RetryOfAJobThatNeverClaimedTheRow_DoesNotSend_TheOwnersRetryDoes()
    {
        // S4-4: job B's first attempt failed before its claim (e.g. a transient
        // DB error), job A owns the row and failed transiently. B's Hangfire
        // retry (attempt 2) must not send — only A's retry does.
        var spy = new SpyNotificationChannelHandler(NotificationChannel.EMAIL);
        var delivery = await AddDeliveryAsync(NotificationChannel.EMAIL, "user@example.com");
        var claims = new List<string>();

        spy.ExceptionFactory = () => new TransientChannelDeliveryException("blip");
        await using (var a1 = CreateContext())
        {
            await Assert.ThrowsAsync<TransientChannelDeliveryException>(() =>
                CreateSut(spy, context: a1).RunAsync(
                    delivery.Id, attemptNumber: 1, claimedAttempt: 0, () => claims.Add("A1"), CancellationToken.None));
        }

        spy.ExceptionFactory = null;
        await using (var b2 = CreateContext())
        {
            await CreateSut(spy, context: b2).RunAsync(
                delivery.Id, attemptNumber: 2, claimedAttempt: 0, () => claims.Add("B2"), CancellationToken.None);
        }

        Assert.Single(spy.Sends); // only A's failed attempt so far

        await using (var a2 = CreateContext())
        {
            await CreateSut(spy, context: a2).RunAsync(
                delivery.Id, attemptNumber: 2, claimedAttempt: 1, () => claims.Add("A2"), CancellationToken.None);
        }

        Assert.Equal(2, spy.Sends.Count);
        Assert.Equal(new[] { "A1", "A2" }, claims);
        await using var verify = CreateContext();
        var reloaded = await verify.Set<NotificationDelivery>().SingleAsync(d => d.Id == delivery.Id);
        Assert.Equal(DeliveryStatus.SENT, reloaded.Status);
        Assert.Equal(2, reloaded.AttemptCount);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task RunAsync_ReRunOfAnAttemptThatAlreadyClaimed_DoesNotResend()
    {
        // A restart/crash re-runs a job without counting a retry: attempt 2
        // claimed the row (AttemptCount 2) and was cut off mid-send. The re-run
        // of attempt 2 must not send again (at-most-once).
        var spy = new SpyNotificationChannelHandler(NotificationChannel.EMAIL);
        var delivery = await AddDeliveryAsync(NotificationChannel.EMAIL, "user@example.com");
        delivery.Status = DeliveryStatus.FAILED;
        delivery.AttemptCount = 2;
        delivery.LastError = "blip";
        await Context.SaveChangesAsync();

        await CreateSut(spy).RunAsync(
            delivery.Id, attemptNumber: 2, claimedAttempt: 2, onClaimed: null, CancellationToken.None);

        Assert.Empty(spy.Sends);
        await using var verify = CreateContext();
        var reloaded = await verify.Set<NotificationDelivery>().SingleAsync(d => d.Id == delivery.Id);
        Assert.Equal(2, reloaded.AttemptCount);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task RunAsync_RowClosedAsInterruptedBySweeper_IsNeverResent_EvenByTheOwnersRetry()
    {
        var spy = new SpyNotificationChannelHandler(NotificationChannel.EMAIL);
        var delivery = await AddDeliveryAsync(NotificationChannel.EMAIL, "user@example.com");
        delivery.Status = DeliveryStatus.FAILED;
        delivery.AttemptCount = 1;
        delivery.LastError = NotificationDeliverySweepJob.InterruptedReason;
        await Context.SaveChangesAsync();

        await CreateSut(spy).RunAsync(
            delivery.Id, attemptNumber: 2, claimedAttempt: 1, onClaimed: null, CancellationToken.None);

        Assert.Empty(spy.Sends);
        await using var verify = CreateContext();
        var reloaded = await verify.Set<NotificationDelivery>().SingleAsync(d => d.Id == delivery.Id);
        Assert.Equal(DeliveryStatus.FAILED, reloaded.Status);
        Assert.Equal(1, reloaded.AttemptCount);
    }

    // ---- Execute: the claim is kept on the Hangfire job (T172e tur 2 S4-3) ----

    private async Task ExecuteAsync(
        SpyNotificationChannelHandler spy, FakeHangfireJob job, Guid deliveryId, CancellationToken shutdownToken = default)
    {
        await using var context = CreateContext();
        CreateSut(spy, context: context).Execute(deliveryId, job.CreateContext(deliveryId, shutdownToken));
    }

    private async Task<NotificationDelivery> ReloadAsync(Guid deliveryId)
    {
        await using var verify = CreateContext();
        return await verify.Set<NotificationDelivery>().AsNoTracking().SingleAsync(d => d.Id == deliveryId);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Execute_TransientFailure_ThenHangfireRetryOfTheSameJob_SendsAgain_AndRemembersEachClaim()
    {
        // The rehearsal probe as a suite test: attempt 1 claims the row and
        // fails transiently; Hangfire counts a retry and runs the same job —
        // it must find its own claim on the job and send.
        var spy = new SpyNotificationChannelHandler(NotificationChannel.EMAIL);
        var delivery = await AddDeliveryAsync(NotificationChannel.EMAIL, "user@example.com");
        var job = new FakeHangfireJob();

        spy.ExceptionFactory = () => new TransientChannelDeliveryException("blip");
        await Assert.ThrowsAsync<TransientChannelDeliveryException>(() => ExecuteAsync(spy, job, delivery.Id));

        Assert.Equal("1", job.Parameter(NotificationDeliveryJob.ClaimedAttemptParameter));
        var failed = await ReloadAsync(delivery.Id);
        Assert.Equal(DeliveryStatus.FAILED, failed.Status);
        Assert.Equal(1, failed.AttemptCount);

        spy.ExceptionFactory = null;
        job.CountRetry();
        await ExecuteAsync(spy, job, delivery.Id);

        Assert.Equal(2, spy.Sends.Count);
        Assert.Equal("2", job.Parameter(NotificationDeliveryJob.ClaimedAttemptParameter));
        var sent = await ReloadAsync(delivery.Id);
        Assert.Equal(DeliveryStatus.SENT, sent.Status);
        Assert.Equal(2, sent.AttemptCount);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Execute_ReRunOfTheSameAttemptAfterARestart_DoesNotResend_ButAnotherJobsRetryDoesNotSendEither()
    {
        // Attempt 1 claims the row and is cut off (the outcome save never
        // happens). Hangfire re-runs the same job without counting a retry:
        // the job parameter says this attempt already claimed → no resend.
        // A second job that never claimed the row does not send on its retry.
        var spy = new SpyNotificationChannelHandler(NotificationChannel.EMAIL);
        var delivery = await AddDeliveryAsync(NotificationChannel.EMAIL, "user@example.com");
        var owner = new FakeHangfireJob();

        using (var shutdown = new CancellationTokenSource())
        {
            spy.ExceptionFactory = () =>
            {
                shutdown.Cancel();
                return new OperationCanceledException(shutdown.Token);
            };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                ExecuteAsync(spy, owner, delivery.Id, shutdown.Token));
            spy.ExceptionFactory = null;
        }

        Assert.Equal("1", owner.Parameter(NotificationDeliveryJob.ClaimedAttemptParameter));
        await ExecuteAsync(spy, owner, delivery.Id); // re-run, RetryCount unchanged

        var other = new FakeHangfireJob();
        other.CountRetry();
        await ExecuteAsync(spy, other, delivery.Id);

        Assert.Single(spy.Sends);
        Assert.Null(other.Parameter(NotificationDeliveryJob.ClaimedAttemptParameter));
        var row = await ReloadAsync(delivery.Id);
        Assert.Equal(DeliveryStatus.PENDING, row.Status);
        Assert.Equal(1, row.AttemptCount);
    }

    /// <summary>
    /// Before the first save of the job's context, updates the row through a
    /// separate connection (bumps its RowVersion) — once.
    /// </summary>
    private sealed class TouchRowBeforeSaveInterceptor : SaveChangesInterceptor
    {
        private readonly string _database;
        private readonly Guid _deliveryId;

        public TouchRowBeforeSaveInterceptor(string database, Guid deliveryId)
        {
            _database = database;
            _deliveryId = deliveryId;
        }

        public bool Touched { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (!Touched)
            {
                Touched = true;
                await using var other = new AppDbContext(
                    new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(_database).Options);
                await other.Set<NotificationDelivery>()
                    .Where(d => d.Id == _deliveryId)
                    .ExecuteUpdateAsync(s => s.SetProperty(d => d.UpdatedAt, DateTime.UtcNow), cancellationToken);
            }

            return result;
        }
    }
}
