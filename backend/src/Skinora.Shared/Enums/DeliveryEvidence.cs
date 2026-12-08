namespace Skinora.Shared.Enums;

/// <summary>
/// Which proofs of delivery have been observed (02 §9.2, 06 §2.24).
/// <para>
/// The platform is not a party to the seller-to-buyer trade, so Steam never
/// tells it "the offer was accepted". Delivery is therefore inferred from two
/// independent sources, and this flag records which ones fired.
/// </para>
/// </summary>
[Flags]
public enum DeliveryEvidence
{
    NONE = 0,

    /// <summary>
    /// The buyer pressed "I received it". Sufficient on its own: the
    /// confirmation is against the buyer's own interest (it releases their
    /// money to the seller), so there is no incentive to claim it falsely.
    /// </summary>
    BUYER_CONFIRMED = 1,

    /// <summary>
    /// The expected (ClassId, InstanceId) count in the buyer's inventory rose
    /// above the baseline captured at SELLER_CONFIRMED. Not sufficient alone —
    /// the buyer may have acquired the same skin elsewhere.
    /// </summary>
    INVENTORY_DELTA = 2,

    /// <summary>
    /// The seller's specific ItemAssetId left their inventory. Not sufficient
    /// alone — the seller may have sent it to a third party.
    /// </summary>
    SELLER_ASSET_GONE = 4,

    /// <summary>
    /// T172g — the item's trace (<c>Skinora.Shared.Steam.ItemTrace</c>) was
    /// seen in the buyer's trade-offer partner inventory (context 16
    /// "Trade-protected Items" or context 2), and it was NOT there at the
    /// confirm-ready baseline. Steam's Trade Protection (July 2025) hides a
    /// received item from the public inventory for 7 days, so
    /// <see cref="INVENTORY_DELTA"/> cannot fire in that window; this flag is
    /// the protected-era counterpart. Not sufficient alone, for the same reason
    /// the delta is not: the seller's half must be gone too.
    /// </summary>
    BUYER_TRACE_SEEN = 8,
}

public static class DeliveryEvidenceExtensions
{
    /// <summary>
    /// Whether the observed evidence is enough to move to ITEM_DELIVERED
    /// (02 §9.2):
    /// <code>
    /// deliver ⟸ BUYER_CONFIRMED
    /// deliver ⟸ SELLER_ASSET_GONE AND INVENTORY_DELTA
    /// </code>
    /// The conjunction is required because either half alone produces a wrong
    /// answer in a realistic case, and both wrong answers move real money.
    /// </summary>
    public static bool IsSufficientForDelivery(this DeliveryEvidence evidence)
    {
        if (evidence.HasFlag(DeliveryEvidence.BUYER_CONFIRMED))
        {
            return true;
        }

        // T172g — the buyer half is either the public class-count delta or the
        // item's own trace in the partner inventory; the seller half stays
        // mandatory either way.
        return evidence.HasFlag(DeliveryEvidence.SELLER_ASSET_GONE)
            && (evidence.HasFlag(DeliveryEvidence.INVENTORY_DELTA)
                || evidence.HasFlag(DeliveryEvidence.BUYER_TRACE_SEEN));
    }

    /// <summary>
    /// T172g — the inventory evidence names THIS item: it left the seller and
    /// its trace reached the buyer. Owner decision 2026-12-08 (modal): this
    /// route releases the transaction to ITEM_DELIVERED without waiting for the
    /// launch gate (DEPLOY_RUNBOOK §H); the class-count route stays behind the
    /// gate. Money still waits for the trace settlement (two context-2
    /// sightings) and the outbound approval gate.
    /// </summary>
    public static bool IsTraceProof(this DeliveryEvidence evidence)
        => evidence.HasFlag(DeliveryEvidence.SELLER_ASSET_GONE)
            && evidence.HasFlag(DeliveryEvidence.BUYER_TRACE_SEEN);

    /// <summary>
    /// The fraud signature: the item left the seller but never reached the
    /// buyer. Means a wrong item was sent, or it went to a third party. Such a
    /// transaction must never be cancelled silently — it is escalated to an
    /// admin instead (02 §10.1, 03 §6.2).
    /// </summary>
    public static bool IsMisdeliverySignature(this DeliveryEvidence evidence)
        => evidence.HasFlag(DeliveryEvidence.SELLER_ASSET_GONE)
            && !evidence.HasFlag(DeliveryEvidence.INVENTORY_DELTA)
            && !evidence.HasFlag(DeliveryEvidence.BUYER_TRACE_SEEN);
}
