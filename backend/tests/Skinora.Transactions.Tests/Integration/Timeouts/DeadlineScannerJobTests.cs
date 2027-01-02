using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Shared.Tests.Integration;
using Skinora.Transactions.Application.Delivery;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Application.Timeouts;
using Skinora.Transactions.Tests.Helpers;
using Skinora.Transactions.Domain.Entities;
using Skinora.Transactions.Infrastructure.Persistence;
using Skinora.Users.Domain.Entities;
using Skinora.Users.Infrastructure.Persistence;

namespace Skinora.Transactions.Tests.Integration.Timeouts;

/// <summary>
/// Integration coverage for <see cref="DeadlineScannerJob"/> (T47, 05 §4.4
/// "Aşama ayrımı": scanner-driven for non-payment phases).
/// </summary>
public class DeadlineScannerJobTests : IntegrationTestBase
{
    static DeadlineScannerJobTests()
    {
        UsersModuleDbRegistration.RegisterUsersModule();
        TransactionsModuleDbRegistration.RegisterTransactionsModule();
        Skinora.Platform.Infrastructure.Persistence.PlatformModuleDbRegistration.RegisterPlatformModule();
    }

    private FakeTimeProvider _clock = null!;
    private CapturingJobScheduler _scheduler = null!;
    private User _seller = null!;

    protected override async Task SeedAsync(AppDbContext context)
    {
        _seller = new User
        {
            Id = Guid.NewGuid(),
            SteamId = TimeoutTestFixtures.SellerSteamId,
            SteamDisplayName = "Seller",
        };
        context.Set<User>().Add(_seller);
        await context.SaveChangesAsync();
        _clock = new FakeTimeProvider(new DateTimeOffset(2026, 5, 2, 12, 0, 0, TimeSpan.Zero));
        _scheduler = new CapturingJobScheduler();
    }

    /// <summary>
    /// T127 — scanner wired to a caller-supplied delivery round. What the round
    /// itself concludes from Steam is <see cref="Delivery.DeliveryTimeoutRoundTests"/>;
    /// here the question is only what the scanner does with each answer.
    /// </summary>
    private DeadlineScannerJob CreateSut(IDeliveryTimeoutRound round) =>
        new(Context, _scheduler, _clock,
            TimeoutTestFixtures.NoOpSideEffects(),
            TimeoutTestFixtures.NoOpPostCancelMonitor(),
            TimeoutTestFixtures.NoOpReputationRefresher(),
            round,
            TimeoutTestFixtures.NoOpWarnings(),
            new FakeSteamTradeEligibilityChecker(),
            TimeoutTestFixtures.Options(),
            NullLogger<DeadlineScannerJob>.Instance);

    [Fact]
    public async Task Scanner_Fires_Timeout_On_Overdue_CREATED()
    {
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var transaction = TimeoutTestFixtures.NewTransaction(
            _seller.Id, TransactionStatus.CREATED, nowUtc,
            acceptDeadline: nowUtc.AddMinutes(-1));
        Context.Set<Transaction>().Add(transaction);
        await Context.SaveChangesAsync();

        var sut = new DeadlineScannerJob(
            Context, _scheduler, _clock,
            TimeoutTestFixtures.NoOpSideEffects(),
            TimeoutTestFixtures.NoOpPostCancelMonitor(),
            TimeoutTestFixtures.NoOpReputationRefresher(),
            TimeoutTestFixtures.NoOpDeliveryRound(),
            TimeoutTestFixtures.NoOpWarnings(),
            new FakeSteamTradeEligibilityChecker(),
            TimeoutTestFixtures.Options(),
            NullLogger<DeadlineScannerJob>.Instance);
        await sut.ScanAndRescheduleAsync();

        var persisted = await Context.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == transaction.Id);
        Assert.Equal(TransactionStatus.CANCELLED_TIMEOUT, persisted.Status);
        Assert.Equal(CancelledByType.TIMEOUT, persisted.CancelledBy);
    }

    [Fact]
    public async Task Scanner_Asks_The_NonDelivery_Sanction_For_Each_Timed_Out_Transaction_After_The_Flush()
    {
        // 02 §14.2 — the scanner does not decide which timeouts are non-delivery
        // events (the evaluator does, from the flushed history row); its job is
        // to ask for EVERY transaction it timed out, and to ask after the write.
        // Asked before, the evaluator would read the pre-timeout status.
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var first = TimeoutTestFixtures.NewTransaction(
            _seller.Id, TransactionStatus.CREATED, nowUtc, acceptDeadline: nowUtc.AddMinutes(-1));
        var second = TimeoutTestFixtures.NewTransaction(
            _seller.Id, TransactionStatus.CREATED, nowUtc, acceptDeadline: nowUtc.AddMinutes(-2));
        var notDue = TimeoutTestFixtures.NewTransaction(
            _seller.Id, TransactionStatus.CREATED, nowUtc, acceptDeadline: nowUtc.AddHours(1));
        Context.Set<Transaction>().AddRange(first, second, notDue);
        await Context.SaveChangesAsync();
        var refresher = new RecordingNonDeliveryRefresher(Context);

        var sut = new DeadlineScannerJob(
            Context, _scheduler, _clock,
            TimeoutTestFixtures.NoOpSideEffects(),
            TimeoutTestFixtures.NoOpPostCancelMonitor(),
            refresher,
            TimeoutTestFixtures.NoOpDeliveryRound(),
            TimeoutTestFixtures.NoOpWarnings(),
            new FakeSteamTradeEligibilityChecker(),
            TimeoutTestFixtures.Options(),
            NullLogger<DeadlineScannerJob>.Instance);
        await sut.ScanAndRescheduleAsync();

        Assert.Equal(
            new[] { first.Id, second.Id }.OrderBy(id => id),
            refresher.NonDeliveryCalls.Select(c => c.TransactionId).OrderBy(id => id));
        Assert.All(refresher.NonDeliveryCalls, c => Assert.Equal(TransactionStatus.CANCELLED_TIMEOUT, c.StatusInDb));
    }

    /// <summary>
    /// <b>08 §2.2a — the ACCEPTED half of the same defect the delivery round
    /// fixes one phase later.</b>
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>confirm-ready</c> refuses with 403 <c>BUYER_STEAM_ACCOUNT_*</c> while
    /// the buyer is limited or inside Steam's 15-day wait, so the seller cannot
    /// confirm, <c>SellerConfirmDeadline</c> expires, and 06 §3.1 charges the
    /// lapse to the seller for obeying a gate the platform itself shut.
    /// </para>
    /// <para>
    /// The timeout still fires — the buyer's money and the seller's item must
    /// not be held hostage to it. Only the attribution changes.
    /// </para>
    /// </remarks>
    [Theory]
    [InlineData(SteamTradeEligibilityStatus.Limited, true)]
    [InlineData(SteamTradeEligibilityStatus.TooNew, true)]
    // Absence of information is not evidence that the buyer blocked anything:
    // a Steam outage must not clear a seller who simply never confirmed.
    [InlineData(SteamTradeEligibilityStatus.Unknown, false)]
    [InlineData(SteamTradeEligibilityStatus.Eligible, false)]
    public async Task Accepted_Timeout_Is_Stamped_Only_On_A_Positive_Buyer_Finding(
        SteamTradeEligibilityStatus buyerStatus, bool expectStamp)
    {
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var transaction = TimeoutTestFixtures.NewTransaction(
            _seller.Id, TransactionStatus.ACCEPTED, nowUtc,
            sellerConfirmDeadline: nowUtc.AddMinutes(-1),
            buyerId: (await TimeoutTestFixtures.AddBuyerAsync(Context)).Id,
            buyerRefundAddress: TimeoutTestFixtures.ValidWallet);
        Context.Set<Transaction>().Add(transaction);
        await Context.SaveChangesAsync();

        var eligibility = buyerStatus switch
        {
            SteamTradeEligibilityStatus.Limited => FakeSteamTradeEligibilityChecker.Limited(),
            SteamTradeEligibilityStatus.TooNew => FakeSteamTradeEligibilityChecker.TooNew(4),
            SteamTradeEligibilityStatus.Unknown => FakeSteamTradeEligibilityChecker.Unknown(),
            _ => new FakeSteamTradeEligibilityChecker(),
        };

        var sut = new DeadlineScannerJob(
            Context, _scheduler, _clock,
            TimeoutTestFixtures.NoOpSideEffects(),
            TimeoutTestFixtures.NoOpPostCancelMonitor(),
            TimeoutTestFixtures.NoOpReputationRefresher(),
            TimeoutTestFixtures.NoOpDeliveryRound(),
            TimeoutTestFixtures.NoOpWarnings(),
            eligibility,
            TimeoutTestFixtures.Options(),
            NullLogger<DeadlineScannerJob>.Instance);
        await sut.ScanAndRescheduleAsync();

        var persisted = await Context.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == transaction.Id);
        Assert.Equal(TransactionStatus.CANCELLED_TIMEOUT, persisted.Status);
        if (expectStamp)
            Assert.Equal(nowUtc, persisted.TimeoutBlockedByCounterpartyAt);
        else
            Assert.Null(persisted.TimeoutBlockedByCounterpartyAt);
    }

    [Fact]
    public async Task Scanner_Fires_Timeout_On_Overdue_ACCEPTED()
    {
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var transaction = TimeoutTestFixtures.NewTransaction(
            _seller.Id, TransactionStatus.ACCEPTED, nowUtc,
            sellerConfirmDeadline: nowUtc.AddMinutes(-1),
            buyerId: (await TimeoutTestFixtures.AddBuyerAsync(Context)).Id,
            buyerRefundAddress: TimeoutTestFixtures.ValidWallet);
        Context.Set<Transaction>().Add(transaction);
        await Context.SaveChangesAsync();

        var sut = new DeadlineScannerJob(
            Context, _scheduler, _clock,
            TimeoutTestFixtures.NoOpSideEffects(),
            TimeoutTestFixtures.NoOpPostCancelMonitor(),
            TimeoutTestFixtures.NoOpReputationRefresher(),
            TimeoutTestFixtures.NoOpDeliveryRound(),
            TimeoutTestFixtures.NoOpWarnings(),
            new FakeSteamTradeEligibilityChecker(),
            TimeoutTestFixtures.Options(),
            NullLogger<DeadlineScannerJob>.Instance);
        await sut.ScanAndRescheduleAsync();

        var persisted = await Context.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == transaction.Id);
        Assert.Equal(TransactionStatus.CANCELLED_TIMEOUT, persisted.Status);
    }

    /// <summary>
    /// T127 — an overdue <c>DeliveryDeadline</c> no longer decides anything on
    /// its own: the scanner runs the 05 §4.4 verification round and does only
    /// what that round concludes. When it concludes nothing, the transaction
    /// stays exactly where it was.
    /// </summary>
    /// <remarks>
    /// The row must also stay SCANNABLE — nothing is stamped or consumed — so a
    /// later pass, once the platform can see again, still finds it. The rescan
    /// below is the assertion for that, not a repetition.
    /// </remarks>
    [Fact]
    public async Task Scanner_Holds_An_Overdue_Delivery_When_The_Round_Concludes_Nothing()
    {
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var transaction = TimeoutTestFixtures.NewTransaction(
            _seller.Id, TransactionStatus.PAYMENT_RECEIVED, nowUtc,
            deliveryDeadline: nowUtc.AddMinutes(-1),
            buyerId: (await TimeoutTestFixtures.AddBuyerAsync(Context)).Id,
            buyerRefundAddress: TimeoutTestFixtures.ValidWallet);
        Context.Set<Transaction>().Add(transaction);
        await Context.SaveChangesAsync();

        var round = TimeoutTestFixtures.NoOpDeliveryRound();
        var sut = CreateSut(round);
        await sut.ScanAndRescheduleAsync();
        await sut.ScanAndRescheduleAsync();

        // The round was consulted on both passes — the deadline is what makes
        // the row eligible, and only the round makes it terminal.
        Assert.Equal([transaction.Id, transaction.Id], round.Rounds);

        var persisted = await Context.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == transaction.Id);
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, persisted.Status);
        Assert.Null(persisted.CancelledAt);
        Assert.Null(persisted.CancelledBy);
        Assert.Equal(nowUtc.AddMinutes(-1), persisted.DeliveryDeadline);
    }

    /// <summary>
    /// The other half: when the round does authorise a cancellation, the
    /// transaction joins the shared timeout path and is cancelled like any
    /// other phase (03 §4.4 steps 2–7).
    /// </summary>
    [Fact]
    public async Task Scanner_Cancels_An_Overdue_Delivery_When_The_Round_Authorises_It()
    {
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var transaction = TimeoutTestFixtures.NewTransaction(
            _seller.Id, TransactionStatus.PAYMENT_RECEIVED, nowUtc,
            deliveryDeadline: nowUtc.AddMinutes(-1),
            buyerId: (await TimeoutTestFixtures.AddBuyerAsync(Context)).Id,
            buyerRefundAddress: TimeoutTestFixtures.ValidWallet);
        Context.Set<Transaction>().Add(transaction);
        await Context.SaveChangesAsync();

        var round = TimeoutTestFixtures.NoOpDeliveryRound();
        round.Decision = DeliveryTimeoutDecision.Cancel;
        await CreateSut(round).ScanAndRescheduleAsync();

        var persisted = await Context.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == transaction.Id);
        Assert.Equal(TransactionStatus.CANCELLED_TIMEOUT, persisted.Status);
        Assert.Equal(CancelledByType.TIMEOUT, persisted.CancelledBy);

        // WP15 — the cancellation is attributed through the shared path, so the
        // audit row the reputation map reads exists (06 §3.1, §3.6).
        var history = await Context.Set<TransactionHistory>().AsNoTracking()
            .SingleAsync(h => h.TransactionId == transaction.Id);
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, history.PreviousStatus);
        Assert.Equal(nameof(TransactionTrigger.Timeout), history.Trigger);
    }

    /// <summary>
    /// A round costs up to two rate-limited Steam reads (08 §2.2), so the
    /// delivery phase drains in deadline order under its own budget rather than
    /// saturating the sidecar queue on one pass.
    /// </summary>
    [Fact]
    public async Task Scanner_Caps_Delivery_Verification_Rounds_Per_Pass()
    {
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var buyerId = (await TimeoutTestFixtures.AddBuyerAsync(Context)).Id;

        var oldest = TimeoutTestFixtures.NewTransaction(
            _seller.Id, TransactionStatus.PAYMENT_RECEIVED, nowUtc,
            deliveryDeadline: nowUtc.AddMinutes(-30), buyerId: buyerId,
            buyerRefundAddress: TimeoutTestFixtures.ValidWallet);
        Context.Set<Transaction>().Add(oldest);
        for (var i = 0; i < 3; i++)
        {
            Context.Set<Transaction>().Add(TimeoutTestFixtures.NewTransaction(
                _seller.Id, TransactionStatus.PAYMENT_RECEIVED, nowUtc,
                deliveryDeadline: nowUtc.AddMinutes(-1 - i), buyerId: buyerId,
                buyerRefundAddress: TimeoutTestFixtures.ValidWallet));
        }
        await Context.SaveChangesAsync();

        var round = TimeoutTestFixtures.NoOpDeliveryRound();
        var sut = new DeadlineScannerJob(
            Context, _scheduler, _clock,
            TimeoutTestFixtures.NoOpSideEffects(),
            TimeoutTestFixtures.NoOpPostCancelMonitor(),
            TimeoutTestFixtures.NoOpReputationRefresher(),
            round,
            TimeoutTestFixtures.NoOpWarnings(),
            TimeoutTestFixtures.NoOpTradeEligibility(),
            TimeoutTestFixtures.Options(deliveryVerificationBatchSize: 1),
            NullLogger<DeadlineScannerJob>.Instance);
        await sut.ScanAndRescheduleAsync();

        // Exactly one round, and it went to the transaction that has been
        // waiting longest.
        Assert.Equal([oldest.Id], round.Rounds);
    }

    /// <summary>
    /// Held delivery rows must not eat the batch. Three of the five verdicts
    /// leave a row in PAYMENT_RECEIVED and permanently overdue, so sharing
    /// <c>DeadlineScannerBatchSize</c> with them would let a handful of stuck
    /// transactions silently stop every accept / seller-confirm / payment
    /// timeout in the system — the hazard T124 named, which survives T127.
    /// </summary>
    [Fact]
    public async Task Scanner_Still_Consumes_Other_Phases_When_Held_Delivery_Rows_Pile_Up()
    {
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var buyerId = (await TimeoutTestFixtures.AddBuyerAsync(Context)).Id;

        for (var i = 0; i < 3; i++)
        {
            Context.Set<Transaction>().Add(TimeoutTestFixtures.NewTransaction(
                _seller.Id, TransactionStatus.PAYMENT_RECEIVED, nowUtc,
                deliveryDeadline: nowUtc.AddMinutes(-10 - i),
                buyerId: buyerId,
                buyerRefundAddress: TimeoutTestFixtures.ValidWallet));
        }

        var accept = TimeoutTestFixtures.NewTransaction(
            _seller.Id, TransactionStatus.CREATED, nowUtc,
            acceptDeadline: nowUtc.AddMinutes(-1));
        Context.Set<Transaction>().Add(accept);
        await Context.SaveChangesAsync();

        // Batch of one: if the gated rows shared this query they would win the
        // single slot on every pass and the CREATED row would never time out.
        var sut = new DeadlineScannerJob(
            Context, _scheduler, _clock,
            TimeoutTestFixtures.NoOpSideEffects(),
            TimeoutTestFixtures.NoOpPostCancelMonitor(),
            TimeoutTestFixtures.NoOpReputationRefresher(),
            TimeoutTestFixtures.NoOpDeliveryRound(),
            TimeoutTestFixtures.NoOpWarnings(),
            TimeoutTestFixtures.NoOpTradeEligibility(),
            TimeoutTestFixtures.Options(batchSize: 1),
            NullLogger<DeadlineScannerJob>.Instance);
        await sut.ScanAndRescheduleAsync();

        var persistedAccept = await Context.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == accept.Id);
        Assert.Equal(TransactionStatus.CANCELLED_TIMEOUT, persistedAccept.Status);

        var stillPending = await Context.Set<Transaction>().AsNoTracking()
            .CountAsync(t => t.Status == TransactionStatus.PAYMENT_RECEIVED);
        Assert.Equal(3, stillPending);
    }

    /// <summary>
    /// <b>Finding B2 — the other half of the same hazard.</b> Protecting the
    /// three self-deciding phases from the held rows (the test above) said
    /// nothing about protecting the DELIVERY phase from them.
    /// </summary>
    /// <remarks>
    /// Held rows never leave this query: no arm moves <c>DeliveryDeadline</c> or
    /// the status. Ordered by deadline they are the oldest, so they occupy the
    /// window permanently — and a delivery that expires afterwards is never
    /// examined at all. Ordering by "when did we last look", nulls first, is
    /// what makes that impossible.
    /// </remarks>
    [Fact]
    public async Task Scanner_Examines_A_Never_Rounded_Delivery_Before_Held_Ones()
    {
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var buyerId = (await TimeoutTestFixtures.AddBuyerAsync(Context)).Id;

        // Three rows that have been held for hours — the oldest deadlines in the
        // system, and all examined moments ago.
        for (var i = 0; i < 3; i++)
        {
            var held = TimeoutTestFixtures.NewTransaction(
                _seller.Id, TransactionStatus.PAYMENT_RECEIVED, nowUtc,
                deliveryDeadline: nowUtc.AddHours(-5 - i), buyerId: buyerId,
                buyerRefundAddress: TimeoutTestFixtures.ValidWallet);
            held.DeliveryRoundAt = nowUtc.AddSeconds(-30);
            Context.Set<Transaction>().Add(held);
        }

        // And one delivery that just expired and has never had a round.
        var fresh = TimeoutTestFixtures.NewTransaction(
            _seller.Id, TransactionStatus.PAYMENT_RECEIVED, nowUtc,
            deliveryDeadline: nowUtc.AddMinutes(-1), buyerId: buyerId,
            buyerRefundAddress: TimeoutTestFixtures.ValidWallet);
        Context.Set<Transaction>().Add(fresh);
        await Context.SaveChangesAsync();

        var round = TimeoutTestFixtures.NoOpDeliveryRound(_clock);
        var sut = new DeadlineScannerJob(
            Context, _scheduler, _clock,
            TimeoutTestFixtures.NoOpSideEffects(),
            TimeoutTestFixtures.NoOpPostCancelMonitor(),
            TimeoutTestFixtures.NoOpReputationRefresher(),
            round,
            TimeoutTestFixtures.NoOpWarnings(),
            TimeoutTestFixtures.NoOpTradeEligibility(),
            TimeoutTestFixtures.Options(deliveryVerificationBatchSize: 1),
            NullLogger<DeadlineScannerJob>.Instance);
        await sut.ScanAndRescheduleAsync();

        // Under deadline ordering the five-hour-old held row would have taken
        // the only slot, on this pass and on every pass after it.
        Assert.Equal([fresh.Id], round.Rounds);
    }

    /// <summary>
    /// The rotation the fairness ordering buys: a backlog larger than the
    /// per-pass budget drains across passes instead of the head of the queue
    /// consuming it forever.
    /// </summary>
    [Fact]
    public async Task Scanner_Rotates_The_Delivery_Window_Across_Passes()
    {
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var buyerId = (await TimeoutTestFixtures.AddBuyerAsync(Context)).Id;

        for (var i = 0; i < 3; i++)
        {
            Context.Set<Transaction>().Add(TimeoutTestFixtures.NewTransaction(
                _seller.Id, TransactionStatus.PAYMENT_RECEIVED, nowUtc,
                deliveryDeadline: nowUtc.AddMinutes(-10 - i), buyerId: buyerId,
                buyerRefundAddress: TimeoutTestFixtures.ValidWallet));
        }
        await Context.SaveChangesAsync();

        var round = TimeoutTestFixtures.NoOpDeliveryRound(_clock);
        var sut = new DeadlineScannerJob(
            Context, _scheduler, _clock,
            TimeoutTestFixtures.NoOpSideEffects(),
            TimeoutTestFixtures.NoOpPostCancelMonitor(),
            TimeoutTestFixtures.NoOpReputationRefresher(),
            round,
            TimeoutTestFixtures.NoOpWarnings(),
            TimeoutTestFixtures.NoOpTradeEligibility(),
            TimeoutTestFixtures.Options(deliveryVerificationBatchSize: 1),
            NullLogger<DeadlineScannerJob>.Instance);

        for (var pass = 0; pass < 3; pass++)
        {
            await sut.ScanAndRescheduleAsync();
            _clock.Advance(TimeSpan.FromSeconds(30));
        }

        // Three passes, three DISTINCT transactions. Before the fix all three
        // passes went to the same oldest row.
        Assert.Equal(3, round.Rounds.Distinct().Count());
    }

    /// <summary>
    /// The re-check interval throttles a held row without retiring it: 08 §2.3
    /// does not let the platform treat "cannot see" as settled, and an
    /// unreadable inventory can become readable.
    /// </summary>
    [Fact]
    public async Task Scanner_Re_Examines_A_Held_Delivery_Once_The_Recheck_Interval_Passes()
    {
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var buyerId = (await TimeoutTestFixtures.AddBuyerAsync(Context)).Id;

        var due = TimeoutTestFixtures.NewTransaction(
            _seller.Id, TransactionStatus.PAYMENT_RECEIVED, nowUtc,
            deliveryDeadline: nowUtc.AddHours(-2), buyerId: buyerId,
            buyerRefundAddress: TimeoutTestFixtures.ValidWallet);
        due.DeliveryRoundAt = nowUtc.AddSeconds(-901);

        var tooRecent = TimeoutTestFixtures.NewTransaction(
            _seller.Id, TransactionStatus.PAYMENT_RECEIVED, nowUtc,
            deliveryDeadline: nowUtc.AddHours(-3), buyerId: buyerId,
            buyerRefundAddress: TimeoutTestFixtures.ValidWallet);
        tooRecent.DeliveryRoundAt = nowUtc.AddSeconds(-899);

        Context.Set<Transaction>().AddRange(due, tooRecent);
        await Context.SaveChangesAsync();

        var round = TimeoutTestFixtures.NoOpDeliveryRound(_clock);
        var sut = new DeadlineScannerJob(
            Context, _scheduler, _clock,
            TimeoutTestFixtures.NoOpSideEffects(),
            TimeoutTestFixtures.NoOpPostCancelMonitor(),
            TimeoutTestFixtures.NoOpReputationRefresher(),
            round,
            TimeoutTestFixtures.NoOpWarnings(),
            TimeoutTestFixtures.NoOpTradeEligibility(),
            TimeoutTestFixtures.Options(deliveryRoundRecheckSeconds: 900),
            NullLogger<DeadlineScannerJob>.Instance);
        await sut.ScanAndRescheduleAsync();

        Assert.Equal([due.Id], round.Rounds);
    }

    [Fact]
    public async Task Scanner_Skips_Overdue_When_Frozen()
    {
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var transaction = TimeoutTestFixtures.NewTransaction(
            _seller.Id, TransactionStatus.CREATED, nowUtc,
            acceptDeadline: nowUtc.AddMinutes(-30),
            timeoutFrozenAt: nowUtc.AddMinutes(-25));
        transaction.TimeoutFreezeReason = TimeoutFreezeReason.MAINTENANCE;
        transaction.TimeoutRemainingSeconds = 1800; // CK_Transactions_FreezeActive
        Context.Set<Transaction>().Add(transaction);
        await Context.SaveChangesAsync();

        var sut = new DeadlineScannerJob(
            Context, _scheduler, _clock,
            TimeoutTestFixtures.NoOpSideEffects(),
            TimeoutTestFixtures.NoOpPostCancelMonitor(),
            TimeoutTestFixtures.NoOpReputationRefresher(),
            TimeoutTestFixtures.NoOpDeliveryRound(),
            TimeoutTestFixtures.NoOpWarnings(),
            new FakeSteamTradeEligibilityChecker(),
            TimeoutTestFixtures.Options(),
            NullLogger<DeadlineScannerJob>.Instance);
        await sut.ScanAndRescheduleAsync();

        var persisted = await Context.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == transaction.Id);
        Assert.Equal(TransactionStatus.CREATED, persisted.Status);
    }

    [Fact]
    public async Task Scanner_Skips_Overdue_When_OnHold()
    {
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var transaction = TimeoutTestFixtures.NewTransaction(
            _seller.Id, TransactionStatus.CREATED, nowUtc,
            acceptDeadline: nowUtc.AddMinutes(-30),
            isOnHold: true,
            timeoutFrozenAt: nowUtc.AddMinutes(-30));
        transaction.TimeoutFreezeReason = TimeoutFreezeReason.EMERGENCY_HOLD;
        transaction.TimeoutRemainingSeconds = 1800; // CK_Transactions_FreezeActive
        // CK_Transactions_Hold — emergency-hold fields must accompany IsOnHold=true.
        transaction.EmergencyHoldAt = nowUtc.AddMinutes(-30);
        transaction.EmergencyHoldReason = "test";
        transaction.EmergencyHoldByAdminId = _seller.Id; // any User Id satisfies the FK
        Context.Set<Transaction>().Add(transaction);
        await Context.SaveChangesAsync();

        var sut = new DeadlineScannerJob(
            Context, _scheduler, _clock,
            TimeoutTestFixtures.NoOpSideEffects(),
            TimeoutTestFixtures.NoOpPostCancelMonitor(),
            TimeoutTestFixtures.NoOpReputationRefresher(),
            TimeoutTestFixtures.NoOpDeliveryRound(),
            TimeoutTestFixtures.NoOpWarnings(),
            new FakeSteamTradeEligibilityChecker(),
            TimeoutTestFixtures.Options(),
            NullLogger<DeadlineScannerJob>.Instance);
        await sut.ScanAndRescheduleAsync();

        var persisted = await Context.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == transaction.Id);
        Assert.Equal(TransactionStatus.CREATED, persisted.Status);
    }

    [Fact]
    public async Task Scanner_Reschedules_Itself()
    {
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        // Empty DB — scanner should still self-reschedule.
        var sut = new DeadlineScannerJob(
            Context, _scheduler, _clock,
            TimeoutTestFixtures.NoOpSideEffects(),
            TimeoutTestFixtures.NoOpPostCancelMonitor(),
            TimeoutTestFixtures.NoOpReputationRefresher(),
            TimeoutTestFixtures.NoOpDeliveryRound(),
            TimeoutTestFixtures.NoOpWarnings(),
            TimeoutTestFixtures.NoOpTradeEligibility(),
            TimeoutTestFixtures.Options(scannerSeconds: 45),
            NullLogger<DeadlineScannerJob>.Instance);

        await sut.ScanAndRescheduleAsync();

        var rescheduled = Assert.Single(_scheduler.ScheduledCalls);
        Assert.Equal(typeof(IDeadlineScannerJob), rescheduled.TargetType);
        Assert.Equal(TimeSpan.FromSeconds(45), rescheduled.Delay);
    }

    [Fact]
    public async Task Scanner_Skips_Future_Deadlines()
    {
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var transaction = TimeoutTestFixtures.NewTransaction(
            _seller.Id, TransactionStatus.CREATED, nowUtc,
            acceptDeadline: nowUtc.AddMinutes(30));
        Context.Set<Transaction>().Add(transaction);
        await Context.SaveChangesAsync();

        var sut = new DeadlineScannerJob(
            Context, _scheduler, _clock,
            TimeoutTestFixtures.NoOpSideEffects(),
            TimeoutTestFixtures.NoOpPostCancelMonitor(),
            TimeoutTestFixtures.NoOpReputationRefresher(),
            TimeoutTestFixtures.NoOpDeliveryRound(),
            TimeoutTestFixtures.NoOpWarnings(),
            new FakeSteamTradeEligibilityChecker(),
            TimeoutTestFixtures.Options(),
            NullLogger<DeadlineScannerJob>.Instance);
        await sut.ScanAndRescheduleAsync();

        var persisted = await Context.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == transaction.Id);
        Assert.Equal(TransactionStatus.CREATED, persisted.Status);
    }

    // ---------- WP7: delivery-phase timeout warning ----------

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Delivery_Warning_Is_Dispatched_For_A_Live_Delivery_Window()
    {
        // 02 §3.4 / 03 §4.5 define the warning for ALL timeouts and the
        // delivery phase had none. In P2P the seller who does not deliver is
        // recorded as at fault (06 §3.1), so an unannounced clock penalises
        // someone who was never told.
        await SetWarningRatioAsync("0.5");
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var buyer = await TimeoutTestFixtures.AddBuyerAsync(Context);
        var tx = TimeoutTestFixtures.NewTransaction(
            _seller.Id, TransactionStatus.PAYMENT_RECEIVED, nowUtc, buyerId: buyer.Id);
        tx.DeliveryDeadline = nowUtc.AddHours(1);
        Context.Set<Transaction>().Add(tx);
        await Context.SaveChangesAsync();

        var warnings = TimeoutTestFixtures.NoOpWarnings();
        await CreateSutWithWarnings(warnings).ScanAndRescheduleAsync();

        Assert.Contains(tx.Id, warnings.Warned);
    }

    [Theory]
    [Trait("Category", "Integration")]
    [InlineData(10, false)] // 10 of 60 minutes gone — below 0.5: not yet
    [InlineData(29, false)] // just below the ratio
    [InlineData(31, true)]  // just past the ratio
    [InlineData(45, true)]
    public async Task Delivery_Warning_Waits_For_The_Ratio_Of_The_Delivery_Window(
        int minutesSincePayment, bool expectWarned)
    {
        // T159 (Sepolia provası) — the ratio used to be read and then never
        // applied: every PAYMENT_RECEIVED row was warned on the next sweep,
        // so a seller with a 60-minute window got "59 minutes left" seconds
        // after the payment. The window opens at PaymentReceivedAt.
        await SetWarningRatioAsync("0.5");
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var buyer = await TimeoutTestFixtures.AddBuyerAsync(Context);
        var tx = TimeoutTestFixtures.NewTransaction(
            _seller.Id, TransactionStatus.PAYMENT_RECEIVED, nowUtc, buyerId: buyer.Id);
        tx.PaymentReceivedAt = nowUtc.AddMinutes(-minutesSincePayment);
        tx.DeliveryDeadline = tx.PaymentReceivedAt.Value.AddMinutes(60);
        Context.Set<Transaction>().Add(tx);
        await Context.SaveChangesAsync();

        var warnings = TimeoutTestFixtures.NoOpWarnings();
        await CreateSutWithWarnings(warnings).ScanAndRescheduleAsync();

        Assert.Equal(expectWarned, warnings.Warned.Contains(tx.Id));
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Delivery_Warning_Skips_A_Transaction_Already_Warned()
    {
        // Idempotency rides on TimeoutWarningSentAt — the same column the
        // payment phase uses, which is why this needed no migration. Without
        // it every sweep would re-warn the same seller.
        await SetWarningRatioAsync("0.5");
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var buyer = await TimeoutTestFixtures.AddBuyerAsync(Context);
        var tx = TimeoutTestFixtures.NewTransaction(
            _seller.Id, TransactionStatus.PAYMENT_RECEIVED, nowUtc, buyerId: buyer.Id);
        tx.DeliveryDeadline = nowUtc.AddHours(1);
        tx.TimeoutWarningSentAt = nowUtc.AddMinutes(-5);
        Context.Set<Transaction>().Add(tx);
        await Context.SaveChangesAsync();

        var warnings = TimeoutTestFixtures.NoOpWarnings();
        await CreateSutWithWarnings(warnings).ScanAndRescheduleAsync();

        Assert.DoesNotContain(tx.Id, warnings.Warned);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Delivery_Warning_Is_Disabled_When_The_Ratio_Is_Unset()
    {
        // An operator who turns the warning off turns it off everywhere —
        // the delivery sweep reads the same timeout_warning_ratio the payment
        // phase does (02 §16.2). Turned off EXPLICITLY: the base fixture seeds
        // the setting, so "unset" is a state a test has to create.
        await SetWarningRatioAsync(null);
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var buyer = await TimeoutTestFixtures.AddBuyerAsync(Context);
        var tx = TimeoutTestFixtures.NewTransaction(
            _seller.Id, TransactionStatus.PAYMENT_RECEIVED, nowUtc, buyerId: buyer.Id);
        tx.DeliveryDeadline = nowUtc.AddHours(1);
        Context.Set<Transaction>().Add(tx);
        await Context.SaveChangesAsync();

        var warnings = TimeoutTestFixtures.NoOpWarnings();
        await CreateSutWithWarnings(warnings).ScanAndRescheduleAsync();

        Assert.Empty(warnings.Warned);
    }

    /// <summary>
    /// T232 — one warning loses its row to another writer. The dispatcher and the scanner share
    /// a context, so the unwritten row used to fail every later save of the pass: the other
    /// warnings and every timeout that was due.
    /// </summary>
    [Fact]
    [Trait("Category", "Integration")]
    public async Task A_Warning_That_Cannot_Be_Written_Stops_Neither_The_Others_Nor_The_Timeouts()
    {
        await SetWarningRatioAsync("0.5");
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var buyer = await TimeoutTestFixtures.AddBuyerAsync(Context);
        var deliveries = new List<Transaction>();
        for (var i = 0; i < 2; i++)
        {
            var delivery = TimeoutTestFixtures.NewTransaction(
                _seller.Id, TransactionStatus.PAYMENT_RECEIVED, nowUtc, buyerId: buyer.Id);
            delivery.DeliveryDeadline = nowUtc.AddHours(1);
            deliveries.Add(delivery);
        }
        var overdue = TimeoutTestFixtures.NewTransaction(
            _seller.Id, TransactionStatus.CREATED, nowUtc, acceptDeadline: nowUtc.AddMinutes(-1));
        Context.Set<Transaction>().AddRange([.. deliveries, overdue]);
        await Context.SaveChangesAsync();
        Context.ChangeTracker.Clear();

        var warnings = new FirstWarningLosesItsRow(Context, _clock);
        await CreateSutWithWarnings(warnings).ScanAndRescheduleAsync();

        var rows = await Context.Set<Transaction>().AsNoTracking().ToDictionaryAsync(t => t.Id);
        Assert.NotNull(warnings.Lost);
        Assert.Null(rows[warnings.Lost.Value].TimeoutWarningSentAt);
        Assert.NotNull(rows[deliveries.Single(d => d.Id != warnings.Lost).Id].TimeoutWarningSentAt);
        Assert.Equal(TransactionStatus.CANCELLED_TIMEOUT, rows[overdue.Id].Status);
    }

    /// <summary>The real dispatcher; the first row it warns about changes just before it saves.</summary>
    private sealed class FirstWarningLosesItsRow(AppDbContext db, TimeProvider clock) : IWarningDispatcher
    {
        private readonly WarningDispatcher _inner = new(
            db, new CapturingOutboxService(), clock, NullLogger<WarningDispatcher>.Instance);

        public Guid? Lost { get; private set; }

        public Task DispatchWarningAsync(Guid transactionId) => throw new NotSupportedException();

        public async Task DispatchDeliveryWarningAsync(Guid transactionId)
        {
            if (Lost is null)
            {
                Lost = transactionId;
                // Tracked first, so the dispatcher gets this copy and its old row version.
                await db.Set<Transaction>().SingleAsync(t => t.Id == transactionId);
                await db.Database.ExecuteSqlAsync(
                    $"UPDATE Transactions SET UpdatedAt = UpdatedAt WHERE Id = {transactionId}");
            }
            await _inner.DispatchDeliveryWarningAsync(transactionId);
        }
    }

    private DeadlineScannerJob CreateSutWithWarnings(IWarningDispatcher warnings) =>
        new(Context, _scheduler, _clock,
            TimeoutTestFixtures.NoOpSideEffects(),
            TimeoutTestFixtures.NoOpPostCancelMonitor(),
            TimeoutTestFixtures.NoOpReputationRefresher(),
            TimeoutTestFixtures.NoOpDeliveryRound(),
            warnings,
            TimeoutTestFixtures.NoOpTradeEligibility(),
            TimeoutTestFixtures.Options(),
            NullLogger<DeadlineScannerJob>.Instance);

    /// <summary>
    /// WP7 — the base fixture already seeds `timeout_warning_ratio` (it is one
    /// of the 19 mandatory settings), so this UPDATES rather than inserts.
    /// Passing null models the "operator turned the warning off" case.
    /// </summary>
    private async Task SetWarningRatioAsync(string? value)
    {
        var setting = await Context.Set<Skinora.Platform.Domain.Entities.SystemSetting>()
            .SingleAsync(x => x.Key == "timeout_warning_ratio");
        setting.Value = value;
        setting.IsConfigured = value is not null;
        await Context.SaveChangesAsync();
        Context.ChangeTracker.Clear();
    }

    private sealed class RecordingNonDeliveryRefresher
        : Skinora.Transactions.Application.Reputation.ITransactionReputationRefresher
    {
        private readonly AppDbContext _db;

        public RecordingNonDeliveryRefresher(AppDbContext db) => _db = db;

        public List<(Guid TransactionId, TransactionStatus StatusInDb)> NonDeliveryCalls { get; } = [];

        public Task RefreshAsync(
            Guid sellerId, Guid? buyerId, bool evaluateCooldown, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public async Task EvaluateNonDeliveryAsync(Guid transactionId, CancellationToken cancellationToken)
        {
            var status = await _db.Set<Transaction>()
                .AsNoTracking()
                .Where(t => t.Id == transactionId)
                .Select(t => t.Status)
                .SingleAsync(cancellationToken);
            NonDeliveryCalls.Add((transactionId, status));
        }
    }
}
