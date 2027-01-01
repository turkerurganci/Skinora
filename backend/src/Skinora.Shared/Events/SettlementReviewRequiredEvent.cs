using Skinora.Shared.Domain;

namespace Skinora.Shared.Events;

/// <summary>
/// T129 — the settlement re-check could not be closed by the platform alone and
/// a human has to decide (03 §2.4 step 2, third branch + the ambiguous
/// departure). Raised at most once per transaction
/// (<c>Transaction.SettlementEscalatedAt</c> is the idempotency marker); the
/// payout stays parked either way.
/// </summary>
/// <remarks>
/// Four situations reach here, and none of them may move money on their own:
/// <list type="bullet">
///   <item>an inventory that stayed unreadable past
///         <c>settlement.unreadable_escalation_hours</c> — absence of
///         information, never a finding (08 §2.3);</item>
///   <item>a delivery that left NO reference to measure against, so the check
///         has no decision input and never will — escalated on the first round
///         rather than after the threshold, because retrying cannot win
///         anything;</item>
///   <item>the item left the buyer but nothing shows it went back to the seller
///         — a reversal and an onward sale look identical from one side, and
///         they call for opposite actions;</item>
///   <item>a reversal signature raised while the auto-refund launch gate is
///         closed.</item>
/// </list>
/// </remarks>
/// <param name="EventId">Outbox-level event identifier.</param>
/// <param name="TransactionId">Transaction awaiting an admin decision.</param>
/// <param name="SellerId">Seller side of the transaction.</param>
/// <param name="BuyerId">Buyer side of the transaction.</param>
/// <param name="Reason">Machine-readable reason code (see <c>SettlementReviewReasons</c>).</param>
/// <param name="Detail">The check's own summary of what it saw.</param>
/// <param name="OccurredAt">UTC timestamp the escalation was committed.</param>
public record SettlementReviewRequiredEvent(
    Guid EventId,
    Guid TransactionId,
    Guid SellerId,
    Guid? BuyerId,
    string Reason,
    string Detail,
    DateTime OccurredAt) : IDomainEvent;

/// <summary>
/// Reason codes for <see cref="SettlementReviewRequiredEvent.Reason"/>, also
/// persisted on <c>Transaction.SettlementEscalationReason</c>.
/// </summary>
/// <remarks>
/// <para>
/// The codes split into two classes and the split is load-bearing:
/// <see cref="AmbiguousDeparture"/> and <see cref="ReversalGated"/> were raised
/// by a round that OBSERVED the item leave the buyer, so they are sticky — a
/// later round may not silently clear them for payout. <see cref="Unreadable"/>
/// and <see cref="NoDeliveryReference"/> observed nothing, so a later round that
/// does see the item is genuinely new information in the safe direction.
/// </para>
/// <para>
/// Because the stickiness is keyed on the recorded VALUE, the recorded value
/// itself has to be protected: see <see cref="Strength(string?)"/>.
/// </para>
/// </remarks>
public static class SettlementReviewReasons
{
    /// <summary>An inventory stayed unreadable past the escalation threshold.</summary>
    public const string Unreadable = "SETTLEMENT_UNREADABLE";

    /// <summary>
    /// The delivery left no reference the check can measure against — no
    /// <c>DeliveredBuyerAssetId</c> and no buyer baseline — so the buyer side is
    /// not "unreadable", it is unanswerable, permanently (T129 fix round, B1).
    /// </summary>
    public const string NoDeliveryReference = "SETTLEMENT_NO_DELIVERY_REFERENCE";

    /// <summary>The item left the buyer without proof it returned to the seller.</summary>
    public const string AmbiguousDeparture = "SETTLEMENT_AMBIGUOUS_DEPARTURE";

    /// <summary>Reversal signature raised while the auto-refund gate is closed.</summary>
    public const string ReversalGated = "SETTLEMENT_REVERSAL_GATED";

    /// <summary>
    /// T172g — the transaction carries no item trace (listed before T172g, or
    /// an item type without a certificate). Owner decision S2 closes listing
    /// to such items; this is the defence for rows that predate it.
    /// </summary>
    public const string UntraceableItem = "SETTLEMENT_UNTRACEABLE_ITEM";

    /// <summary>
    /// T172g — the item's trace was already in the buyer's partner inventory
    /// at the confirm-ready baseline, so "still with the buyer" cannot be told
    /// from "was always there" (kabul kriteri 4).
    /// </summary>
    public const string TraceAlreadyHeld = "SETTLEMENT_TRACE_ALREADY_HELD";

    /// <summary>T172g — more than one asset in the buyer's partner inventory carries the trace.</summary>
    public const string TraceAmbiguous = "SETTLEMENT_TRACE_AMBIGUOUS";

    /// <summary>
    /// T172g — the settlement is still not verified
    /// <c>settlement.protection_overdue_hours</c> after the window opened,
    /// whatever it was waiting for: the item still in the buyer's
    /// "Trade-protected Items" context (protection lasted longer than Steam's
    /// 7 days + day rounding), the second context-2 sighting, or anomalous and
    /// clean reads alternating (validation round 2, S1). The event's detail
    /// names which.
    /// </summary>
    public const string ProtectionOverdue = "SETTLEMENT_PROTECTION_OVERDUE";

    /// <summary>
    /// T172g plan K5 — not a settlement finding: the delivery deadline passed,
    /// the item left the seller and the buyer side stayed unreadable past the
    /// unreadable threshold. Carried on the event only (admin alert); never
    /// written to <c>SettlementEscalationReason</c>.
    /// </summary>
    public const string DeliveryBuyerUnreadable = "DELIVERY_BUYER_UNREADABLE";

    /// <summary>
    /// T228 — the seller's counterpart of <see cref="DeliveryBuyerUnreadable"/>:
    /// the delivery deadline passed and the seller's inventory stayed unreadable
    /// past the same threshold, so nobody can say whether the item was sent.
    /// </summary>
    public const string DeliverySellerUnreadable = "DELIVERY_SELLER_UNREADABLE";

    /// <summary>
    /// True for the delivery-phase alerts that share the event but are not
    /// settlement escalations.
    /// </summary>
    public static bool IsDeliveryAlert(string? reason) =>
        reason is DeliveryBuyerUnreadable or DeliverySellerUnreadable;

    /// <summary>
    /// True for the reasons raised by a round that watched the item leave the
    /// buyer. Those escalations stick: <c>ClearForPayout</c> refuses to stamp a
    /// clearance over them, so the money stays parked until a human decides.
    /// </summary>
    /// <remarks>
    /// T172g adds <see cref="TraceAmbiguous"/>: two assets with the item's
    /// trace means the trace no longer identifies one item, and a later round
    /// that sees only one of them must not clear the money on its own.
    /// </remarks>
    public static bool ObservedDeparture(string? reason) =>
        reason is AmbiguousDeparture or ReversalGated or TraceAmbiguous;

    /// <summary>
    /// How strong a finding the code represents. The persisted reason may only
    /// ever be RAISED, never lowered: a later round writes its own code only
    /// when this rank is strictly greater than the recorded one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Keying the payout stickiness on the recorded VALUE (see
    /// <see cref="ObservedDeparture(string?)"/>) is only half a rule — the arm
    /// that WRITES the value has to police the direction too, or the rule
    /// unwrites itself. A single later <c>Inconclusive</c> round past the
    /// unreadable threshold used to overwrite
    /// <see cref="ReversalGated"/> with <see cref="Unreadable"/>, after which
    /// the next "item is there" reading cleared the clearance and released the
    /// money over an open <c>ADMIN_ESCALATION</c>, with no second notification
    /// (validator finding B4).
    /// </para>
    /// <para>
    /// The two observing codes are also ranked against EACH OTHER, not just
    /// against the non-observing ones. Money is parked either way, but
    /// DEPLOY_RUNBOOK §I.3 decides whether to open the auto-refund gate by
    /// counting <see cref="ReversalGated"/> rows: if a seller trades the
    /// returned item onward, the next round reads
    /// <see cref="AmbiguousDeparture"/>, and a downgrade there would erase the
    /// very evidence the gate decision is made from — as well as the reason
    /// AD32's audit row records at the moment an admin closes the case.
    /// </para>
    /// <para>
    /// Unknown or absent codes rank below every known one (-1), so a row that
    /// somehow carries no reason still accepts the first real one.
    /// <c>SettlementReviewReasonsTests</c> asserts every constant declared here
    /// is ranked, so adding a code without ranking it fails the build's tests
    /// rather than silently becoming unwritable.
    /// </para>
    /// </remarks>
    public static int Strength(string? reason) => reason switch
    {
        ReversalGated => 2,
        AmbiguousDeparture => 1,
        // T172g — sticky like a departure (ObservedDeparture), so ranked with it.
        TraceAmbiguous => 1,
        Unreadable => 0,
        NoDeliveryReference => 0,
        UntraceableItem => 0,
        TraceAlreadyHeld => 0,
        ProtectionOverdue => 0,
        DeliveryBuyerUnreadable => 0,
        DeliverySellerUnreadable => 0,
        _ => -1,
    };
}
