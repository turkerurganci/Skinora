using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.Shared.Domain.Seed;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Exceptions;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.History;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Application.Settlement;
using Skinora.Transactions.Application.Steam;
using Skinora.Transactions.Domain.Entities;
using Skinora.Transactions.Domain.StateMachine;
using Skinora.Users.Domain.Entities;

namespace Skinora.Transactions.Application.Delivery;

/// <summary>
/// T127 — default <see cref="IDeliveryTimeoutRound"/>. Turns one
/// <see cref="DeliveryVerdict"/> into the action 03 §4.4 step 1 prescribes.
/// </summary>
/// <remarks>
/// <para>
/// The mapping, and why each arm is what it is:
/// </para>
/// <list type="table">
///   <item>
///     <term>Delivered</term>
///     <description>
///       Evidence sufficient and nothing gates it → <c>ITEM_DELIVERED</c>. This
///       is the arm the whole round exists for: it stops the platform from
///       refunding a buyer who already has the item.
///     </description>
///   </item>
///   <item>
///     <term>InventoryEvidencePendingReview</term>
///     <description>
///       Held. The evidence says the item ARRIVED, so cancelling would be
///       plainly wrong; the launch gate only withholds the automatic payout
///       until a human has read the capture (DEPLOY_RUNBOOK §H).
///     </description>
///   </item>
///   <item>
///     <term>MisdeliverySignature</term>
///     <description>
///       Held and escalated. 02 §9.2 is explicit that this case "işlem sessizce
///       iptal edilmez" — the item went somewhere, and where it went is an admin
///       question, not a timeout's.
///     </description>
///   </item>
///   <item>
///     <term>NoMovement / Inconclusive</term>
///     <description>
///       Cancel only when the platform can prove the seller still holds the
///       item; otherwise held. See <see cref="SellerProvenToStillHoldTheItem"/>.
///     </description>
///   </item>
/// </list>
/// </remarks>
public sealed class DeliveryTimeoutRound : IDeliveryTimeoutRound
{
    private readonly AppDbContext _db;
    private readonly IDeliveryVerificationService _verification;
    private readonly IDeliveryMisdeliveryEscalator _escalator;
    private readonly ISettlementSettingsProvider _settlementSettings;
    private readonly IOutboxService _outbox;
    private readonly ISteamTradeEligibilityChecker _steamTradeEligibility;
    private readonly ILogger<DeliveryTimeoutRound> _logger;
    private readonly TimeProvider _clock;

    public DeliveryTimeoutRound(
        AppDbContext db,
        IDeliveryVerificationService verification,
        IDeliveryMisdeliveryEscalator escalator,
        ISettlementSettingsProvider settlementSettings,
        IOutboxService outbox,
        ISteamTradeEligibilityChecker steamTradeEligibility,
        ILogger<DeliveryTimeoutRound> logger,
        TimeProvider clock)
    {
        _settlementSettings = settlementSettings;
        _db = db;
        _verification = verification;
        _escalator = escalator;
        _outbox = outbox;
        _steamTradeEligibility = steamTradeEligibility;
        _logger = logger;
        _clock = clock;
    }

    public async Task<DeliveryTimeoutDecision> RunAsync(
        Transaction transaction,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        var nowUtc = _clock.GetUtcNow().UtcDateTime;

        // Stamped before any arm runs, including the short-circuits below: the
        // scanner's fairness window asks "when did we last LOOK at this row",
        // not "when did we last conclude something" (T127 validation finding
        // B2). A round that reaches no conclusion is exactly the one that must
        // step aside so a never-examined delivery can take its slot.
        transaction.DeliveryRoundAt = nowUtc;

        // ---------- Re-entry: the signature is already on record ----------
        // A held transaction stays overdue forever, so every scanner pass
        // reaches it again. The verification engine already short-circuits when
        // the recorded evidence is SUFFICIENT (no Steam read), but the
        // misdelivery signature is not sufficiency — it is a finding, and
        // re-deriving it would spend two rate-limited inventory reads per pass
        // on a question that already has an owner.
        //
        // The gate asks the CAPTURE, not the evidence flags (T127 validation
        // finding B1). Both name the same three bits, but only one of them
        // carries the qualifier the engine applies: a signature needs
        // sellerSideKnown && buyerSideKnown (DeliveryVerificationService), so
        // "seller's asset gone + buyer's inventory private" raises
        // SELLER_ASSET_GONE and still verdicts Inconclusive — the platform
        // cannot see, which 08 §2.3 forbids reading as a negative finding.
        // Gating on the bare flag test made the next pass escalate a seller who
        // may well have delivered; gating on a recorded MisdeliverySignature
        // verdict cannot, because that verdict is the engine's own conclusion.
        //
        // The escalation is re-asserted rather than assumed. It is idempotent
        // and costs one indexed read, and that turns the only partial-commit
        // hazard in this file into a self-healing one: if a previous pass
        // committed the capture but its escalation was rolled back, this pass
        // raises the dispute instead of skipping past a signature nobody was
        // ever told about.
        if (await MisdeliveryFirstObservedAtAsync(transaction.Id, cancellationToken) is { } recordedAt)
        {
            var reasserted = await _escalator.EscalateAsync(
                transaction, nowUtc, recordedAt, cancellationToken);
            _logger.LogDebug(
                "Transaction {TransactionId}: misdelivery signature already recorded — no Steam "
                + "read spent, escalation re-asserted ({Outcome})",
                transaction.Id, reasserted);
            return ReleasedByAdminRuling(transaction, reasserted, nowUtc);
        }

        // Fresh, never cached: this round decides whether money moves, and the
        // sidecar's 120-second cache can still show an item the seller traded
        // away two minutes ago (02 §10.1).
        var result = await _verification.VerifyAsync(
            transaction, InventoryReadFreshness.Fresh, cancellationToken);

        // Persisted on every arm, including the ones that conclude nothing:
        // evidence flags are observations, and recording them is what lets the
        // next round (and the buyer's own confirm-receipt) build on this one
        // instead of re-deriving it. The timestamp is the field that must wait —
        // see the Delivered arm.
        transaction.DeliveryEvidence = result.Evidence;

        switch (result.Verdict)
        {
            case DeliveryVerdict.Delivered:
                return await DeliverAsync(transaction, result, nowUtc, cancellationToken);

            case DeliveryVerdict.InventoryEvidencePendingReview:
                return HoldForReview(transaction, result, nowUtc);

            case DeliveryVerdict.MisdeliverySignature:
                return await EscalateAsync(transaction, result, nowUtc, cancellationToken);

            // 03 §4.4 step 1: "Kanıt yoksa → aşağıdaki iptal akışı işler". The
            // qualifier below is what separates "no evidence" from "no look":
            // 08 §2.3 forbids treating an unreadable inventory as a negative
            // finding, and the expensive direction is not symmetric — a wrong
            // cancel refunds the buyer and blames a seller who may have
            // delivered, while a wrong hold only delays.
            case DeliveryVerdict.NoMovement:
            case DeliveryVerdict.Inconclusive:
            default:
                return await UndeliveredAsync(transaction, result, nowUtc, cancellationToken);
        }
    }

    /// <summary>
    /// Fire <c>DeliverItem</c> and record the round — the shared
    /// <see cref="InventoryDeliveryTransition"/>, so this round and the
    /// pre-deadline delivery poll stamp, roll back and publish the same way.
    /// </summary>
    private async Task<DeliveryTimeoutDecision> DeliverAsync(
        Transaction transaction,
        DeliveryVerificationResult result,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var transition = new InventoryDeliveryTransition(_db, _settlementSettings, _outbox, _logger);
        if (!await transition.TryDeliverAsync(transaction, result, nowUtc, cancellationToken))
            return DeliveryTimeoutDecision.Held;

        _logger.LogInformation(
            "Transaction {TransactionId}: delivery deadline passed but the verification round "
            + "proved delivery — PAYMENT_RECEIVED → ITEM_DELIVERED instead of a cancellation, "
            + "evidence {Evidence} (05 §4.4, 02 §9.2)",
            transaction.Id, transaction.DeliveryEvidence);

        return DeliveryTimeoutDecision.Delivered;
    }

    /// <summary>
    /// The launch gate arm (T125 finding F3 — the twin of the same clause in
    /// <c>DeliveryConfirmationService</c>).
    /// </summary>
    /// <remarks>
    /// <c>DeliveryVerifiedAt</c> is deliberately NOT stamped. The state-machine
    /// guard knows nothing about the gate, so stamping it here would open the
    /// gate silently and release money on an inference no human has read
    /// (DEPLOY_RUNBOOK §H). Cancelling is equally forbidden and for a simpler
    /// reason: the evidence says the item reached the buyer.
    /// </remarks>
    private DeliveryTimeoutDecision HoldForReview(
        Transaction transaction,
        DeliveryVerificationResult result,
        DateTime nowUtc)
    {
        DeliveryEvidenceCaptureRecorder.Record(_db, transaction, result, nowUtc);

        _logger.LogWarning(
            "Transaction {TransactionId}: delivery deadline passed with sufficient inventory "
            + "evidence but the launch gate is closed — held for human review, neither delivered "
            + "nor cancelled, buyer funds stay in escrow (DEPLOY_RUNBOOK §H.2)",
            transaction.Id);

        return DeliveryTimeoutDecision.Held;
    }

    /// <summary>
    /// The 02 §10.1 escalation arm: the item left the seller and never arrived.
    /// </summary>
    private async Task<DeliveryTimeoutDecision> EscalateAsync(
        Transaction transaction,
        DeliveryVerificationResult result,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        DeliveryEvidenceCaptureRecorder.Record(_db, transaction, result, nowUtc);

        // The signature is being established right now, so `nowUtc` IS its first
        // observation — which means any admin ruling already on the dispute
        // necessarily predates it (T131 finding N2). The escalator is what acts
        // on that, and it re-escalates rather than releasing.
        var outcome = await _escalator.EscalateAsync(
            transaction, nowUtc, nowUtc, cancellationToken);

        _logger.LogWarning(
            "Transaction {TransactionId}: delivery deadline passed on a misdelivery signature — "
            + "seller asset {AssetId} is gone but the buyer's {ClassId} count did not rise. "
            + "Escalated to admin ({Outcome}) instead of cancelling (02 §9.2, §10.1)",
            transaction.Id, transaction.ItemAssetId, transaction.ItemClassId, outcome);

        return ReleasedByAdminRuling(transaction, outcome, nowUtc);
    }

    /// <summary>
    /// T131 (T127 finding G3) — the one exit from the misdelivery hold.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A misdelivery signature is held rather than cancelled because 02 §9.2
    /// forbids cancelling it <em>silently</em>: something left the seller, and
    /// deciding against them without a human reading the case would punish a
    /// seller who may well have delivered. That reasoning expires the moment an
    /// admin rules on the dispute. Before this, it never expired — the row
    /// stayed PAYMENT_RECEIVED and overdue forever, so the buyer's money sat in
    /// escrow with no automatic exit and every scan re-derived the same answer.
    /// </para>
    /// <para>
    /// The ruling itself does not decide where the money goes; it only ends the
    /// silence. A buyer-favour ruling has already moved the row to REFUNDED and
    /// never reaches this scanner. A seller-favour ruling leaves the transaction
    /// exactly where it was, and 07 §9.30 already conditions the seller payout
    /// on ITEM_DELIVERED — so "uphold" cannot mean "pay out" here. What is left
    /// is the ordinary course of an expired delivery window (03 §4.4): the
    /// transaction cancels and the buyer is refunded.
    /// </para>
    /// <para>
    /// <b>What the stamp is for</b> (T131 validation finding B1). The row this
    /// produces is a <c>CANCELLED_TIMEOUT</c> out of <c>PAYMENT_RECEIVED</c>,
    /// and 06 §3.1 charges that transition to the SELLER — the same seller the
    /// ruling just cleared. Left unmarked it lowers their
    /// <c>SuccessfulTransactionRate</c> and counts toward a cancel cooldown,
    /// permanently and with no correction surface, which is the opposite of what
    /// 03 §6.4 says a seller-favour ruling means. So the release marks itself on
    /// the transaction, and both consumers read the mark. It is written HERE,
    /// beside the decision it describes, rather than by the scanner: the scanner
    /// sees only <c>Cancel</c>, and both of that value's producers look
    /// identical from there.
    /// </para>
    /// <para>
    /// <b>Which rulings qualify</b> (T131 validation finding N2). Only the ones
    /// made with the signature on record. The escalator answers that question —
    /// it is the side that can see the dispute — and reports a ruling that
    /// predates the signature as
    /// <see cref="MisdeliveryEscalationOutcome.ReEscalatedAfterRuling"/>, which
    /// falls through to <c>Held</c> below like every other non-release outcome.
    /// </para>
    /// </remarks>
    private DeliveryTimeoutDecision ReleasedByAdminRuling(
        Transaction transaction, MisdeliveryEscalationOutcome outcome, DateTime nowUtc)
    {
        if (outcome != MisdeliveryEscalationOutcome.AlreadyRuledByAdmin)
        {
            return DeliveryTimeoutDecision.Held;
        }

        transaction.TimeoutReleasedByAdminRulingAt = nowUtc;

        _logger.LogWarning(
            "Transaction {TransactionId}: an admin has ruled on the misdelivery dispute, so the "
            + "delivery timeout is no longer a silent cancellation — the expired window proceeds "
            + "to cancellation and the buyer is refunded. The cancellation is NOT recorded against "
            + "the seller: the ruling cleared them (02 §9.2, 03 §4.4, §6.4, 06 §3.1)",
            transaction.Id);

        return DeliveryTimeoutDecision.Cancel;
    }

    /// <summary>
    /// No delivery was established. Whether that may become a cancellation
    /// depends on how much the platform could actually see.
    /// </summary>
    private async Task<DeliveryTimeoutDecision> UndeliveredAsync(
        Transaction transaction,
        DeliveryVerificationResult result,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        if (SellerProvenToStillHoldTheItem(result))
        {
            // 08 §2.2a — the item being in the seller's inventory answers WHETHER
            // it was sent, not whether it COULD be. Ask Steam about the buyer
            // before the cancellation is charged to the seller: a limited buyer,
            // or one inside the 15-day trade wait, cannot receive a trade at all
            // and no action by the seller would have changed that.
            await StampIfCounterpartyBlockedAsync(transaction, nowUtc, cancellationToken);

            _logger.LogInformation(
                "Transaction {TransactionId}: delivery deadline passed and the item is still in "
                + "the seller's inventory — timeout proceeds to cancellation (03 §4.4)",
                transaction.Id);
            return DeliveryTimeoutDecision.Cancel;
        }

        _logger.LogWarning(
            "Transaction {TransactionId}: delivery deadline passed but the platform cannot "
            + "establish whether the item was sent (verdict {Verdict}, seller inventory "
            + "{SellerVisibility}) — held rather than cancelled, since absence of information is "
            + "not a negative finding (08 §2.3). Retried on the next scan.",
            transaction.Id, result.Verdict, result.SellerVisibility);

        await AlertIfLongUnreadableAsync(transaction, result, nowUtc, cancellationToken);

        return DeliveryTimeoutDecision.Held;
    }

    /// <summary>
    /// T172g plan K5 — before T172g a "seller's item gone, buyer unreadable"
    /// row waited here without limit, and only a buyer dispute ended it. Now,
    /// once the same threshold the settlement check uses
    /// (<c>settlement.unreadable_escalation_hours</c>) has passed since the
    /// deadline, admins are told once. T228 — the same for a seller whose
    /// inventory cannot be read. Visibility only: nothing is cancelled,
    /// delivered or released here.
    /// </summary>
    /// <remarks>
    /// One alert per transaction, whichever side it names
    /// (<c>DeliveryUnreadableAlertedAt</c>). A Steam outage freezes the clock and
    /// its release restarts it (<c>TimeoutFreezeService</c> sets an overdue
    /// deadline to the release time), so the outage itself is not reported
    /// transaction by transaction.
    /// </remarks>
    private async Task AlertIfLongUnreadableAsync(
        Transaction transaction,
        DeliveryVerificationResult result,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        if (transaction.DeliveryUnreadableAlertedAt is not null) return;
        if (UnreadableReason(result) is not { } reason) return;
        if (transaction.DeliveryDeadline is not { } deadline) return;

        var settings = await _settlementSettings.GetAsync(cancellationToken);
        if (nowUtc - deadline < TimeSpan.FromHours(settings.UnreadableEscalationHours)) return;

        transaction.DeliveryUnreadableAlertedAt = nowUtc;
        await _outbox.PublishAsync(
            new SettlementReviewRequiredEvent(
                EventId: Guid.NewGuid(),
                TransactionId: transaction.Id,
                SellerId: transaction.SellerId,
                BuyerId: transaction.BuyerId,
                Reason: reason,
                Detail: $"Teslim süresi {settings.UnreadableEscalationHours} saatten uzun süre önce doldu; "
                    + (reason == SettlementReviewReasons.DeliverySellerUnreadable
                        ? SellerUnreadableDetail(result)
                        : "item satıcıdan ayrıldı ama alıcı tarafı (teklif listesi) okunamıyor. ")
                    + "Para parkta; işlem bekliyor.",
                OccurredAt: nowUtc),
            cancellationToken);

        _logger.LogWarning(
            "Transaction {TransactionId}: {Reason} for {Hours}h past the delivery deadline (seller "
            + "inventory {SellerVisibility}, evidence {Evidence}) — admins alerted once",
            transaction.Id, reason, settings.UnreadableEscalationHours,
            result.SellerVisibility, result.Evidence);
    }

    /// <summary>
    /// Which unreadable side keeps the verdict open; <c>null</c> when neither
    /// does. With the seller's half already on record the buyer's read alone
    /// would settle the round, so the buyer is named first there.
    /// </summary>
    private static string? UnreadableReason(DeliveryVerificationResult result)
    {
        if (result.Verdict != DeliveryVerdict.Inconclusive) return null;

        var itemGone = result.Evidence.HasFlag(DeliveryEvidence.SELLER_ASSET_GONE);
        var buyerRead = result.BuyerTraceRead is { } trace
            ? trace.Outcome == PartnerTraceReadOutcome.Read && trace.TotalMatches <= 1
            : result.BuyerVisibility == InventoryVisibility.Public;

        if (result.SellerVisibility != InventoryVisibility.Public && (!itemGone || buyerRead))
            return SettlementReviewReasons.DeliverySellerUnreadable;

        return itemGone ? SettlementReviewReasons.DeliveryBuyerUnreadable : null;
    }

    private static string SellerUnreadableDetail(DeliveryVerificationResult result)
    {
        var seenAtBuyer = (result.Evidence
            & (DeliveryEvidence.INVENTORY_DELTA | DeliveryEvidence.BUYER_TRACE_SEEN)) != DeliveryEvidence.NONE;
        return (result.SellerVisibility == InventoryVisibility.Private
                ? "satıcının Steam envanteri gizli, "
                : "satıcının Steam envanteri okunamıyor, ")
            + "eşyanın gönderilip gönderilmediği bilinmiyor. "
            + (seenAtBuyer ? "DİKKAT: eşya alıcı tarafında görüldü. " : string.Empty);
    }

    /// <summary>
    /// 08 §2.2a — record that the counterparty's Steam account is what made the
    /// action impossible, so the reputation aggregator and the cancel-cooldown
    /// evaluator both skip this row.
    /// </summary>
    /// <remarks>
    /// Stamped only on a POSITIVE finding. An unreadable answer leaves the
    /// column NULL and the ordinary attribution stands: "Steam could not be
    /// asked" is not evidence that the buyer blocked anything, and clearing
    /// fault from silence would let any Steam outage erase real non-delivery.
    /// That is the same rule <see cref="SellerProvenToStillHoldTheItem"/>
    /// applies one question earlier, pointed at the other party.
    /// </remarks>
    private async Task StampIfCounterpartyBlockedAsync(
        Transaction transaction, DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (transaction.BuyerId is not { } buyerId) return;

        var buyer = await _db.Set<User>()
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == buyerId, cancellationToken);
        if (buyer is null) return;

        var eligibility = await _steamTradeEligibility.EvaluateAsync(buyer, cancellationToken);
        if (eligibility.Status is not (SteamTradeEligibilityStatus.Limited
            or SteamTradeEligibilityStatus.TooNew))
        {
            return;
        }

        transaction.TimeoutBlockedByCounterpartyAt = nowUtc;

        _logger.LogWarning(
            "Transaction {TransactionId}: the delivery window expired but the BUYER's Steam "
            + "account cannot trade ({Status}) — the cancellation proceeds and the buyer is "
            + "refunded, but it is NOT recorded against the seller, who could not have delivered "
            + "to that account at all (08 §2.2a, 02 §13)",
            transaction.Id, eligibility.Status);
    }

    /// <summary>
    /// The single positive test that authorises a delivery-timeout cancellation:
    /// the seller's inventory was readable this round and the transaction's
    /// asset is still in it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It covers <see cref="DeliveryVerdict.NoMovement"/> by construction — that
    /// verdict requires both sides read with nothing observed — and it is what
    /// makes <see cref="DeliveryVerdict.Inconclusive"/> decidable in the one
    /// shape that recurs in production: the buyer's inventory is private (02
    /// §9.2 accepts this and warns them that their own confirmation is then the
    /// only route) while the seller's is readable and still holds the item.
    /// Refusing to cancel there would leave the buyer's money locked with no
    /// exit but an admin.
    /// </para>
    /// <para>
    /// The two shapes it deliberately refuses:
    /// <c>SELLER_ASSET_GONE</c> with an unreadable buyer side — something left
    /// the seller and cancelling would punish a seller who may have delivered —
    /// and an unreadable seller side, where the platform has no observation at
    /// all. Both are held and retried; a Steam outage is meant to be absorbed by
    /// freezing the phase (<c>TimeoutFreezeReasonScopes.STEAM_OUTAGE</c>), not
    /// by cancelling into it.
    /// </para>
    /// </remarks>
    private static bool SellerProvenToStillHoldTheItem(DeliveryVerificationResult result)
        => result.SellerVisibility == InventoryVisibility.Public
            && !result.Evidence.HasFlag(DeliveryEvidence.SELLER_ASSET_GONE);

    /// <summary>
    /// When a previous round first reached
    /// <see cref="DeliveryVerdict.MisdeliverySignature"/> on this transaction,
    /// or <c>null</c> if none ever did.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The capture is the record of the engine's conclusion, and the conclusion
    /// is what the re-entry gate needs — <c>Transaction.DeliveryEvidence</c>
    /// holds observations, and an observation of <c>SELLER_ASSET_GONE</c> is
    /// raised on paths the engine deliberately refuses to call a signature.
    /// </para>
    /// <para>
    /// The verdict is compared by name because that is how the column stores it
    /// (06 §3.5a): these rows outlive the enum's ordering. One indexed seek on
    /// <c>IX_DeliveryEvidenceCaptures_TransactionId</c>, and the answer never
    /// reverts — the escalation it stands for is a dispute row an admin owns.
    /// </para>
    /// <para>
    /// The EARLIEST observation is the one returned, not the latest (T131
    /// finding N2). The question downstream is whether an admin who has already
    /// ruled had the signature in front of them, and the first capture is when
    /// it reached their queue; a later round re-recording the same finding must
    /// not push that moment forward and turn a ruling made WITH the evidence
    /// into one made without it.
    /// </para>
    /// </remarks>
    private async Task<DateTime?> MisdeliveryFirstObservedAtAsync(
        Guid transactionId, CancellationToken cancellationToken)
        => await _db.Set<DeliveryEvidenceCapture>()
            .AsNoTracking()
            .Where(c => c.TransactionId == transactionId
                        && c.Verdict == MisdeliverySignatureVerdictName)
            .OrderBy(c => c.ObservedAt)
            .Select(c => (DateTime?)c.ObservedAt)
            .FirstOrDefaultAsync(cancellationToken);

    private static readonly string MisdeliverySignatureVerdictName =
        nameof(DeliveryVerdict.MisdeliverySignature);
}
