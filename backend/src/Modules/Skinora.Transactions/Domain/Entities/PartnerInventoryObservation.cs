using Skinora.Shared.Domain;

namespace Skinora.Transactions.Domain.Entities;

/// <summary>
/// T172g — one read of a party's trade-offer partner inventory for one
/// transaction (06 §3.5c). Append-only, like <see cref="DeliveryEvidenceCapture"/>.
/// </summary>
/// <remarks>
/// <para>
/// The trace rules are decided round by round from a handful of columns on the
/// transaction (baseline, first sighting, first unprotected sighting). This
/// table keeps every read behind those columns, so three questions stay
/// answerable after the fact: when the item reached the buyer's context 16,
/// when it moved to context 2 (Steam's day-boundary rounding, the 2026-12-12
/// measurement), and how long the seller waited for the payout.
/// </para>
/// <para>
/// Only counts and the matched asset id are stored — never the rest of a
/// third party's inventory (personal data, same rule as the capture table).
/// </para>
/// </remarks>
public class PartnerInventoryObservation : IAppendOnly
{
    public long Id { get; set; }

    public Guid TransactionId { get; set; }

    /// <summary>BASELINE | DELIVERY | SETTLEMENT | SETTLEMENT_SELLER (see <see cref="PartnerInventoryObservationPhase"/>).</summary>
    public string Phase { get; set; } = string.Empty;

    public DateTime ObservedAt { get; set; }

    /// <summary>READ | INVALID_LINK | UNREADABLE.</summary>
    public string Outcome { get; set; } = string.Empty;

    public int? Context16MatchCount { get; set; }

    public int? Context2MatchCount { get; set; }

    public string? MatchedAssetId { get; set; }

    public string TraceKey { get; set; } = string.Empty;

    public string? Detail { get; set; }

    public DateTime CreatedAt { get; set; }
}

/// <summary>Which decision a <see cref="PartnerInventoryObservation"/> fed.</summary>
public static class PartnerInventoryObservationPhase
{
    public const string Baseline = "BASELINE";
    public const string Delivery = "DELIVERY";
    public const string Settlement = "SETTLEMENT";
    public const string SettlementSeller = "SETTLEMENT_SELLER";
}
