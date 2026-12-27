using System.Reflection;
using Hangfire;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Application.Reputation;
using Skinora.Transactions.Application.Settlement;
using Skinora.Transactions.Application.Steam;
using Skinora.Transactions.Domain.Entities;
using Skinora.Transactions.Infrastructure.Persistence;
using Skinora.Users.Domain.Entities;
using Skinora.Users.Infrastructure.Persistence;

namespace Skinora.Transactions.Tests.Unit.Settlement;

/// <summary>
/// T129 — what the job DOES with each verdict (02 §4.5.1, 03 §2.4 step 2).
/// The verdicts themselves are covered by
/// <c>SettlementVerificationServiceTests</c>; here the engine is stubbed so each
/// action can be asserted in isolation.
/// </summary>
/// <remarks>
/// The recurring theme in these assertions is that only two of the five verdicts
/// may move money, and none of the other three may be allowed to drift into
/// doing so by accident — nor, since the fix round, may a parked transaction be
/// allowed to sit with no way out at all.
/// </remarks>
[Trait("Category", "Unit")]
public sealed class SettlementVerificationJobTests : IDisposable
{
    static SettlementVerificationJobTests()
    {
        UsersModuleDbRegistration.RegisterUsersModule();
        TransactionsModuleDbRegistration.RegisterTransactionsModule();
    }

    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly StubVerificationService _verification;
    private readonly StubSettlementSettings _settings;
    private readonly RecordingFlagWriter _flags;
    private readonly RecordingReputationRefresher _reputation;
    private readonly RecordingOutbox _outbox;
    private readonly FakeTimeProvider _clock;
    private readonly SettlementVerificationJob _sut;

    private Guid _sellerId;
    private Guid _buyerId;
    private Guid _adminId;
    private long _seeded;

    public SettlementVerificationJobTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .Options);
        _db.Database.EnsureCreated();

        _settings = new StubSettlementSettings();
        _flags = new RecordingFlagWriter();
        _reputation = new RecordingReputationRefresher(_db);
        _outbox = new RecordingOutbox();
        _clock = new FakeTimeProvider();
        _clock.SetUtcNow(new DateTimeOffset(2026, 8, 24, 12, 0, 0, TimeSpan.Zero));
        _verification = new StubVerificationService(_clock);

        _sut = new SettlementVerificationJob(
            _db, _verification, _settings, _flags, _reputation, _outbox, _clock,
            NullLogger<SettlementVerificationJob>.Instance);
    }

    // ================= Verified =================

    [Fact]
    public async Task Verified_StampsSettlementClearance()
    {
        var tx = await SeedAsync();
        _verification.Result = Verdict(SettlementVerdict.Verified, buyerHoldsItem: true);

        await _sut.ExecuteAsync();

        var persisted = await ReloadAsync(tx.Id);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, persisted.SettlementVerifiedAt);
        Assert.Null(persisted.DeliveryReversedAt);
        Assert.Equal(TransactionStatus.ITEM_DELIVERED, persisted.Status);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, persisted.SettlementCheckedAt);
        Assert.Empty(_outbox.Published);
        Assert.Empty(_flags.Calls);

        // Nothing terminal happened, so the reputation formula has no new input.
        Assert.Empty(_reputation.Calls);
    }

    // ================= Reversal, gate open =================

    [Fact]
    public async Task ReversalSignature_WithGateOpen_RefundsAndFlags()
    {
        var tx = await SeedAsync();
        _settings.ReversalAutoRefundEnabled = true;
        _verification.Result = Verdict(SettlementVerdict.ReversalSignature,
            buyerHoldsItem: false, sellerAssetReturned: true);

        await _sut.ExecuteAsync();

        var persisted = await ReloadAsync(tx.Id);
        Assert.Equal(TransactionStatus.REFUNDED, persisted.Status);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, persisted.DeliveryReversedAt);
        Assert.Null(persisted.SettlementVerifiedAt);

        // CK_Transactions_Cancel — REFUNDED carries the full attribution trail.
        Assert.Equal(CancelledByType.SELLER, persisted.CancelledBy);
        Assert.False(string.IsNullOrWhiteSpace(persisted.CancelReason));
        Assert.NotNull(persisted.CancelledAt);

        // The buyer's money travels the one audited refund pipeline (WP2).
        var refund = Assert.Single(_outbox.Published.OfType<PaymentRefundToBuyerRequestedEvent>());
        Assert.Equal(_buyerId, refund.BuyerId);

        Assert.Single(_outbox.Published.OfType<SettlementReversalDetectedEvent>());
        Assert.Single(_outbox.Published.OfType<TransactionStatusChangedEvent>());

        // 02 §4.5.1 — account-level flag on the SELLER.
        var flag = Assert.Single(_flags.Calls);
        Assert.Equal(_sellerId, flag.UserId);
        Assert.Equal(FraudFlagType.DELIVERY_REVERSED, flag.Type);
        Assert.Contains(tx.Id.ToString(), flag.Details);

        // WP15 — the transition is on the audit trail.
        Assert.True(await _db.Set<TransactionHistory>()
            .AnyAsync(h => h.TransactionId == tx.Id
                && h.NewStatus == TransactionStatus.REFUNDED));
    }

    /// <summary>
    /// 06 §3.1 counts this REFUNDED against the seller, but the rate it feeds is
    /// a denormalised column: writing the formula changed nothing until somebody
    /// asked for the recompute (validator finding B3).
    /// </summary>
    [Fact]
    public async Task ReversalSignature_WithGateOpen_RefreshesTheSellersReputation_AfterTheFlush()
    {
        await SeedAsync();
        _settings.ReversalAutoRefundEnabled = true;
        _verification.Result = Verdict(SettlementVerdict.ReversalSignature,
            buyerHoldsItem: false, sellerAssetReturned: true);

        await _sut.ExecuteAsync();

        var call = Assert.Single(_reputation.Calls);
        Assert.Equal(_sellerId, call.SellerId);
        Assert.Equal(_buyerId, call.BuyerId);

        // The cooldown query counts only the CANCELLED_* statuses; asking it to
        // run over a REFUNDED row would be two guaranteed no-op queries.
        Assert.False(call.EvaluateCooldown);

        // Ordering is the whole finding: the aggregator reads AsNoTracking, so a
        // refresh requested before the save would still see ITEM_DELIVERED and a
        // null DeliveryReversedAt, and the row would miss the denominator.
        Assert.Equal(TransactionStatus.REFUNDED, Assert.Single(_reputation.StatusInDbAtCallTime));
    }

    [Fact]
    public async Task ReversalSignature_WithGateOpen_AsksTheNonDeliverySanction_AfterTheFlush()
    {
        // 02 §14.2 — a reversal is a non-delivery event. The evaluator counts
        // REFUNDED rows by DeliveryReversedAt read with AsNoTracking, so the
        // request must see both already written.
        var tx = await SeedAsync();
        _settings.ReversalAutoRefundEnabled = true;
        _verification.Result = Verdict(SettlementVerdict.ReversalSignature,
            buyerHoldsItem: false, sellerAssetReturned: true);

        await _sut.ExecuteAsync();

        var call = Assert.Single(_reputation.NonDeliveryCalls);
        Assert.Equal(tx.Id, call.TransactionId);
        Assert.Equal(TransactionStatus.REFUNDED, call.StatusInDb);
        Assert.NotNull(call.DeliveryReversedAtInDb);
    }


    // ================= Reversal, gate closed =================

    [Fact]
    public async Task ReversalSignature_WithGateClosed_EscalatesWithoutMovingMoney()
    {
        var tx = await SeedAsync();
        _verification.Result = Verdict(SettlementVerdict.ReversalSignature,
            buyerHoldsItem: false, sellerAssetReturned: true);

        await _sut.ExecuteAsync();

        var persisted = await ReloadAsync(tx.Id);
        Assert.Equal(TransactionStatus.ITEM_DELIVERED, persisted.Status);
        Assert.Null(persisted.DeliveryReversedAt);
        Assert.Null(persisted.SettlementVerifiedAt);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, persisted.SettlementEscalatedAt);

        var review = Assert.Single(_outbox.Published.OfType<SettlementReviewRequiredEvent>());
        Assert.Equal(SettlementReviewReasons.ReversalGated, review.Reason);

        // The reason also lands on the row: the triage query has to be able to
        // separate the classes, and ClearForPayout has to know a departure was
        // observed here.
        Assert.Equal(SettlementReviewReasons.ReversalGated, persisted.SettlementEscalationReason);

        // Nothing that moves money or blames anybody happened.
        Assert.Empty(_outbox.Published.OfType<PaymentRefundToBuyerRequestedEvent>());
        Assert.Empty(_flags.Calls);
        Assert.Empty(_reputation.Calls);
        // The admin decides this one; the sanction counts only observed reversals.
        Assert.Empty(_reputation.NonDeliveryCalls);
    }

    // ================= Ambiguous =================

    [Fact]
    public async Task AmbiguousDeparture_Escalates_AndNeverPaysOrRefunds()
    {
        var tx = await SeedAsync();
        _verification.Result = Verdict(SettlementVerdict.AmbiguousDeparture,
            buyerHoldsItem: false, sellerAssetReturned: false);

        await _sut.ExecuteAsync();

        var persisted = await ReloadAsync(tx.Id);
        Assert.Null(persisted.SettlementVerifiedAt);
        Assert.Null(persisted.DeliveryReversedAt);
        Assert.NotNull(persisted.SettlementEscalatedAt);

        var review = Assert.Single(_outbox.Published.OfType<SettlementReviewRequiredEvent>());
        Assert.Equal(SettlementReviewReasons.AmbiguousDeparture, review.Reason);
    }

    // ================= Inconclusive =================

    [Fact]
    public async Task Inconclusive_BeforeThreshold_RetriesSilently()
    {
        var tx = await SeedAsync(payoutEligibleAt: _clock.GetUtcNow().UtcDateTime.AddHours(-1));
        _verification.Result = Verdict(SettlementVerdict.Inconclusive);

        await _sut.ExecuteAsync();

        var persisted = await ReloadAsync(tx.Id);
        Assert.Null(persisted.SettlementVerifiedAt);
        Assert.Null(persisted.SettlementEscalatedAt);
        // The round is recorded even when it concludes nothing — that column is
        // what keeps the batch from re-reading the same rows forever.
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, persisted.SettlementCheckedAt);
        Assert.Empty(_outbox.Published);
    }

    [Fact]
    public async Task Inconclusive_PastThreshold_Escalates()
    {
        var tx = await SeedAsync(payoutEligibleAt: _clock.GetUtcNow().UtcDateTime.AddHours(-49));
        _verification.Result = Verdict(SettlementVerdict.Inconclusive);

        await _sut.ExecuteAsync();

        var persisted = await ReloadAsync(tx.Id);
        Assert.NotNull(persisted.SettlementEscalatedAt);
        var review = Assert.Single(_outbox.Published.OfType<SettlementReviewRequiredEvent>());
        Assert.Equal(SettlementReviewReasons.Unreadable, review.Reason);
    }

    [Fact]
    public async Task Escalation_IsAnnouncedOnce_ButCheckingContinues_Hourly()
    {
        var tx = await SeedAsync(payoutEligibleAt: _clock.GetUtcNow().UtcDateTime.AddHours(-49));
        _verification.Result = Verdict(SettlementVerdict.Inconclusive);

        await _sut.ExecuteAsync();
        var firstEscalation = (await ReloadAsync(tx.Id)).SettlementEscalatedAt;
        var firstCheck = (await ReloadAsync(tx.Id)).SettlementCheckedAt;
        Assert.Equal(1, _verification.CallCount);

        // Inside the throttle window: a human is already on this row, so the
        // tick must not spend two more rate-limited Steam reads on it.
        _clock.Advance(TimeSpan.FromMinutes(30));
        await _sut.ExecuteAsync();

        var throttled = await ReloadAsync(tx.Id);
        Assert.Equal(1, _verification.CallCount);
        Assert.Equal(firstCheck, throttled.SettlementCheckedAt);

        // Past it: still re-checked, because an unreadable inventory may open
        // and resolve what a human would otherwise have to.
        _clock.Advance(TimeSpan.FromMinutes(31));
        await _sut.ExecuteAsync();

        var persisted = await ReloadAsync(tx.Id);
        Assert.Equal(2, _verification.CallCount);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, persisted.SettlementCheckedAt);

        // And through all of it, the admin was told exactly once.
        Assert.Equal(firstEscalation, persisted.SettlementEscalatedAt);
        Assert.Single(_outbox.Published.OfType<SettlementReviewRequiredEvent>());
    }

    // ================= No decision input (B1) =================

    /// <summary>
    /// The buyer's inventory was private at SELLER_CONFIRMED and the delivery
    /// closed on their own confirmation, so neither the asset id nor the
    /// baseline exists — and neither is writable any more. Retrying cannot win
    /// anything, so the threshold is skipped: before the fix round this class
    /// waited out 48 hours and then sat escalated with no way to end
    /// (validator finding B1).
    /// </summary>
    [Fact]
    public async Task NoDeliveryReference_EscalatesOnTheFirstRound_WithoutWaitingTheThreshold()
    {
        // Five minutes past the window — nowhere near the 48h unreadable floor.
        var tx = await SeedAsync(payoutEligibleAt: _clock.GetUtcNow().UtcDateTime.AddMinutes(-5));
        _verification.Result = Verdict(SettlementVerdict.NoDeliveryReference);

        await _sut.ExecuteAsync();

        var persisted = await ReloadAsync(tx.Id);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, persisted.SettlementEscalatedAt);
        Assert.Equal(SettlementReviewReasons.NoDeliveryReference, persisted.SettlementEscalationReason);

        // Still no money moved in either direction — escalation is not a verdict.
        Assert.Null(persisted.SettlementVerifiedAt);
        Assert.Null(persisted.DeliveryReversedAt);
        Assert.Empty(_flags.Calls);

        var review = Assert.Single(_outbox.Published.OfType<SettlementReviewRequiredEvent>());
        Assert.Equal(SettlementReviewReasons.NoDeliveryReference, review.Reason);
    }

    // ================= Escalation stickiness (N2) =================

    /// <summary>
    /// A round that watched the item LEAVE may not be undone by a later round
    /// that reads it back. The class-count route says "item duruyor" as soon as
    /// the buyer acquires any other copy of the same skin, and before the fix
    /// round that reading stamped the clearance and released the money while an
    /// ADMIN_ESCALATION was still open, with nobody told (validator finding N2).
    /// </summary>
    [Fact]
    public async Task Escalation_ThatObservedADeparture_IsNotClearedByALaterVerifiedRound()
    {
        var tx = await SeedAsync();
        _verification.Result = Verdict(SettlementVerdict.AmbiguousDeparture,
            buyerHoldsItem: false, sellerAssetReturned: false);

        await _sut.ExecuteAsync();
        Assert.Equal(
            SettlementReviewReasons.AmbiguousDeparture,
            (await ReloadAsync(tx.Id)).SettlementEscalationReason);

        _clock.Advance(TimeSpan.FromHours(2));
        _verification.Result = Verdict(SettlementVerdict.Verified, buyerHoldsItem: true);

        await _sut.ExecuteAsync();

        var persisted = await ReloadAsync(tx.Id);
        Assert.Null(persisted.SettlementVerifiedAt);
        Assert.NotNull(persisted.SettlementEscalatedAt);
        Assert.Equal(SettlementReviewReasons.AmbiguousDeparture, persisted.SettlementEscalationReason);

        // The round still happened (queue fairness) and the admin was still told
        // exactly once.
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, persisted.SettlementCheckedAt);
        Assert.Single(_outbox.Published.OfType<SettlementReviewRequiredEvent>());
    }

    /// <summary>
    /// The mirror case, and the reason stickiness is keyed on the REASON rather
    /// than on "was escalated": an escalation that observed nothing carries no
    /// finding to preserve, so an inventory that finally opens and shows the
    /// item is new information in the safe direction.
    /// </summary>
    [Fact]
    public async Task Escalation_ThatObservedNothing_IsClearedByALaterVerifiedRound()
    {
        var tx = await SeedAsync(payoutEligibleAt: _clock.GetUtcNow().UtcDateTime.AddHours(-49));
        _verification.Result = Verdict(SettlementVerdict.Inconclusive);

        await _sut.ExecuteAsync();
        Assert.Equal(
            SettlementReviewReasons.Unreadable,
            (await ReloadAsync(tx.Id)).SettlementEscalationReason);

        _clock.Advance(TimeSpan.FromHours(2));
        _verification.Result = Verdict(SettlementVerdict.Verified, buyerHoldsItem: true);

        await _sut.ExecuteAsync();

        var persisted = await ReloadAsync(tx.Id);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, persisted.SettlementVerifiedAt);
    }

    /// <summary>
    /// An inventory that opens and shows the item gone is a strictly stronger
    /// finding than "could not read", so the recorded reason is upgraded — but
    /// the admin is not told twice, because one is already looking.
    /// </summary>
    [Fact]
    public async Task Escalation_Reason_IsUpgraded_WhenALaterRoundLearnsMore()
    {
        var tx = await SeedAsync(payoutEligibleAt: _clock.GetUtcNow().UtcDateTime.AddHours(-49));
        _verification.Result = Verdict(SettlementVerdict.Inconclusive);
        await _sut.ExecuteAsync();

        var firstEscalation = (await ReloadAsync(tx.Id)).SettlementEscalatedAt;

        _clock.Advance(TimeSpan.FromHours(2));
        _verification.Result = Verdict(SettlementVerdict.AmbiguousDeparture,
            buyerHoldsItem: false, sellerAssetReturned: false);
        await _sut.ExecuteAsync();

        var persisted = await ReloadAsync(tx.Id);
        Assert.Equal(SettlementReviewReasons.AmbiguousDeparture, persisted.SettlementEscalationReason);
        Assert.Equal(firstEscalation, persisted.SettlementEscalatedAt);
        Assert.Single(_outbox.Published.OfType<SettlementReviewRequiredEvent>());
    }

    /// <summary>
    /// The other half of the stickiness rule, and the one the first fix round
    /// left open: the reason may not be LOWERED. Stickiness is keyed on the
    /// recorded value, and <c>EscalateAsync</c> is the only arm that writes it,
    /// so an unpoliced overwrite let the rule unwrite itself — a single
    /// <c>Inconclusive</c> round past the unreadable threshold (a buyer hiding
    /// their inventory is enough) turned <c>SETTLEMENT_REVERSAL_GATED</c> into
    /// <c>SETTLEMENT_UNREADABLE</c>, and the next "item is there" reading then
    /// released the money over an open escalation with nobody told (validator
    /// finding B4). This is that exact sequence.
    /// </summary>
    [Fact]
    public async Task Escalation_ThatObservedADeparture_IsNotLoweredByALaterRoundThatObservesNothing()
    {
        var tx = await SeedAsync();

        // Round 1 — reversal signature with the launch gate closed.
        _verification.Result = Verdict(SettlementVerdict.ReversalSignature,
            buyerHoldsItem: false, sellerAssetReturned: true);
        await _sut.ExecuteAsync();

        var firstEscalation = (await ReloadAsync(tx.Id)).SettlementEscalatedAt;
        Assert.Equal(
            SettlementReviewReasons.ReversalGated,
            (await ReloadAsync(tx.Id)).SettlementEscalationReason);

        // Round 2 — the buyer's inventory goes private, and the unreadable
        // threshold (measured from PayoutEligibleAt, so already past) would
        // otherwise re-stamp the reason as SETTLEMENT_UNREADABLE.
        _clock.Advance(TimeSpan.FromHours(49));
        _verification.Result = Verdict(SettlementVerdict.Inconclusive);
        await _sut.ExecuteAsync();

        var afterInconclusive = await ReloadAsync(tx.Id);
        Assert.Equal(SettlementReviewReasons.ReversalGated, afterInconclusive.SettlementEscalationReason);

        // Round 3 — the count route reads "item is there" (the buyer acquired
        // another copy of the same skin). The preserved reason must still refuse.
        _clock.Advance(TimeSpan.FromHours(2));
        _verification.Result = Verdict(SettlementVerdict.Verified, buyerHoldsItem: true);
        await _sut.ExecuteAsync();

        var persisted = await ReloadAsync(tx.Id);
        Assert.Null(persisted.SettlementVerifiedAt);
        Assert.Null(persisted.DeliveryReversedAt);
        Assert.Equal(SettlementReviewReasons.ReversalGated, persisted.SettlementEscalationReason);

        // The admin was told once and is still the only way out; no money moved
        // in either direction across the three rounds.
        Assert.Equal(firstEscalation, persisted.SettlementEscalatedAt);
        var review = Assert.Single(_outbox.Published.OfType<SettlementReviewRequiredEvent>());
        Assert.Equal(SettlementReviewReasons.ReversalGated, review.Reason);
        Assert.Empty(_flags.Calls);
        Assert.Empty(_outbox.Published.OfType<PaymentRefundToBuyerRequestedEvent>());
    }

    /// <summary>
    /// The two observing codes are ranked against each other too. Money is
    /// parked either way, but DEPLOY_RUNBOOK §I.3 decides whether to open the
    /// auto-refund gate by counting <c>SETTLEMENT_REVERSAL_GATED</c> rows. Say
    /// the seller trades the returned asset onward: the next round then reads
    /// <c>AmbiguousDeparture</c>, and a downgrade would erase the very evidence
    /// that decision is made from — as well as the reason AD32 writes into its
    /// audit row (owner decision, 2026-08-17).
    /// </summary>
    [Fact]
    public async Task Escalation_Reason_IsNotLowered_WithinTheObservingClass()
    {
        var tx = await SeedAsync();
        _verification.Result = Verdict(SettlementVerdict.ReversalSignature,
            buyerHoldsItem: false, sellerAssetReturned: true);
        await _sut.ExecuteAsync();

        // The returned asset is no longer with the seller: the item left the
        // buyer and is now nowhere the platform can see it.
        _clock.Advance(TimeSpan.FromHours(2));
        _verification.Result = Verdict(SettlementVerdict.AmbiguousDeparture,
            buyerHoldsItem: false, sellerAssetReturned: false);
        await _sut.ExecuteAsync();

        var persisted = await ReloadAsync(tx.Id);
        Assert.Equal(SettlementReviewReasons.ReversalGated, persisted.SettlementEscalationReason);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, persisted.SettlementCheckedAt);
        Assert.Single(_outbox.Published.OfType<SettlementReviewRequiredEvent>());
    }

    /// <summary>
    /// Equal-strength codes do not overwrite each other either. The two
    /// non-observing reasons differ in admin PROCEDURE, not in what was seen
    /// (DEPLOY_RUNBOOK §I.3 vs §I.5), and the first-recorded one is the one the
    /// notified admin is looking at.
    /// </summary>
    [Fact]
    public async Task Escalation_Reason_IsNotRewritten_ByAnEqualStrengthReason()
    {
        var tx = await SeedAsync();
        _verification.Result = Verdict(SettlementVerdict.NoDeliveryReference);
        await _sut.ExecuteAsync();

        _clock.Advance(TimeSpan.FromHours(49));
        _verification.Result = Verdict(SettlementVerdict.Inconclusive);
        await _sut.ExecuteAsync();

        var persisted = await ReloadAsync(tx.Id);
        Assert.Equal(SettlementReviewReasons.NoDeliveryReference, persisted.SettlementEscalationReason);
        Assert.Single(_outbox.Published.OfType<SettlementReviewRequiredEvent>());
    }

    // ================= Candidate selection =================

    [Theory]
    [InlineData("hold")]
    [InlineData("dispute")]
    [InlineData("window-open")]
    [InlineData("already-verified")]
    [InlineData("already-reversed")]
    [InlineData("not-delivered")]
    public async Task IneligibleTransactions_AreNotEvenRead(string kind)
    {
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        await SeedAsync(configure: t =>
        {
            switch (kind)
            {
                case "hold":
                    // CK_Transactions_Hold + the freeze-hold correlation
                    // (06 §3.5) — a hold is never half-recorded.
                    t.IsOnHold = true;
                    t.EmergencyHoldAt = nowUtc;
                    t.EmergencyHoldReason = "test";
                    t.EmergencyHoldByAdminId = _adminId;
                    t.TimeoutFrozenAt = nowUtc;
                    t.TimeoutFreezeReason = TimeoutFreezeReason.EMERGENCY_HOLD;
                    t.TimeoutRemainingSeconds = 60;
                    break;
                case "dispute": t.HasActiveDispute = true; break;
                case "window-open": t.PayoutEligibleAt = nowUtc.AddDays(1); break;
                case "already-verified": t.SettlementVerifiedAt = nowUtc; break;
                case "already-reversed": t.DeliveryReversedAt = nowUtc; break;
                case "not-delivered": t.Status = TransactionStatus.PAYMENT_RECEIVED; break;
            }
        });

        await _sut.ExecuteAsync();

        Assert.Equal(0, _verification.CallCount);
        Assert.Empty(_outbox.Published);
    }

    [Fact]
    public async Task VerificationThrowing_IsTreatedAsInconclusive_NotAsAFinding()
    {
        var tx = await SeedAsync();
        _verification.Throw = new HttpRequestException("sidecar down");

        await _sut.ExecuteAsync();

        var persisted = await ReloadAsync(tx.Id);
        Assert.Null(persisted.SettlementVerifiedAt);
        Assert.Null(persisted.DeliveryReversedAt);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, persisted.SettlementCheckedAt);
        Assert.Empty(_outbox.Published);
    }

    // ================= T172g — trace verdicts =================

    [Fact]
    public async Task Pending_WaitsSilently_NoClearanceNoEscalation()
    {
        // Still in context 16, or the second context-2 sighting is not due.
        var tx = await SeedAsync(payoutEligibleAt: _clock.GetUtcNow().UtcDateTime.AddHours(-100));
        _verification.Result = Verdict(SettlementVerdict.Pending, buyerHoldsItem: true);

        await _sut.ExecuteAsync();

        var persisted = await ReloadAsync(tx.Id);
        Assert.Null(persisted.SettlementVerifiedAt);
        // Unlike Inconclusive, Pending is a positive "it is with the buyer,
        // not yet unprotected" — no unreadable threshold applies to it.
        Assert.Null(persisted.SettlementEscalatedAt);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, persisted.SettlementCheckedAt);
        Assert.Empty(_outbox.Published);
        Assert.Empty(_flags.Calls);
    }

    [Theory]
    [InlineData(SettlementVerdict.Untraceable, SettlementReviewReasons.UntraceableItem)]
    [InlineData(SettlementVerdict.TraceAlreadyHeld, SettlementReviewReasons.TraceAlreadyHeld)]
    [InlineData(SettlementVerdict.TraceAmbiguous, SettlementReviewReasons.TraceAmbiguous)]
    [InlineData(SettlementVerdict.ProtectionOverdue, SettlementReviewReasons.ProtectionOverdue)]
    public async Task TraceVerdicts_EscalateOnTheFirstRound_WithoutMovingMoney(
        SettlementVerdict verdict, string reason)
    {
        // Five minutes past the window — the unreadable threshold is not what
        // decides these; no later round resolves them on its own.
        var tx = await SeedAsync(payoutEligibleAt: _clock.GetUtcNow().UtcDateTime.AddMinutes(-5));
        _verification.Result = Verdict(verdict);

        await _sut.ExecuteAsync();

        var persisted = await ReloadAsync(tx.Id);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, persisted.SettlementEscalatedAt);
        Assert.Equal(reason, persisted.SettlementEscalationReason);
        Assert.Null(persisted.SettlementVerifiedAt);
        Assert.Null(persisted.DeliveryReversedAt);
        Assert.Equal(TransactionStatus.ITEM_DELIVERED, persisted.Status);
        var review = Assert.Single(_outbox.Published.OfType<SettlementReviewRequiredEvent>());
        Assert.Equal(reason, review.Reason);
        Assert.Empty(_flags.Calls);
    }

    [Fact]
    public async Task TraceAmbiguous_IsSticky_ALaterVerifiedRoundDoesNotClear()
    {
        // Two assets carried the trace: it no longer names one item.
        var tx = await SeedAsync();
        _verification.Result = Verdict(SettlementVerdict.TraceAmbiguous);
        await _sut.ExecuteAsync();

        _clock.Advance(TimeSpan.FromHours(2));
        _verification.Result = Verdict(SettlementVerdict.Verified, buyerHoldsItem: true);
        await _sut.ExecuteAsync();

        var persisted = await ReloadAsync(tx.Id);
        Assert.Null(persisted.SettlementVerifiedAt);
        Assert.Equal(SettlementReviewReasons.TraceAmbiguous, persisted.SettlementEscalationReason);
    }

    [Fact]
    public async Task TraceReadInterval_ARowCheckedRecentlyIsNotReadAgain()
    {
        // Past the fast window — the ordinary interval applies there.
        var now = _clock.GetUtcNow().UtcDateTime;
        await SeedAsync(now.AddHours(-5), t => t.SettlementCheckedAt = now.AddMinutes(-14));
        _verification.Result = Verdict(SettlementVerdict.Pending, buyerHoldsItem: true);

        await _sut.ExecuteAsync();
        Assert.Equal(0, _verification.CallCount);

        _clock.Advance(TimeSpan.FromMinutes(1));
        await _sut.ExecuteAsync();
        Assert.Equal(1, _verification.CallCount);
    }

    [Fact]
    public async Task TraceReadInterval_ComesFromTheSetting()
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        await SeedAsync(now.AddHours(-5), t => t.SettlementCheckedAt = now.AddMinutes(-20));
        _settings.TraceReadIntervalMinutes = 30;
        _verification.Result = Verdict(SettlementVerdict.Pending, buyerHoldsItem: true);

        await _sut.ExecuteAsync();
        Assert.Equal(0, _verification.CallCount);

        _clock.Advance(TimeSpan.FromMinutes(10));
        await _sut.ExecuteAsync();
        Assert.Equal(1, _verification.CallCount);
    }

    // ================= T172r — the fast window =================

    /// <summary>
    /// The window's edges, asked of the query the job runs and of
    /// <see cref="SettlementReadSchedule.IsInFastWindow"/> at once: the two are
    /// written separately and must agree. The row was read 20 seconds ago, so
    /// only the fast lane can read it — the ordinary interval is 15 minutes.
    /// </summary>
    [Theory]
    [InlineData(-601, false, false)]
    [InlineData(-600, false, true)]
    [InlineData(-1, false, true)]
    [InlineData(0, false, true)]
    [InlineData(2 * 3600 - 1, false, true)]
    [InlineData(2 * 3600, false, false)]
    // A first context-2 sighting is in: the end moves out by the 10-minute gap.
    [InlineData(-601, true, false)]
    [InlineData(-600, true, true)]
    [InlineData(2 * 3600, true, true)]
    [InlineData(2 * 3600 + 599, true, true)]
    [InlineData(2 * 3600 + 600, true, false)]
    public async Task FastWindow_Edges(int secondsFromEligible, bool firstSightingIn, bool expectedRead)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var eligible = now.AddSeconds(-secondsFromEligible);
        DateTime? firstSeen = firstSightingIn ? now.AddMinutes(-5) : null;
        await SeedAsync(eligible, t =>
        {
            t.SettlementCheckedAt = now.AddSeconds(-20);
            t.SettlementUnprotectedFirstSeenAt = firstSeen;
        });
        _verification.Result = Verdict(SettlementVerdict.Pending, buyerHoldsItem: true);

        await _sut.ExecuteAsync();

        Assert.Equal(expectedRead ? 1 : 0, _verification.CallCount);
        Assert.Equal(expectedRead, SettlementReadSchedule.IsInFastWindow(eligible, firstSeen, 10, now));
    }

    [Theory]
    [InlineData(1, 20)]
    [InlineData(2, 40)]
    [InlineData(3, 60)]
    [InlineData(6, 120)]
    public async Task FastLane_SharesHalfOfThePlatformQueue(int transactions, int expectedGapSeconds)
    {
        // Ten minutes of ticks, each a little late and by a different amount,
        // and reads that take three seconds.
        var eligible = _clock.GetUtcNow().UtcDateTime.AddMinutes(5);
        for (var i = 0; i < transactions; i++) await SeedAsync(eligible);
        _verification.Result = Verdict(SettlementVerdict.Pending, buyerHoldsItem: true);
        _verification.OnCall = () => _clock.Advance(TimeSpan.FromSeconds(3));

        await RunTicksAsync(TimeSpan.FromMinutes(10));

        // 6 of the 12 requests a minute; a read is two.
        Assert.Equal(30, _verification.Calls.Count);
        AssertAtMostPerMinute(3, _verification.Calls);
        foreach (var rowReads in _verification.Calls.GroupBy(c => c.Id))
        {
            var ticks = rowReads.Select(c => c.Tick).ToList();
            Assert.All(ticks.Zip(ticks.Skip(1)),
                pair => Assert.Equal(expectedGapSeconds, (pair.Second - pair.First) * 10));
        }
        Assert.Equal(transactions, _verification.Calls.Select(c => c.Id).Distinct().Count());
    }

    [Fact]
    public async Task BothLanesFull_StayWithinEightRequestsAMinute_AndTheFastPaceHolds()
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var fast = new HashSet<Guid>();
        for (var i = 0; i < 3; i++) fast.Add((await SeedAsync(now.AddMinutes(5))).Id);
        for (var i = 0; i < 20; i++) await SeedAsync(now.AddHours(-10));
        _verification.Result = Verdict(SettlementVerdict.Pending, buyerHoldsItem: true);

        await RunTicksAsync(TimeSpan.FromMinutes(10));

        var fastReads = _verification.Calls.Where(c => fast.Contains(c.Id)).ToList();
        var ordinaryReads = _verification.Calls.Where(c => !fast.Contains(c.Id)).ToList();
        Assert.Equal(30, fastReads.Count);
        Assert.Equal(10, ordinaryReads.Count);
        AssertAtMostPerMinute(3, fastReads);
        AssertAtMostPerMinute(1, ordinaryReads);
    }

    [Fact]
    public async Task OrdinaryLaneAlone_ReadsAtMostTwiceAMinute_LongestWaitingFirst()
    {
        // The ceiling of the five-minute batch of ten, without its bursts.
        var now = _clock.GetUtcNow().UtcDateTime;
        var ids = new List<Guid>();
        for (var i = 0; i < 20; i++)
        {
            var checkedAt = now.AddMinutes(-60 + i);
            ids.Add((await SeedAsync(now.AddHours(-10), t => t.SettlementCheckedAt = checkedAt)).Id);
        }
        _verification.Result = Verdict(SettlementVerdict.Pending, buyerHoldsItem: true);

        await RunTicksAsync(TimeSpan.FromMinutes(5));

        AssertAtMostPerMinute(2, _verification.Calls);
        Assert.Equal(ids.Take(10), _verification.Calls.Select(c => c.Id));
    }

    [Fact]
    public async Task StillProtected_TwoHoursAfterEligible_FallsBackToTheOrdinaryInterval()
    {
        var eligible = _clock.GetUtcNow().UtcDateTime.AddMinutes(11);
        await SeedAsync(eligible);
        _verification.Result = Verdict(SettlementVerdict.Pending, buyerHoldsItem: true);

        await RunTicksAsync(TimeSpan.FromMinutes(11 + 185));

        var at = _verification.Calls.Select(c => c.StartedAt).ToList();
        Assert.InRange(at[0], eligible.AddMinutes(-10), eligible.AddMinutes(-10).AddSeconds(10));

        // 130 minutes of fast reading, three a minute.
        var capAt = eligible.AddHours(2);
        Assert.Equal(390, at.Count(t => t < capAt));

        var after = at.Where(t => t >= capAt).ToList();
        Assert.Equal(4, after.Count);
        Assert.All(at.TakeLast(5).Zip(after), pair =>
            Assert.InRange(pair.Second - pair.First, TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(15.4)));
    }

    [Fact]
    public async Task FastPollSwitchedOff_NothingIsReadBeforeEligible_ThenEveryFifteenMinutes()
    {
        var eligible = _clock.GetUtcNow().UtcDateTime.AddMinutes(11);
        await SeedAsync(eligible);
        _verification.Result = Verdict(SettlementVerdict.Pending, buyerHoldsItem: true);
        var sut = new SettlementVerificationJob(
            _db, _verification, _settings, _flags, _reputation, _outbox, _clock,
            NullLogger<SettlementVerificationJob>.Instance,
            Options.Create(new SettlementFastPollOptions { Enabled = false }));

        await RunTicksAsync(TimeSpan.FromMinutes(11 + 40), sut);

        var at = _verification.Calls.Select(c => c.StartedAt).ToList();
        Assert.Equal(3, at.Count);
        Assert.InRange(at[0], eligible, eligible.AddSeconds(10));
        Assert.All(at.Zip(at.Skip(1)), pair =>
            Assert.InRange(pair.Second - pair.First, TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(15.4)));
    }

    [Fact]
    public async Task AnEscalatedRowInItsFastWindow_IsReadHourly_NotFast()
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        await SeedAsync(now.AddMinutes(-30), t =>
        {
            t.SettlementCheckedAt = now.AddMinutes(-59);
            t.SettlementEscalatedAt = now.AddMinutes(-20);
            t.SettlementEscalationReason = SettlementReviewReasons.TraceAmbiguous;
        });
        _verification.Result = Verdict(SettlementVerdict.Pending);

        await _sut.ExecuteAsync();
        Assert.Empty(_verification.Calls);

        _clock.Advance(TimeSpan.FromMinutes(1));
        await _sut.ExecuteAsync();
        Assert.Single(_verification.Calls);
    }

    // ================= T172r — nothing is decided early =================

    /// <summary>
    /// The verification service answers early rounds with Pending; the job
    /// refuses anything else on its own account, because this is where a payout
    /// opens and a refund starts.
    /// </summary>
    [Theory]
    [InlineData(SettlementVerdict.Verified)]
    [InlineData(SettlementVerdict.ReversalSignature)]
    [InlineData(SettlementVerdict.AmbiguousDeparture)]
    [InlineData(SettlementVerdict.TraceAmbiguous)]
    [InlineData(SettlementVerdict.ProtectionOverdue)]
    [InlineData(SettlementVerdict.NoDeliveryReference)]
    public async Task AVerdictBeforeEligible_IsNotActedOn(SettlementVerdict verdict)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var tx = await SeedAsync(payoutEligibleAt: now.AddSeconds(1));
        _settings.ReversalAutoRefundEnabled = true;
        _verification.Result = Verdict(verdict, buyerHoldsItem: false, sellerAssetReturned: true);

        await _sut.ExecuteAsync();

        Assert.Equal(1, _verification.CallCount);
        var persisted = await ReloadAsync(tx.Id);
        Assert.Equal(TransactionStatus.ITEM_DELIVERED, persisted.Status);
        Assert.Null(persisted.SettlementVerifiedAt);
        Assert.Null(persisted.DeliveryReversedAt);
        Assert.Null(persisted.SettlementEscalatedAt);
        Assert.Equal(now, persisted.SettlementCheckedAt);
        Assert.Empty(_outbox.Published);
        Assert.Empty(_flags.Calls);
        Assert.Empty(_reputation.Calls);
    }

    [Fact]
    public async Task AVerdictThatArrivesAfterEligible_IsStampedWithTheTimeItArrived()
    {
        // The read started a second early and took five.
        var now = _clock.GetUtcNow().UtcDateTime;
        var eligible = now.AddSeconds(1);
        var tx = await SeedAsync(payoutEligibleAt: eligible);
        _verification.Result = Verdict(SettlementVerdict.Verified, buyerHoldsItem: true);
        _verification.OnCall = () => _clock.Advance(TimeSpan.FromSeconds(5));

        await _sut.ExecuteAsync();

        var persisted = await ReloadAsync(tx.Id);
        Assert.Equal(now.AddSeconds(5), persisted.SettlementVerifiedAt);
        Assert.True(persisted.SettlementVerifiedAt >= eligible);
        Assert.Equal(now, persisted.SettlementCheckedAt);
    }

    [Fact]
    public async Task ACompletedPair_IsSettledAtEligible_WithoutWaitingForAReadSlot()
    {
        // Another transaction takes the tick's fast read; the completed one needs none.
        var now = _clock.GetUtcNow().UtcDateTime;
        var done = await SeedAsync(now.AddSeconds(10), t =>
        {
            t.SettlementUnprotectedFirstSeenAt = now.AddMinutes(-9);
            t.SettlementSightingsCompletedAt = now.AddSeconds(-30);
            t.SettlementCheckedAt = now.AddSeconds(-30);
        });
        var reading = await SeedAsync(now.AddMinutes(5));
        _verification.Answer = t => Verdict(
            t.Id == done.Id ? SettlementVerdict.Verified : SettlementVerdict.Pending, buyerHoldsItem: true);

        await _sut.ExecuteAsync();
        Assert.DoesNotContain(done.Id, _verification.Calls.Select(c => c.Id));

        _clock.Advance(TimeSpan.FromSeconds(10));
        await _sut.ExecuteAsync();

        Assert.Equal(now.AddSeconds(10), (await ReloadAsync(done.Id)).SettlementVerifiedAt);
        Assert.Contains(reading.Id, _verification.Calls.Select(c => c.Id));
    }

    // ================= T172r — rows that need no read, lost updates, overlap =================

    [Fact]
    public async Task RowsWithoutATrace_CostNoReadSlot_TenPerTick()
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        for (var i = 0; i < 12; i++) await SeedAsync(now.AddMinutes(-5), t => t.ItemTraceKey = null);
        var traced = await SeedAsync(now.AddMinutes(-5));
        _verification.Answer = t => Verdict(
            t.ItemTraceKey is null ? SettlementVerdict.Untraceable : SettlementVerdict.Pending);

        await _sut.ExecuteAsync();
        Assert.Equal(11, _verification.Calls.Count);
        Assert.Contains(traced.Id, _verification.Calls.Select(c => c.Id));

        _clock.Advance(TimeSpan.FromSeconds(10));
        await _sut.ExecuteAsync();
        Assert.Equal(13, _verification.Calls.Count);
        Assert.Equal(12, _outbox.Published.OfType<SettlementReviewRequiredEvent>().Count());
    }

    [Fact]
    public async Task ALostConcurrentUpdate_SavesNothing_AndTheOtherRowsGoOn()
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var lost = await SeedAsync(now.AddMinutes(-5));
        var ordinary = await SeedAsync(now.AddHours(-5));
        _verification.Result = Verdict(SettlementVerdict.Verified, buyerHoldsItem: true);

        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .AddInterceptors(new FirstSaveLosesInterceptor())
            .Options);
        var sut = new SettlementVerificationJob(
            db, _verification, _settings, _flags, _reputation, _outbox, _clock,
            NullLogger<SettlementVerificationJob>.Instance);

        await sut.ExecuteAsync();

        var untouched = await ReloadAsync(lost.Id);
        Assert.Null(untouched.SettlementVerifiedAt);
        Assert.Null(untouched.SettlementCheckedAt);
        Assert.Equal(now, (await ReloadAsync(ordinary.Id)).SettlementVerifiedAt);
    }

    [Fact]
    public void TheEntryPoint_SkipsWhenRunning_NeverWaitsOnAWorker_AndDoesNotRetry()
    {
        var entry = typeof(SettlementVerificationJob).GetMethod(nameof(SettlementVerificationJob.Execute))!;

        Assert.NotNull(entry.GetCustomAttribute<SkipWhenRunningAttribute>());
        Assert.Null(entry.GetCustomAttribute<DisableConcurrentExecutionAttribute>());
        var retry = entry.GetCustomAttribute<AutomaticRetryAttribute>();
        Assert.NotNull(retry);
        Assert.Equal(0, retry.Attempts);
        Assert.Equal(AttemptsExceededAction.Delete, retry.OnAttemptsExceeded);
    }

    // ================= Helpers =================

    /// <summary>
    /// Runs the job on a ten-second grid as the scheduler does: a tick starts up
    /// to six seconds late, and a tick whose predecessor is still running is
    /// skipped. No transaction may be examined twice in one tick.
    /// </summary>
    private async Task RunTicksAsync(TimeSpan duration, SettlementVerificationJob? sut = null)
    {
        var start = _clock.GetUtcNow();
        var ticks = (int)(duration / SettlementReadSchedule.Tick);
        for (var i = 0; i < ticks; i++)
        {
            var due = start + i * SettlementReadSchedule.Tick;
            if (_clock.GetUtcNow() > due + TimeSpan.FromSeconds(9)) continue;
            var startAt = due + TimeSpan.FromMilliseconds(i * 1700 % 6000);
            if (startAt > _clock.GetUtcNow()) _clock.SetUtcNow(startAt);

            _verification.Tick = i;
            _db.ChangeTracker.Clear();
            await (sut ?? _sut).ExecuteAsync();
        }

        Assert.All(_verification.Calls.GroupBy(c => (c.Tick, c.Id)), g => Assert.Single(g));
    }

    private static void AssertAtMostPerMinute(int limit, IReadOnlyList<StubVerificationService.Call> calls)
    {
        // Any six consecutive ticks, not calendar minutes.
        foreach (var call in calls)
            Assert.InRange(calls.Count(c => c.Tick >= call.Tick && c.Tick < call.Tick + 6), 0, limit);
    }

    /// <summary>The first save of the context loses to a concurrent writer.</summary>
    private sealed class FirstSaveLosesInterceptor : SaveChangesInterceptor
    {
        private bool _done;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (_done) return ValueTask.FromResult(result);
            _done = true;
            throw new DbUpdateConcurrencyException("row changed");
        }
    }

    private async Task<Transaction> ReloadAsync(Guid id)
    {
        _db.ChangeTracker.Clear();
        return await _db.Set<Transaction>().FirstAsync(t => t.Id == id);
    }

    private static SettlementVerificationResult Verdict(
        SettlementVerdict verdict,
        bool? buyerHoldsItem = null,
        bool? sellerAssetReturned = null) =>
        new(verdict, buyerHoldsItem, sellerAssetReturned,
            BuyerVisibility: null, SellerVisibility: null,
            ObservedClassCount: null, ExpectedClassCount: null,
            Detail: "test");

    private async Task<Transaction> SeedAsync(
        DateTime? payoutEligibleAt = null,
        Action<Transaction>? configure = null)
    {
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        _sellerId = Guid.NewGuid();
        _buyerId = Guid.NewGuid();
        _adminId = Guid.NewGuid();

        // SteamId is unique; every seeded transaction brings its own people.
        var steamId = 76561198000000290 + 10 * _seeded++;
        _db.Set<User>().AddRange(
            new User { Id = _sellerId, SteamId = $"{steamId}", SteamDisplayName = "Seller" },
            new User { Id = _buyerId, SteamId = $"{steamId + 1}", SteamDisplayName = "Buyer" },
            new User { Id = _adminId, SteamId = $"{steamId + 2}", SteamDisplayName = "Admin" });

        var tx = new Transaction
        {
            Id = Guid.NewGuid(),
            Status = TransactionStatus.ITEM_DELIVERED,
            SellerId = _sellerId,
            BuyerId = _buyerId,
            BuyerIdentificationMethod = BuyerIdentificationMethod.STEAM_ID,
            TargetBuyerSteamId = $"{steamId + 1}",
            BuyerRefundAddress = "TBuyerRefund000000000000000000000000",
            BuyerTradeUrl = "https://steamcommunity.com/tradeoffer/new/?partner=1&token=abc",
            ItemAssetId = $"{27348562891 + _seeded}",
            ItemTraceKey = $"trace-{_seeded}",
            BuyerTraceBaselineAt = nowUtc.AddDays(-9),
            ItemClassId = "310776959",
            ItemName = "AK-47 | Redline",
            StablecoinType = StablecoinType.USDT,
            Price = 100m,
            CommissionRate = 0.02m,
            CommissionAmount = 2m,
            TotalAmount = 102m,
            SellerPayoutAddress = "TSellerPayout00000000000000000000000",
            PaymentTimeoutMinutes = 1440,
            AcceptedAt = nowUtc.AddDays(-9),
            Network = Skinora.Shared.Enums.BlockchainNetwork.TRON,
            SellerReadyConfirmedAt = nowUtc.AddDays(-9),
            PaymentReceivedAt = nowUtc.AddDays(-9),
            ItemDeliveredAt = nowUtc.AddDays(-8),
            DeliveryVerifiedAt = nowUtc.AddDays(-8),
            DeliveryEvidence = DeliveryEvidence.BUYER_CONFIRMED,
            PayoutEligibleAt = payoutEligibleAt ?? nowUtc.AddMinutes(-5),
        };
        configure?.Invoke(tx);

        _db.Set<Transaction>().Add(tx);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        return tx;
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private sealed class StubVerificationService(TimeProvider clock) : ISettlementVerificationService
    {
        public SettlementVerificationResult Result { get; set; } =
            new(SettlementVerdict.Inconclusive, null, null, null, null, null, null, "stub");

        /// <summary>Per-transaction answer; <see cref="Result"/> when null.</summary>
        public Func<Transaction, SettlementVerificationResult>? Answer { get; set; }

        /// <summary>Runs inside the call — a read that takes time advances the clock here.</summary>
        public Action? OnCall { get; set; }

        public Exception? Throw { get; set; }

        /// <summary>Set by <c>RunTicksAsync</c>.</summary>
        public int Tick { get; set; }

        public sealed record Call(Guid Id, int Tick, DateTime StartedAt);

        public List<Call> Calls { get; } = [];

        public int CallCount => Calls.Count;

        public Task<SettlementVerificationResult> VerifyAsync(
            Transaction transaction, CancellationToken cancellationToken)
        {
            Calls.Add(new Call(transaction.Id, Tick, clock.GetUtcNow().UtcDateTime));
            OnCall?.Invoke();
            if (Throw is not null) throw Throw;
            return Task.FromResult(Answer?.Invoke(transaction) ?? Result);
        }
    }

    private sealed class StubSettlementSettings : ISettlementSettingsProvider
    {
        public int SettlementDays { get; set; } = 8;
        public int UnreadableEscalationHours { get; set; } = 48;
        public bool ReversalAutoRefundEnabled { get; set; }

        public int TraceReadIntervalMinutes { get; set; } =
            SettlementSettingsProvider.DefaultTraceReadIntervalMinutes;

        public Task<SettlementSettings> GetAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new SettlementSettings(
                SettlementDays, UnreadableEscalationHours, ReversalAutoRefundEnabled)
            {
                TraceReadIntervalMinutes = TraceReadIntervalMinutes,
            });
    }

    private sealed class RecordingFlagWriter : ITransactionFraudFlagWriter
    {
        public List<(Guid UserId, FraudFlagType Type, string Details)> Calls { get; } = [];

        public Task StagePreCreateFlagAsync(
            Guid userId, Guid transactionId, FraudFlagType type, string details,
            CancellationToken cancellationToken)
            => throw new InvalidOperationException(
                "Settlement never raises a pre-create flag — the transaction already exists.");

        public Task StageAccountFlagAsync(
            Guid userId, FraudFlagType type, string details, CancellationToken cancellationToken)
        {
            Calls.Add((userId, type, details));
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingReputationRefresher : ITransactionReputationRefresher
    {
        private readonly AppDbContext _db;

        public RecordingReputationRefresher(AppDbContext db) => _db = db;

        public List<(Guid SellerId, Guid? BuyerId, bool EvaluateCooldown)> Calls { get; } = [];

        /// <summary>
        /// The status the DATABASE held at the moment the refresh was asked for.
        /// The real aggregator reads AsNoTracking, so this is what it would have
        /// seen — the only way to prove the call sits after the flush and not
        /// before it.
        /// </summary>
        public List<TransactionStatus> StatusInDbAtCallTime { get; } = [];

        public async Task RefreshAsync(
            Guid sellerId, Guid? buyerId, bool evaluateCooldown, CancellationToken cancellationToken)
        {
            Calls.Add((sellerId, buyerId, evaluateCooldown));
            StatusInDbAtCallTime.AddRange(await _db.Set<Transaction>()
                .AsNoTracking()
                .Where(t => t.SellerId == sellerId)
                .Select(t => t.Status)
                .ToListAsync(cancellationToken));
        }

        /// <summary>
        /// 02 §14.2 — each non-delivery evaluation request, with the DB state at
        /// call time: DeliveryReversedAt must already be flushed, or the real
        /// evaluator would not count the reversal it was asked about.
        /// </summary>
        public List<(Guid TransactionId, TransactionStatus StatusInDb, DateTime? DeliveryReversedAtInDb)> NonDeliveryCalls { get; } = [];

        public async Task EvaluateNonDeliveryAsync(Guid transactionId, CancellationToken cancellationToken)
        {
            var row = await _db.Set<Transaction>()
                .AsNoTracking()
                .Where(t => t.Id == transactionId)
                .Select(t => new { t.Status, t.DeliveryReversedAt })
                .SingleAsync(cancellationToken);
            NonDeliveryCalls.Add((transactionId, row.Status, row.DeliveryReversedAt));
        }
    }

    private sealed class RecordingOutbox : IOutboxService
    {
        public List<IDomainEvent> Published { get; } = [];

        public Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
        {
            Published.Add(domainEvent);
            return Task.CompletedTask;
        }
    }
}
