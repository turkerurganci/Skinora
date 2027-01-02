using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Skinora.API.BackgroundJobs.Timeouts;
using Skinora.API.Outbox;
using Skinora.API.Tests.Integration.JobChains;
using Skinora.API.Tests.Integration.NetworkDimension;
using Skinora.Fraud.Application.Flags;
using Skinora.Fraud.Domain.Entities;
using Skinora.Platform.Application.Audit;
using Skinora.Platform.Application.Heartbeat;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Domain.Seed;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Shared.Tests.Integration;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Application.Timeouts;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Tests.Integration.Timeouts;

/// <summary>
/// T226 (⚠ PARA, <c>FailedRecoveryPassIsForgotten</c>) — the time the platform was
/// down is given back even when the pass at start fails: it is repeated, nothing
/// times out meanwhile, and no failure point makes it count twice.
/// </summary>
public sealed class RestartRecoveryRetryTests : IntegrationTestBase
{
    private const string Wallet = "TXyzABCDEFGHJKLMNPQRSTUVWXYZ234567";
    private static readonly TimeSpan Outage = TimeSpan.FromHours(2);
    private static readonly TimeSpan Left = TimeSpan.FromMinutes(20);

    private User _seller = null!;

    static RestartRecoveryRetryTests() => NetworkDimensionTestSupport.RegisterAllModules();

    protected override async Task SeedAsync(AppDbContext context)
    {
        _seller = NewUser();
        context.Set<User>().Add(_seller);
        await context.SaveChangesAsync();
    }

    /// <summary>The real hook, chains, server and keeper; only the pass itself fails for a while.</summary>
    [Fact]
    public async Task AFailedPass_IsRepeated_AndNothingTimesOutMeanwhile()
    {
        var wentDownAt = DateTime.UtcNow - Outage;
        await StampHeartbeatAsync(wentDownAt);
        // Both ran out while the platform was down.
        var offer = await AddAsync(TransactionStatus.CREATED, wentDownAt + Left);
        var unpaid = await AddAsync(TransactionStatus.SELLER_CONFIRMED, wentDownAt + Left);
        var fault = new Fault { Active = true };

        await using var host = new JobChainHost(ConnectionString, configure: services =>
        {
            services.AddScoped<IAuditLogger, AuditLogger>();
            services.AddScoped<ITimeoutSchedulingService, TimeoutSchedulingService>();
            services.AddScoped<RestartRecoveryService>();
            services.AddScoped<IRestartRecoveryService>(sp =>
                new FaultyRecovery(sp.GetRequiredService<RestartRecoveryService>(), fault));
        });
        await host.StartAsync();

        Assert.Equal(1, TimeoutSchedulerStartupHook.Pending.Value);

        // Long enough for the keeper to revive a chain that was never primed (6 s here).
        await host.WaitForRunsAsync(typeof(IHeartbeatJob), 8);
        await host.WaitForRunsAsync(typeof(IDeadlineScannerJob), 3);

        Assert.Equal(TransactionStatus.CREATED, (await ReadAsync(offer)).Status);
        Assert.Equal(TransactionStatus.SELLER_CONFIRMED, (await ReadAsync(unpaid)).Status);
        Assert.Equal(wentDownAt, await HeartbeatAsync(), TimeSpan.FromSeconds(1));
        Assert.True(fault.Calls > 1, "the pass was not repeated");
        await using (var scope = host.Services.CreateAsyncScope())
        {
            // The job of the payment deadline itself, in the same host.
            await ActivatorUtilities.CreateInstance<TimeoutExecutor>(scope.ServiceProvider).ExecutePaymentTimeoutAsync(unpaid);
        }
        Assert.Equal(TransactionStatus.SELLER_CONFIRMED, (await ReadAsync(unpaid)).Status);

        fault.Active = false;
        await JobChainHost.WaitUntilAsync(
            async () => await HeartbeatAsync() > wentDownAt.AddMinutes(1), TimeSpan.FromSeconds(60), "the pass did not succeed");

        var back = DateTime.UtcNow;
        await JobChainHost.WaitUntilAsync(
            () => Task.FromResult(TimeoutSchedulerStartupHook.Pending.Value == 0), TimeSpan.FromSeconds(10), "still reported as pending");
        Assert.Equal(back + Left, (await ReadAsync(offer)).AcceptDeadline!.Value, TimeSpan.FromSeconds(30));
        Assert.Equal(back + Left, (await ReadAsync(unpaid)).PaymentDeadline!.Value, TimeSpan.FromSeconds(30));
    }

    /// <summary>The pass fails after it has written the new deadlines.</summary>
    [Fact]
    public async Task APassThatFailsHalfway_ChangesNothing_AndTheNextOneExtendsOnce()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero));
        var wentDownAt = clock.GetUtcNow().UtcDateTime - Outage;
        await StampHeartbeatAsync(wentDownAt);
        var unpaid = await AddAsync(TransactionStatus.SELLER_CONFIRMED, wentDownAt + Left);
        var before = (await ReadAsync(unpaid)).PaymentDeadline;

        await Assert.ThrowsAsync<InvalidOperationException>(() => RunPassAsync(clock, BrokenAudit()));
        Assert.Equal(before, (await ReadAsync(unpaid)).PaymentDeadline);
        Assert.Equal(wentDownAt, await HeartbeatAsync());

        clock.Advance(TimeSpan.FromSeconds(10));
        var result = await RunPassAsync(clock);

        Assert.Equal(1, result.ExtendedTransactionCount);
        Assert.Equal(clock.GetUtcNow().UtcDateTime + Left, (await ReadAsync(unpaid)).PaymentDeadline);
    }

    /// <summary>The platform was up between the attempts: a phase entered then lost only the wait.</summary>
    [Theory]
    [InlineData(TransactionStatus.CREATED)]
    [InlineData(TransactionStatus.ACCEPTED)]
    [InlineData(TransactionStatus.SELLER_CONFIRMED)]
    [InlineData(TransactionStatus.PAYMENT_RECEIVED)]
    public async Task APhaseEnteredBetweenTwoAttempts_GetsItsWholeWindow_NotTheOutage(TransactionStatus status)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero));
        var now = clock.GetUtcNow().UtcDateTime;
        await StampHeartbeatAsync(now - Outage);
        var enteredAt = now.AddMinutes(-3);
        var window = TimeSpan.FromHours(1);
        var id = await AddAsync(status, enteredAt + window, t =>
        {
            if (status == TransactionStatus.ACCEPTED) t.AcceptedAt = enteredAt;
            if (status == TransactionStatus.SELLER_CONFIRMED) t.SellerReadyConfirmedAt = enteredAt;
            if (status == TransactionStatus.PAYMENT_RECEIVED) t.PaymentReceivedAt = enteredAt;
        }, createdAt: status == TransactionStatus.CREATED ? enteredAt : null);

        await RunPassAsync(clock);

        Assert.Equal(now + window, TimeoutFreezeService.GetActiveDeadline(await ReadAsync(id)));
    }

    /// <summary>
    /// T229 — the pass has read the clock but not the rows yet: a phase entered in
    /// that moment lost nothing, and its window must not grow by the whole outage.
    /// </summary>
    [Theory]
    [InlineData(TransactionStatus.CREATED, false)]
    [InlineData(TransactionStatus.ACCEPTED, false)]
    [InlineData(TransactionStatus.SELLER_CONFIRMED, false)]
    [InlineData(TransactionStatus.PAYMENT_RECEIVED, false)]
    [InlineData(TransactionStatus.ACCEPTED, true)]
    public async Task APhaseEnteredWhileThePassIsStarting_KeepsItsOwnWindow(TransactionStatus status, bool frozen)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero));
        await StampHeartbeatAsync(clock.GetUtcNow().UtcDateTime - Outage);
        var window = TimeSpan.FromHours(1);
        var id = Guid.Empty;
        var deadline = default(DateTime);

        await RunPassAsync(clock, interceptor: new BeforeTheRowsAreRead(async () =>
        {
            clock.Advance(TimeSpan.FromSeconds(5));
            var enteredAt = clock.GetUtcNow().UtcDateTime;
            deadline = enteredAt + window;
            id = await AddAsync(status, deadline, t =>
            {
                if (status == TransactionStatus.ACCEPTED) t.AcceptedAt = enteredAt;
                if (status == TransactionStatus.SELLER_CONFIRMED) t.SellerReadyConfirmedAt = enteredAt;
                if (status == TransactionStatus.PAYMENT_RECEIVED) t.PaymentReceivedAt = enteredAt;
            }, createdAt: status == TransactionStatus.CREATED ? enteredAt : null);
            clock.Advance(TimeSpan.FromSeconds(5));
            if (frozen) await FreezeAsync(id, clock);
        }));

        var row = await ReadAsync(id);
        if (frozen) Assert.Equal((int)window.TotalSeconds - 5, row.TimeoutRemainingSeconds);
        else Assert.Equal(deadline, TimeoutFreezeService.GetActiveDeadline(row));
    }

    /// <summary>A clock stopped between the attempts stored what the outage had eaten: here nothing was left.</summary>
    [Theory]
    [InlineData(TimeoutFreezeReason.MAINTENANCE)]
    [InlineData(TimeoutFreezeReason.EMERGENCY_HOLD)]
    public async Task AClockStoppedBetweenTwoAttempts_GetsTheOutageBack_Once(TimeoutFreezeReason reason)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero));
        var now = clock.GetUtcNow().UtcDateTime;
        await StampHeartbeatAsync(now - Outage);
        var id = await AddAsync(TransactionStatus.ACCEPTED, now - Outage + Left, t =>
        {
            t.TimeoutFrozenAt = now.AddMinutes(-3);
            t.TimeoutFreezeReason = reason;
            t.TimeoutRemainingSeconds = 0;
            if (reason != TimeoutFreezeReason.EMERGENCY_HOLD) return;
            t.IsOnHold = true;
            t.EmergencyHoldAt = now.AddMinutes(-3);
            t.EmergencyHoldReason = "test";
            t.EmergencyHoldByAdminId = _seller.Id;
        });

        await RunPassAsync(clock);
        Assert.Equal((int)Left.TotalSeconds, (await ReadAsync(id)).TimeoutRemainingSeconds);

        clock.Advance(Outage); // the next restart
        await RunPassAsync(clock);
        Assert.Equal((int)Left.TotalSeconds, (await ReadAsync(id)).TimeoutRemainingSeconds);
    }

    /// <summary>
    /// A flagged listing waits without a deadline; its acceptance window opens with the
    /// admin's approval, long after <c>CreatedAt</c>.
    /// </summary>
    [Theory]
    [InlineData("running")]
    [InlineData("frozen before the approval")]
    [InlineData("frozen after the approval")]
    public async Task AListingApprovedBetweenTwoAttempts_GetsItsWholeWindow_NotTheOutage(string clockOfTheListing)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero));
        await StampHeartbeatAsync(clock.GetUtcNow().UtcDateTime - Outage);
        var (id, flagId) = await AddFlaggedAsync(clock);

        if (clockOfTheListing == "frozen before the approval") await FreezeAsync(id, clock);
        clock.Advance(TimeSpan.FromMinutes(1));
        var window = await ApproveAsync(id, flagId, clock);
        clock.Advance(TimeSpan.FromMinutes(1));
        if (clockOfTheListing == "frozen after the approval") await FreezeAsync(id, clock);
        clock.Advance(TimeSpan.FromMinutes(1));

        await RunPassAsync(clock);

        var row = await ReadAsync(id);
        if (clockOfTheListing == "running") Assert.Equal(clock.GetUtcNow().UtcDateTime + window, row.AcceptDeadline);
        else Assert.Equal((int)window.TotalSeconds, row.TimeoutRemainingSeconds);
    }

    /// <summary>Approved before the platform went down: the listing lived through the whole outage.</summary>
    [Fact]
    public async Task AListingApprovedBeforeTheOutage_GetsTheWholeOutageBack()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero));
        var (id, flagId) = await AddFlaggedAsync(clock);
        var window = await ApproveAsync(id, flagId, clock);
        clock.Advance(TimeSpan.FromMinutes(5));
        await StampHeartbeatAsync(clock.GetUtcNow().UtcDateTime);
        clock.Advance(Outage);

        await RunPassAsync(clock);

        Assert.Equal(
            clock.GetUtcNow().UtcDateTime + window - TimeSpan.FromMinutes(5), (await ReadAsync(id)).AcceptDeadline);
    }

    // ---------------- helpers ----------------

    private async Task<(Guid Id, Guid FlagId)> AddFlaggedAsync(TimeProvider clock)
    {
        var createdAt = clock.GetUtcNow().UtcDateTime - TimeSpan.FromDays(1);
        var id = await AddAsync(TransactionStatus.FLAGGED, createdAt, createdAt: createdAt);
        var flag = new FraudFlag
        {
            Id = Guid.NewGuid(),
            UserId = _seller.Id,
            TransactionId = id,
            Scope = FraudFlagScope.TRANSACTION_PRE_CREATE,
            Type = FraudFlagType.PRICE_DEVIATION,
            Status = ReviewStatus.PENDING,
            Details = "{}",
        };
        await using var db = NewContext();
        db.Set<FraudFlag>().Add(flag);
        await db.SaveChangesAsync();
        return (id, flag.Id);
    }

    /// <summary>AD4 with the real service; returns the acceptance window it opened.</summary>
    private async Task<TimeSpan> ApproveAsync(Guid id, Guid flagId, TimeProvider clock)
    {
        await using var db = NewContext();
        var outcome = await new FraudFlagService(
            db, new AuditLogger(db, clock), new OutboxService(db), new TransactionLimitsProvider(db),
            NewFreeze(db, clock), clock, NullLogger<FraudFlagService>.Instance)
            .ApproveAsync(flagId, _seller.Id, "checked", CancellationToken.None);
        Assert.IsType<ApproveFlagOutcome.Success>(outcome);
        return (await ReadAsync(id)).AcceptDeadline!.Value - clock.GetUtcNow().UtcDateTime;
    }

    private async Task FreezeAsync(Guid id, TimeProvider clock)
    {
        await using var db = NewContext();
        var row = await db.Set<Transaction>().SingleAsync(t => t.Id == id);
        await NewFreeze(db, clock).FreezeAsync(row, TimeoutFreezeReason.MAINTENANCE, CancellationToken.None);
        await db.SaveChangesAsync();
    }

    private static TimeoutFreezeService NewFreeze(AppDbContext db, TimeProvider clock) =>
        new(db, Mock.Of<IBackgroundJobScheduler>(), Mock.Of<ITimeoutSchedulingService>(), clock);

    private async Task<RestartRecoveryResult> RunPassAsync(
        TimeProvider clock, IAuditLogger? audit = null, IInterceptor? interceptor = null)
    {
        await using var db = NewContext(interceptor);
        var scheduler = new Mock<IBackgroundJobScheduler>();
        scheduler.Setup(s => s.Schedule(It.IsAny<System.Linq.Expressions.Expression<Action<ITimeoutExecutor>>>(), It.IsAny<TimeSpan>()))
            .Returns(() => Guid.NewGuid().ToString("N"));
        return await new RestartRecoveryService(
            db, new TimeoutSchedulingService(db, scheduler.Object, clock), audit ?? new AuditLogger(db, clock), clock,
            Options.Create(new TimeoutSchedulingOptions { RecoveryThresholdSeconds = 60 }),
            NullLogger<RestartRecoveryService>.Instance).RunAsync(CancellationToken.None);
    }

    private static IAuditLogger BrokenAudit()
    {
        var audit = new Mock<IAuditLogger>();
        audit.Setup(a => a.LogAsync(It.IsAny<AuditLogEntry>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("the database went away"));
        return audit.Object;
    }

    private AppDbContext NewContext(IInterceptor? interceptor = null)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(ConnectionString);
        if (interceptor is not null) options.AddInterceptors(interceptor);
        return new AppDbContext(options.Options);
    }

    private async Task<Transaction> ReadAsync(Guid id)
    {
        await using var db = NewContext();
        return await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == id);
    }

    private async Task<DateTime> HeartbeatAsync()
    {
        await using var db = NewContext();
        return (await db.Set<SystemHeartbeat>().AsNoTracking().SingleAsync(h => h.Id == SeedConstants.SystemHeartbeatId)).LastHeartbeat;
    }

    private async Task StampHeartbeatAsync(DateTime at)
    {
        await using var db = NewContext();
        var heartbeat = await db.Set<SystemHeartbeat>().SingleAsync(h => h.Id == SeedConstants.SystemHeartbeatId);
        heartbeat.LastHeartbeat = at;
        await db.SaveChangesAsync();
    }

    private async Task<Guid> AddAsync(TransactionStatus status, DateTime deadline, Action<Transaction>? adjust = null, DateTime? createdAt = null)
    {
        await using var db = NewContext();
        var hasBuyer = status is not (TransactionStatus.CREATED or TransactionStatus.FLAGGED);
        var buyer = hasBuyer ? NewUser() : null;
        if (buyer is not null) db.Set<User>().Add(buyer);
        var transaction = new Transaction
        {
            Id = Guid.NewGuid(),
            Status = status,
            SellerId = _seller.Id,
            BuyerId = buyer?.Id,
            Network = hasBuyer ? BlockchainNetwork.TRON : null,
            BuyerRefundAddress = hasBuyer ? Wallet : null,
            SellerPayoutAddress = Wallet,
            BuyerIdentificationMethod = BuyerIdentificationMethod.OPEN_LINK,
            InviteToken = "tok-" + Guid.NewGuid().ToString("N")[..12],
            ItemAssetId = Guid.NewGuid().ToString("N")[..16],
            ItemClassId = "class",
            ItemName = "AK-47 | Redline",
            StablecoinType = StablecoinType.USDT,
            Price = 100m,
            CommissionRate = 0.02m,
            CommissionAmount = 2m,
            TotalAmount = 102m,
            PaymentTimeoutMinutes = 1440,
            AcceptDeadline = status == TransactionStatus.CREATED ? deadline : null,
            SellerConfirmDeadline = status == TransactionStatus.ACCEPTED ? deadline : null,
            PaymentDeadline = status == TransactionStatus.SELLER_CONFIRMED ? deadline : null,
            DeliveryDeadline = status == TransactionStatus.PAYMENT_RECEIVED ? deadline : null,
        };
        adjust?.Invoke(transaction);
        db.Set<Transaction>().Add(transaction);
        await db.SaveChangesAsync();
        // The row is older than the outage; the context stamps it with the current time.
        await db.Set<Transaction>().Where(t => t.Id == transaction.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.CreatedAt, createdAt ?? deadline - TimeSpan.FromDays(1)));
        return transaction.Id;
    }

    private static User NewUser() => new()
    {
        Id = Guid.NewGuid(),
        SteamId = "7656" + Random.Shared.NextInt64(1_000_000_000_000L, 9_999_999_999_999L),
        SteamDisplayName = "User",
    };

    /// <summary>Runs the step once, just before the pass reads its transactions.</summary>
    private sealed class BeforeTheRowsAreRead(Func<Task> step) : DbCommandInterceptor
    {
        private Func<Task>? _step = step;

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FROM [Transactions]", StringComparison.Ordinal)
                && Interlocked.Exchange(ref _step, null) is { } once)
            {
                await once();
            }
            return result;
        }
    }

    private sealed class Fault
    {
        public volatile bool Active;
        public int Calls;
    }

    private sealed class FaultyRecovery(IRestartRecoveryService inner, Fault fault) : IRestartRecoveryService
    {
        public Task<RestartRecoveryResult> RunAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref fault.Calls);
            if (fault.Active) throw new InvalidOperationException("the database went away");
            return inner.RunAsync(cancellationToken);
        }
    }
}
