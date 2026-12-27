using System.Text.Json;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Skinora.Shared.Domain.Seed;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Exceptions;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.History;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Application.Reputation;
using Skinora.Transactions.Domain.Entities;
using Skinora.Transactions.Domain.StateMachine;

namespace Skinora.Transactions.Application.Settlement;

/// <summary>
/// T129 — the end-of-window check that turns a waited-out settlement into a
/// payout or a refund (02 §4.5.1, 03 §2.4 step 2).
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this job exists at all.</b> Waiting out the window protects nothing on its
/// own; what protects is the re-read at the end of the window. Until this job
/// stamps <c>SettlementVerifiedAt</c>, the COMPLETED guard refuses to advance
/// and <see cref="Transfers.SellerPayoutQueueJob"/> queues nothing — so the
/// entire settlement mechanism is inert without it, in the safe direction.
/// </para>
/// <para>
/// <b>What it may and may not decide.</b> Two of the five verdicts move money's
/// direction (verified → payout, reversal → refund) and the other three park the
/// transaction for an admin. That asymmetry is the point: a wrong "verified"
/// pays a seller who took the item back, and a wrong "reversed" refunds a buyer
/// who simply sold the skin on — while a wrong "escalate" only costs a human
/// five minutes. Everything the platform cannot establish therefore lands on the
/// escalation path (owner decision, 2026-08-16).
/// </para>
/// <para>
/// <b>Fairness of the queue.</b> Candidates are ordered by
/// <c>SettlementCheckedAt</c> (nulls first) rather than by
/// <c>PayoutEligibleAt</c>. A row whose inventory cannot be read stays eligible
/// forever; ordering by eligibility date would let the oldest unreadable rows
/// refill every batch and starve settlements that came due today — the same
/// starvation T127 found in the delivery scanner.
/// </para>
/// <para>
/// <b>Three lanes per tick (T172r).</b> Rows that need no Steam read are
/// settled first; then at most ONE row in its fast window is read, then at most
/// ONE row on the ordinary interval. Each reading lane has its own pace
/// (<see cref="SettlementReadSchedule"/>), measured from the last
/// <c>SettlementCheckedAt</c> in that lane — the database, not process memory,
/// so a restart or a second instance does not double the budget. One read per
/// lane and tick also keeps a run short: a long run makes the following ticks
/// skip (<see cref="SkipWhenRunningAttribute"/>), and those carry fast reads.
/// </para>
/// </remarks>
public sealed class SettlementVerificationJob
{
    public const string RecurringJobId = "settlement-verification";

    /// <summary>
    /// Cron with a seconds field — every ten seconds (owner decision,
    /// 2026-12-27; five minutes before T172r). The tick only decides whether a
    /// read is due; how often Steam is read is <see cref="SettlementReadSchedule"/>'s
    /// business. The server's <c>SchedulePollingInterval</c> must stay below this.
    /// </summary>
    public const string Cron = "*/10 * * * * *";

    /// <summary>Rows settled without a Steam read, per tick.</summary>
    public const int BatchSize = 10;

    /// <summary>Name of the lock that keeps two runs apart, across instances.</summary>
    public const string ConcurrencyLockResource = "skinora:settlement-verification";

    /// <summary>
    /// How often a transaction that has ALREADY been escalated is re-checked.
    /// </summary>
    /// <remarks>
    /// Re-checking an escalated row still has a point — an unreadable inventory
    /// may open, and then the platform resolves what a human would otherwise
    /// have to — but a human is already looking, so it does not need to happen
    /// at the ordinary pace, let alone the fast one. Steam reads are rate-limited
    /// (08 §2.3, T120), and without this throttle a handful of permanently
    /// ambiguous rows would hold the reading lanes forever.
    /// </remarks>
    public static readonly TimeSpan EscalatedRecheckInterval = TimeSpan.FromHours(1);

    private readonly AppDbContext _db;
    private readonly ISettlementVerificationService _verification;
    private readonly ISettlementSettingsProvider _settings;
    private readonly ITransactionFraudFlagWriter _flagWriter;
    private readonly ITransactionReputationRefresher _reputation;
    private readonly IOutboxService _outbox;
    private readonly TimeProvider _clock;
    private readonly ILogger<SettlementVerificationJob> _logger;
    private readonly bool _fastPollEnabled;

    public SettlementVerificationJob(
        AppDbContext db,
        ISettlementVerificationService verification,
        ISettlementSettingsProvider settings,
        ITransactionFraudFlagWriter flagWriter,
        ITransactionReputationRefresher reputation,
        IOutboxService outbox,
        TimeProvider clock,
        ILogger<SettlementVerificationJob> logger,
        IOptions<SettlementFastPollOptions>? fastPoll = null)
    {
        _db = db;
        _verification = verification;
        _settings = settings;
        _flagWriter = flagWriter;
        _reputation = reputation;
        _outbox = outbox;
        _clock = clock;
        _logger = logger;
        _fastPollEnabled = (fastPoll?.Value ?? new SettlementFastPollOptions()).Enabled;
    }

    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var settings = await _settings.GetAsync(cancellationToken);

        foreach (var id in await DueWithoutReadAsync(settings, nowUtc, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await ProcessAsync(id, settings, TimeSpan.Zero, cancellationToken);
        }

        // The fast lane goes first: an ordinary read that waits on the platform
        // queue must not eat into its pace.
        var fastId = _fastPollEnabled
            ? await NextFastAsync(settings, nowUtc, cancellationToken)
            : null;
        if (fastId is { } fast
            && SettlementReadSchedule.IsSlotFree(
                await LastFastReadAtAsync(settings, nowUtc, cancellationToken),
                SettlementReadSchedule.FastReadSpacing,
                nowUtc))
        {
            await ProcessAsync(fast, settings, SettlementReadSchedule.FastLead, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();

        var ordinaryId = await NextOrdinaryAsync(settings, nowUtc, cancellationToken);
        if (ordinaryId is { } ordinary
            && SettlementReadSchedule.IsSlotFree(
                await LastOrdinaryReadAtAsync(settings, nowUtc, cancellationToken),
                fastId is null
                    ? SettlementReadSchedule.OrdinaryReadSpacing
                    : SettlementReadSchedule.OrdinaryReadSpacingBesideFast,
                nowUtc))
        {
            await ProcessAsync(ordinary, settings, TimeSpan.Zero, cancellationToken);
        }
    }

    // ---------------- lanes ----------------

    /// <summary>
    /// Every delivered row the check may still decide. Soft-delete query filter
    /// excludes IsDeleted rows. A held or disputed transaction is skipped exactly
    /// as in the payout/sweep jobs: 03 §2.4 step 1 says a dispute opened during
    /// the window blocks the payment and waits for the dispute's own outcome, and
    /// a hold freezes everything.
    /// </summary>
    private IQueryable<Transaction> Undecided() =>
        _db.Set<Transaction>()
            .AsNoTracking()
            .Where(t => t.Status == TransactionStatus.ITEM_DELIVERED
                && !t.IsOnHold
                && !t.HasActiveDispute
                && t.SettlementVerifiedAt == null
                && t.DeliveryReversedAt == null
                && t.PayoutEligibleAt != null);

    /// <summary>
    /// The rows whose answer costs no Steam request: the sightings were completed
    /// early (T172r — due the moment <c>PayoutEligibleAt</c> arrives), or the
    /// trace question cannot be asked at all (escalated, then looked at hourly).
    /// </summary>
    private Task<List<Guid>> DueWithoutReadAsync(
        SettlementSettings settings, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var recheckBefore = nowUtc - TimeSpan.FromMinutes(settings.TraceReadIntervalMinutes);
        var escalatedRecheckBefore = nowUtc - EscalatedRecheckInterval;

        return Undecided()
            .Where(t => t.PayoutEligibleAt <= nowUtc
                && (t.SettlementSightingsCompletedAt != null
                    || ((t.ItemTraceKey == null
                            || t.BuyerTraceAlreadyHeldAt != null
                            || t.BuyerTraceBaselineAt == null)
                        && (t.SettlementCheckedAt == null || t.SettlementCheckedAt <= recheckBefore)))
                && (t.SettlementEscalatedAt == null
                    || t.SettlementCheckedAt == null
                    || t.SettlementCheckedAt <= escalatedRecheckBefore))
            .OrderBy(t => t.SettlementCheckedAt == null ? 0 : 1)
            .ThenBy(t => t.SettlementCheckedAt)
            .ThenBy(t => t.PayoutEligibleAt)
            .Take(BatchSize)
            .Select(t => t.Id)
            .ToListAsync(cancellationToken);
    }

    /// <summary>The rows only a read of the buyer's trade-offer inventory can answer.</summary>
    private static IQueryable<Transaction> NeedingRead(IQueryable<Transaction> rows) =>
        rows.Where(t => t.ItemTraceKey != null
            && t.BuyerTraceAlreadyHeldAt == null
            && t.BuyerTraceBaselineAt != null
            && t.SettlementSightingsCompletedAt == null);

    /// <summary>
    /// <see cref="SettlementReadSchedule.IsInFastWindow"/> as a query. The two
    /// must agree; <c>SettlementVerificationJobTests</c> pins both at each edge.
    /// </summary>
    private static IQueryable<Transaction> InFastWindow(
        IQueryable<Transaction> rows, SettlementSettings settings, DateTime nowUtc)
    {
        var opensUpTo = nowUtc + SettlementReadSchedule.FastLead;
        var closedAt = nowUtc - SettlementReadSchedule.FastCap;
        var closedAfterSightingAt = nowUtc
            - SettlementReadSchedule.FastCapAfterFirstSighting(settings.UnprotectedSecondSightingMinutes);

        return rows.Where(t => t.PayoutEligibleAt <= opensUpTo
            && (t.PayoutEligibleAt > closedAt
                || (t.SettlementUnprotectedFirstSeenAt != null
                    && t.PayoutEligibleAt > closedAfterSightingAt)));
    }

    /// <summary>
    /// The row in its fast window that has waited longest for a read. An
    /// escalated row is not in this lane: a human has it, and it is re-read hourly.
    /// </summary>
    private Task<Guid?> NextFastAsync(
        SettlementSettings settings, DateTime nowUtc, CancellationToken cancellationToken) =>
        LongestUnread(InFastWindow(NeedingRead(Undecided()), settings, nowUtc)
                .Where(t => t.SettlementEscalatedAt == null))
            .FirstOrDefaultAsync(cancellationToken);

    /// <summary>
    /// When the fast lane last read. Asked of every delivered row in its window,
    /// also the ones that just left the lane (verified, held, disputed): their
    /// reads were spent all the same.
    /// </summary>
    private Task<DateTime?> LastFastReadAtAsync(
        SettlementSettings settings, DateTime nowUtc, CancellationToken cancellationToken) =>
        InFastWindow(DeliveredWithTrace(), settings, nowUtc)
            .MaxAsync(t => t.SettlementCheckedAt, cancellationToken);

    /// <summary>
    /// The row on the ordinary interval that has waited longest: past its fast
    /// window (or the window is switched off), or escalated — then hourly.
    /// </summary>
    private Task<Guid?> NextOrdinaryAsync(
        SettlementSettings settings, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var recheckBefore = nowUtc - TimeSpan.FromMinutes(settings.TraceReadIntervalMinutes);
        var escalatedRecheckBefore = nowUtc - EscalatedRecheckInterval;

        return LongestUnread(OutsideFastWindow(NeedingRead(Undecided()), settings, nowUtc)
                .Where(t => (t.SettlementCheckedAt == null || t.SettlementCheckedAt <= recheckBefore)
                    && (t.SettlementEscalatedAt == null
                        || t.SettlementCheckedAt == null
                        || t.SettlementCheckedAt <= escalatedRecheckBefore)))
            .FirstOrDefaultAsync(cancellationToken);
    }

    private Task<DateTime?> LastOrdinaryReadAtAsync(
        SettlementSettings settings, DateTime nowUtc, CancellationToken cancellationToken) =>
        OutsideFastWindow(DeliveredWithTrace(), settings, nowUtc)
            .MaxAsync(t => t.SettlementCheckedAt, cancellationToken);

    /// <summary>The complement of the fast lane among rows whose <c>PayoutEligibleAt</c> has come.</summary>
    private IQueryable<Transaction> OutsideFastWindow(
        IQueryable<Transaction> rows, SettlementSettings settings, DateTime nowUtc)
    {
        var due = rows.Where(t => t.PayoutEligibleAt <= nowUtc);
        if (!_fastPollEnabled) return due;

        var closedAt = nowUtc - SettlementReadSchedule.FastCap;
        var closedAfterSightingAt = nowUtc
            - SettlementReadSchedule.FastCapAfterFirstSighting(settings.UnprotectedSecondSightingMinutes);

        return due.Where(t => t.SettlementEscalatedAt != null
            || (t.PayoutEligibleAt <= closedAt
                && (t.SettlementUnprotectedFirstSeenAt == null
                    || t.PayoutEligibleAt <= closedAfterSightingAt)));
    }

    private IQueryable<Transaction> DeliveredWithTrace() =>
        _db.Set<Transaction>()
            .AsNoTracking()
            .Where(t => t.Status == TransactionStatus.ITEM_DELIVERED && t.ItemTraceKey != null);

    private static IQueryable<Guid?> LongestUnread(IQueryable<Transaction> rows) =>
        rows.OrderBy(t => t.SettlementCheckedAt == null ? 0 : 1)
            .ThenBy(t => t.SettlementCheckedAt)
            .ThenBy(t => t.PayoutEligibleAt)
            .Select(t => (Guid?)t.Id);

    // ---------------- one row ----------------

    private async Task ProcessAsync(
        Guid transactionId,
        SettlementSettings settings,
        TimeSpan lead,
        CancellationToken cancellationToken)
    {
        try
        {
            await DecideAsync(transactionId, settings, lead, cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            // A hold, a dispute or an admin decision was written while Steam was
            // being read. That write wins: drop everything this round staged
            // (stamps, observation, outbox) and let a later tick see the row as
            // it is now. The other rows of this tick are not affected.
            _db.ChangeTracker.Clear();
            _logger.LogInformation(ex,
                "Transaction {TransactionId}: settlement round lost a concurrent update — nothing from it was saved",
                transactionId);
        }
    }

    private async Task DecideAsync(
        Guid transactionId,
        SettlementSettings settings,
        TimeSpan lead,
        CancellationToken cancellationToken)
    {
        var transaction = await _db.Set<Transaction>()
            .FirstOrDefaultAsync(t => t.Id == transactionId, cancellationToken);

        var startedAtUtc = _clock.GetUtcNow().UtcDateTime;

        // Re-validate inside the loop (09 §13.3): a concurrent admin hold,
        // dispute, resolution or a pushed-out window must not be overwritten by
        // a stale tick that selected this row before the write.
        if (transaction is null
            || transaction.Status != TransactionStatus.ITEM_DELIVERED
            || transaction.IsOnHold
            || transaction.HasActiveDispute
            || transaction.SettlementVerifiedAt is not null
            || transaction.DeliveryReversedAt is not null
            || transaction.PayoutEligibleAt is not { } eligibleAt
            || eligibleAt > startedAtUtc + lead)
        {
            return;
        }

        var before = TraceState.Of(transaction);

        SettlementVerificationResult result;
        try
        {
            result = await _verification.VerifyAsync(transaction, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A read that threw is absence of information, not a finding. Stamp
            // the round so the queue rotates and try again on a later tick.
            _logger.LogWarning(ex,
                "Transaction {TransactionId}: settlement verification threw — treated as inconclusive",
                transaction.Id);
            transaction.SettlementCheckedAt = startedAtUtc;
            await _db.SaveChangesAsync(cancellationToken);
            return;
        }

        // Written on every arm, including the ones that conclude nothing: this
        // is the column the lane ordering and the read pace depend on.
        transaction.SettlementCheckedAt = startedAtUtc;

        // The verdict is acted on at the time it exists, not the time the round
        // began: a read that starts just before PayoutEligibleAt may end after it.
        var nowUtc = _clock.GetUtcNow().UtcDateTime;

        // T172r — nothing is paid, refunded or escalated before PayoutEligibleAt.
        // The verification service already answers early rounds with Pending;
        // this is the same rule where the money moves.
        if (nowUtc < eligibleAt
            && result.Verdict is not (SettlementVerdict.Pending or SettlementVerdict.Inconclusive))
        {
            _logger.LogError(
                "Transaction {TransactionId}: settlement returned {Verdict} before PayoutEligibleAt "
                + "({EligibleAt:O}) — ignored, the row is examined again",
                transaction.Id, result.Verdict, eligibleAt);
            await _db.SaveChangesAsync(cancellationToken);
            return;
        }

        switch (result.Verdict)
        {
            case SettlementVerdict.Verified:
                await ClearForPayoutAsync(transaction, result, nowUtc, cancellationToken);
                break;

            case SettlementVerdict.ReversalSignature when settings.ReversalAutoRefundEnabled:
                await ApplyReversalAsync(transaction, result, nowUtc, cancellationToken);
                break;

            case SettlementVerdict.ReversalSignature:
                await EscalateAsync(
                    transaction, SettlementReviewReasons.ReversalGated, result, nowUtc, cancellationToken);
                break;

            case SettlementVerdict.AmbiguousDeparture:
                await EscalateAsync(
                    transaction, SettlementReviewReasons.AmbiguousDeparture, result, nowUtc, cancellationToken);
                break;

            // No threshold on this arm. The unreadable threshold exists to give
            // a closed inventory time to open; here there is nothing to wait
            // for, and waiting only holds an honest seller's money for another
            // two days before asking the same human the same question
            // (validator finding B1, owner decision 2026-08-16).
            case SettlementVerdict.NoDeliveryReference:
                await EscalateAsync(
                    transaction, SettlementReviewReasons.NoDeliveryReference, result, nowUtc, cancellationToken);
                break;

            // T172g — the trace route is waiting (still trade-protected, the
            // second context-2 sighting is not due, or one anomalous read is not
            // yet confirmed). Nothing to tell anyone — a wait past
            // PayoutEligibleAt + settlement.protection_overdue_hours comes back
            // as ProtectionOverdue instead (SettlementTraceDecision.CapOverdue).
            case SettlementVerdict.Pending:
                // Information when the round changed what is known, Debug when it
                // only repeated it: in the fast window this line comes every 20 s.
                _logger.Log(
                    before == TraceState.Of(transaction) ? LogLevel.Debug : LogLevel.Information,
                    "Transaction {TransactionId}: settlement waiting on the trace — {Detail}",
                    transaction.Id, result.Detail);
                await _db.SaveChangesAsync(cancellationToken);
                break;

            // T172g — conditions no later round can resolve on its own, or that
            // say the protection behaved unlike Steam's documented 7 days: a
            // human decides; the payout stays parked (no threshold, like
            // NoDeliveryReference).
            case SettlementVerdict.Untraceable:
                await EscalateAsync(
                    transaction, SettlementReviewReasons.UntraceableItem, result, nowUtc, cancellationToken);
                break;

            case SettlementVerdict.TraceAlreadyHeld:
                await EscalateAsync(
                    transaction, SettlementReviewReasons.TraceAlreadyHeld, result, nowUtc, cancellationToken);
                break;

            case SettlementVerdict.TraceAmbiguous:
                await EscalateAsync(
                    transaction, SettlementReviewReasons.TraceAmbiguous, result, nowUtc, cancellationToken);
                break;

            case SettlementVerdict.ProtectionOverdue:
                await EscalateAsync(
                    transaction, SettlementReviewReasons.ProtectionOverdue, result, nowUtc, cancellationToken);
                break;

            case SettlementVerdict.Inconclusive:
            default:
                await HandleInconclusiveAsync(transaction, result, settings, nowUtc, cancellationToken);
                break;
        }
    }

    /// <summary>
    /// The item is still with the buyer: stamp the clearance the COMPLETED
    /// guard reads, and let <c>SellerPayoutQueueJob</c> queue the payout —
    /// unless an earlier round already watched the item LEAVE.
    /// </summary>
    /// <remarks>
    /// The refusal is the whole point of persisting the escalation reason. A
    /// departure that was escalated once must not be erased by a later reading:
    /// the class-count route in particular says "item duruyor" the moment the
    /// buyer acquires any other copy of the same skin, and without this guard
    /// that reading released the money while an <c>ADMIN_ESCALATION</c> was
    /// still open on the same transaction and nobody was told (validator
    /// finding N2). Only the human path (07 §9.22b) may end such a case.
    /// </remarks>
    private async Task ClearForPayoutAsync(
        Transaction transaction,
        SettlementVerificationResult result,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        if (SettlementReviewReasons.ObservedDeparture(transaction.SettlementEscalationReason))
        {
            _logger.LogWarning(
                "Transaction {TransactionId}: settlement now reads as verified ({Detail}) but an "
                + "escalation raised on an OBSERVED departure ({Reason}) is still open — clearance "
                + "withheld, the payout stays parked for the admin decision (02 §4.5.1)",
                transaction.Id, result.Detail, transaction.SettlementEscalationReason);

            await _db.SaveChangesAsync(cancellationToken);
            return;
        }

        transaction.SettlementVerifiedAt = nowUtc;

        _logger.LogInformation(
            "Transaction {TransactionId}: settlement verified — {Detail}",
            transaction.Id, result.Detail);

        await _db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Reversal proven and the gate open: refund the buyer, refuse the seller's
    /// payout, flag the seller's account (02 §4.5.1).
    /// </summary>
    private async Task ApplyReversalAsync(
        Transaction transaction,
        SettlementVerificationResult result,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var previousStatus = transaction.Status;

        // Stamped before the trigger so the transaction can never be observed in
        // REFUNDED without the column that says WHY it refunded — and so the
        // COMPLETED guard's second half (DeliveryReversedAt is null) is already
        // false if anything races us.
        transaction.DeliveryReversedAt = nowUtc;

        var machine = new TransactionStateMachine(transaction, transaction.RowVersion);
        try
        {
            machine.Fire(TransactionTrigger.DeliveryReversed);
        }
        catch (DomainException ex)
        {
            transaction.DeliveryReversedAt = null;
            _logger.LogError(ex,
                "Transaction {TransactionId}: settlement found a reversal but DeliveryReversed was "
                + "refused ({ErrorCode}) — the stamp was rolled back and the transaction stays in {Status}",
                transaction.Id, ex.ErrorCode, transaction.Status);

            // The round itself still happened; keep the ordering stamp.
            await _db.SaveChangesAsync(cancellationToken);
            return;
        }

        // WP15 — audit-trail row (06 §3.6). SYSTEM actor: this conclusion is the
        // platform's own inference, not a user or admin action.
        TransactionHistoryRecorder.Record(
            _db, transaction, previousStatus, TransactionTrigger.DeliveryReversed,
            ActorType.SYSTEM, SeedConstants.SystemUserId, nowUtc);

        // The money side. Same event the timeout/admin-cancel refund paths use,
        // so the buyer refund travels the one audited transfer pipeline (WP2)
        // rather than a second one invented here.
        if (transaction.BuyerId is { } buyerId && !string.IsNullOrEmpty(transaction.BuyerRefundAddress))
        {
            await _outbox.PublishAsync(
                new PaymentRefundToBuyerRequestedEvent(
                    EventId: Guid.NewGuid(),
                    TransactionId: transaction.Id,
                    BuyerId: buyerId,
                    BuyerRefundAddress: transaction.BuyerRefundAddress,
                    OccurredAt: nowUtc),
                cancellationToken);
        }
        else
        {
            // Structurally unreachable (06 §3.5 requires both fields from
            // ACCEPTED onward), but a delivered transaction without a refund
            // address would silently keep the buyer's money — say so loudly.
            _logger.LogError(
                "Transaction {TransactionId}: reversal detected but the buyer refund could not be "
                + "requested (BuyerId={BuyerId}, refund address set={HasAddress}) — admin action required",
                transaction.Id, transaction.BuyerId,
                !string.IsNullOrEmpty(transaction.BuyerRefundAddress));
        }

        // 02 §4.5.1 — "satıcı hesabına dolandırıcılık işareti konur". Account
        // level, so §14.2 can count the repeat (06 §3.12: ACCOUNT_LEVEL rows
        // carry no TransactionId, hence the id in the payload).
        await _flagWriter.StageAccountFlagAsync(
            transaction.SellerId,
            FraudFlagType.DELIVERY_REVERSED,
            JsonSerializer.Serialize(new
            {
                transactionId = transaction.Id,
                itemName = transaction.ItemName,
                itemAssetId = transaction.ItemAssetId,
                deliveredBuyerAssetId = transaction.DeliveredBuyerAssetId,
                itemDeliveredAt = transaction.ItemDeliveredAt,
                payoutEligibleAt = transaction.PayoutEligibleAt,
                detectedAt = nowUtc,
                buyerVisibility = result.BuyerVisibility?.ToString(),
                sellerVisibility = result.SellerVisibility?.ToString(),
                observedClassCount = result.ObservedClassCount,
                expectedClassCount = result.ExpectedClassCount,
                detail = result.Detail,
            }),
            cancellationToken);

        await _outbox.PublishAsync(
            new SettlementReversalDetectedEvent(
                EventId: Guid.NewGuid(),
                TransactionId: transaction.Id,
                SellerId: transaction.SellerId,
                BuyerId: transaction.BuyerId ?? Guid.Empty,
                ItemName: transaction.ItemName,
                OccurredAt: nowUtc),
            cancellationToken);

        // Realtime relay (WP9) — the parties' screens must not keep showing a
        // settlement countdown for a transaction that has refunded.
        await _outbox.PublishAsync(
            new TransactionStatusChangedEvent(
                EventId: Guid.NewGuid(),
                TransactionId: transaction.Id,
                FromStatus: previousStatus,
                ToStatus: transaction.Status,
                OccurredAt: nowUtc),
            cancellationToken);

        _logger.LogWarning(
            "Transaction {TransactionId}: trade reversal confirmed at settlement — REFUNDED, "
            + "seller {SellerId} flagged (02 §4.5.1). {Detail}",
            transaction.Id, transaction.SellerId, result.Detail);

        await _db.SaveChangesAsync(cancellationToken);

        // 06 §3.1 put REFUNDED[DeliveryReversedAt NOT NULL] in the denominator of
        // SuccessfulTransactionRate, but that column is denormalised: it only
        // changes when somebody asks for a recompute. Every other terminal
        // transition already does (PayoutCompletedConsumer, TimeoutExecutor,
        // DeadlineScannerJob, TransactionCancellationService); without this call
        // the heaviest fraud in the model left the seller's score untouched
        // until some OTHER transaction of theirs went terminal — which may never
        // happen (validator finding B3).
        //
        // Strictly AFTER the flush: the aggregator reads the transaction with
        // AsNoTracking, so before the save it would still see ITEM_DELIVERED and
        // a null DeliveryReversedAt, and the row would miss the denominator
        // filter entirely (ITransactionReputationRefresher's documented
        // precondition). evaluateCooldown is false because the cooldown query
        // counts only the CANCELLED_* statuses — REFUNDED never enters it.
        await _reputation.RefreshAsync(
            transaction.SellerId, transaction.BuyerId, evaluateCooldown: false, cancellationToken);

        // 02 §14.2 — a reversal is the third member of the non-delivery family:
        // the buyer paid and ends without the item. It counts toward the repeat
        // sanction next to delivery timeouts and post-payment seller cancels.
        await _reputation.EvaluateNonDeliveryAsync(transaction.Id, cancellationToken);

        await _db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Inconclusive: retry silently until the configured threshold, then ask a
    /// human. The payout stays parked throughout — the threshold decides WHEN
    /// somebody is told, never whether the money moves.
    /// </summary>
    private async Task HandleInconclusiveAsync(
        Transaction transaction,
        SettlementVerificationResult result,
        SettlementSettings settings,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var overdueSince = transaction.PayoutEligibleAt ?? nowUtc;
        var stuckFor = nowUtc - overdueSince;

        if (stuckFor >= TimeSpan.FromHours(settings.UnreadableEscalationHours))
        {
            await EscalateAsync(
                transaction, SettlementReviewReasons.Unreadable, result, nowUtc, cancellationToken);
            return;
        }

        _logger.LogDebug(
            "Transaction {TransactionId}: settlement check inconclusive ({Detail}) — retrying; "
            + "{Hours:F1}h of {Threshold}h before escalation",
            transaction.Id, result.Detail, stuckFor.TotalHours, settings.UnreadableEscalationHours);

        await _db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Hand the transaction to an admin. Idempotent on
    /// <see cref="Transaction.SettlementEscalatedAt"/>: the admin is told once,
    /// not once per tick, and the transaction keeps being re-checked in case the
    /// inventory becomes readable before anyone acts.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The reason is also written to the transaction, not just to the event.
    /// Two things need it there: the triage query has to tell an unreadable
    /// inventory from a delivery that left no reference at all (different
    /// procedures — DEPLOY_RUNBOOK §I.3 vs §I.5), and
    /// <see cref="ClearForPayoutAsync"/> has to know whether a departure was
    /// ever observed.
    /// </para>
    /// <para>
    /// A later round may only ever RAISE the recorded reason — an inventory that
    /// opens and shows the item gone is a strictly stronger finding than "could
    /// not read" — and it never re-notifies, because a human is already looking.
    /// Lowering it is refused: this arm is the only writer of the field
    /// <see cref="ClearForPayoutAsync"/> keys its refusal on, so an unpoliced
    /// overwrite let the rule unwrite itself. One <c>Inconclusive</c> round past
    /// the unreadable threshold — a buyer hiding their inventory is enough —
    /// turned <c>SETTLEMENT_REVERSAL_GATED</c> into <c>SETTLEMENT_UNREADABLE</c>,
    /// and the next "item is there" reading then stamped the clearance and
    /// released the money over an open <c>ADMIN_ESCALATION</c> with no second
    /// notification (validator finding B4; ranks in
    /// <see cref="SettlementReviewReasons.Strength(string?)"/>).
    /// </para>
    /// </remarks>
    private async Task EscalateAsync(
        Transaction transaction,
        string reason,
        SettlementVerificationResult result,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        if (transaction.SettlementEscalatedAt is not null)
        {
            var recordedReason = transaction.SettlementEscalationReason;

            if (string.Equals(recordedReason, reason, StringComparison.Ordinal))
            {
                _logger.LogDebug(
                    "Transaction {TransactionId}: settlement already escalated at {EscalatedAt} — "
                    + "re-checked ({Reason}), no second notification",
                    transaction.Id, transaction.SettlementEscalatedAt, reason);
            }
            else if (SettlementReviewReasons.Strength(reason)
                > SettlementReviewReasons.Strength(recordedReason))
            {
                _logger.LogWarning(
                    "Transaction {TransactionId}: settlement escalation reason raised "
                    + "{PreviousReason} → {Reason} on re-check — {Detail}",
                    transaction.Id, recordedReason, reason, result.Detail);

                transaction.SettlementEscalationReason = reason;
            }
            else
            {
                _logger.LogWarning(
                    "Transaction {TransactionId}: a later settlement round read {Reason} but the "
                    + "recorded reason {PreviousReason} is at least as strong — the recorded reason "
                    + "is KEPT, because lowering it would let a subsequent 'item is there' round "
                    + "release the payout over this open escalation (02 §4.5.1). {Detail}",
                    transaction.Id, reason, recordedReason, result.Detail);
            }

            await _db.SaveChangesAsync(cancellationToken);
            return;
        }

        transaction.SettlementEscalatedAt = nowUtc;
        transaction.SettlementEscalationReason = reason;

        await _outbox.PublishAsync(
            new SettlementReviewRequiredEvent(
                EventId: Guid.NewGuid(),
                TransactionId: transaction.Id,
                SellerId: transaction.SellerId,
                BuyerId: transaction.BuyerId,
                Reason: reason,
                Detail: result.Detail,
                OccurredAt: nowUtc),
            cancellationToken);

        _logger.LogWarning(
            "Transaction {TransactionId}: settlement escalated to admin ({Reason}) — {Detail}",
            transaction.Id, reason, result.Detail);

        await _db.SaveChangesAsync(cancellationToken);
    }

    // Hangfire serializes Expression<Action<T>>; expose a sync wrapper.
    // One run at a time: two of them would re-read and re-decide the same rows,
    // and the reads are rate-limited and the decisions move money. A tick that
    // finds a run in progress ends at once — it must not hold a worker while it
    // waits (SkipWhenRunningAttribute). No retries either: the next tick is the
    // retry, and at this period three retries per failure would pile up.
    [SkipWhenRunning(ConcurrencyLockResource)]
    [AutomaticRetry(Attempts = 0, OnAttemptsExceeded = AttemptsExceededAction.Delete)]
    public void Execute() => ExecuteAsync().GetAwaiter().GetResult();

    /// <summary>What the trace rounds have established so far — compared to see whether a round learned anything.</summary>
    private readonly record struct TraceState(DateTime? FirstSeenAt, DateTime? CompletedAt, DateTime? AnomalySeenAt)
    {
        public static TraceState Of(Transaction transaction) => new(
            transaction.SettlementUnprotectedFirstSeenAt,
            transaction.SettlementSightingsCompletedAt,
            transaction.SettlementAnomalySeenAt);
    }
}
