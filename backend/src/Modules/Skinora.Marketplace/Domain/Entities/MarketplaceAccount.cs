using Skinora.Shared.Domain;
using Skinora.Shared.Enums;

namespace Skinora.Marketplace.Domain.Entities;

/// <summary>T182 — a user's marketplace state (06 §3.30). One row per user, opened with the user.</summary>
/// <remarks>
/// The row is the lock both channels share (05 §12.5), so it has no
/// <c>RowVersion</c>: a version check would fail P2P requests for no reason.
/// Having a row does not make someone a seller.
/// </remarks>
public class MarketplaceAccount : IAuditableEntity
{
    public Guid UserId { get; set; }

    /// <summary>The seller's public id. Random; never derived from the user or the Steam id.</summary>
    public Guid PublicId { get; set; } = Guid.NewGuid();

    /// <summary>When the lock was last taken (diagnostics only).</summary>
    public DateTime? LockedAt { get; set; }

    /// <summary>The seller's own "I am selling" switch.</summary>
    public bool IsSelling { get; set; } = true;

    /// <summary>Set = hidden because the seller did not answer an order.</summary>
    public DateTime? NoResponseSince { get; set; }

    /// <summary>The unanswered period, counted once (<see cref="MarketplaceSellerFault.PeriodId"/>).</summary>
    public Guid? NoResponsePeriodId { get; set; }

    /// <summary>Set = hidden because the inventory is private.</summary>
    public DateTime? InventoryPrivateSince { get; set; }
    public Guid? InventoryPrivatePeriodId { get; set; }

    public DateTime? SalesBannedUntil { get; set; }

    /// <summary>Only faults after this moment count towards the next ban.</summary>
    public DateTime? SalesFaultsCountedFrom { get; set; }

    /// <summary>Marketplace purchases only; private sale is not affected.</summary>
    public DateTime? BuyerBannedUntil { get; set; }

    /// <summary>Set = the seller review is running or was not approved; listings are hidden.</summary>
    public Guid? ActiveSellerReviewId { get; set; }
    public DateTime? VolumeRuleExemptUntil { get; set; }

    /// <summary>Last known result; the list uses it, an order checks afresh (02 §24.2).</summary>
    public TradeEligibilitySnapshot TradeEligibility { get; set; }
    public DateTime? TradeEligibilityCheckedAt { get; set; }

    /// <summary>The background scan's order: oldest first, never read before that.</summary>
    public DateTime? InventoryReadAt { get; set; }

    // --- Measures over the last 90 days; NULL below three samples ---
    public int ApprovalSampleCount { get; set; }
    public int? AverageApprovalSeconds { get; set; }
    public int DeliverySampleCount { get; set; }
    public decimal? DeliveryRate { get; set; }

    /// <summary>Completed sales <b>as the seller</b> on both channels; purchases are not counted.</summary>
    public int CompletedSaleCount { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
