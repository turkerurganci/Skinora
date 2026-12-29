using Skinora.Shared.Domain;
using Skinora.Shared.Enums;

namespace Skinora.Marketplace.Domain.Entities;

/// <summary>T182 — an item for sale on the marketplace (06 §3.32).</summary>
public class MarketplaceListing : BaseEntity, IAuditableEntity
{
    public MarketplaceListing()
    {
        // Public id: EF's own generator would make it sequential.
        Id = Guid.NewGuid();
    }

    public Guid SellerId { get; set; }
    public Guid ProductId { get; set; }
    public MarketplaceListingStatus Status { get; set; }

    // --- Closing ---
    public MarketplaceListingCloseReason? CloseReason { get; set; }

    /// <summary>An admin's decision made while an order runs; applied when it ends.</summary>
    public MarketplaceListingCloseReason? PendingCloseReason { get; set; }
    public DateTime? ClosedAt { get; set; }
    public Guid? ClosedByAdminId { get; set; }

    /// <summary>The admin's reason; the seller sees it.</summary>
    public string? CloseNote { get; set; }

    /// <summary>The seller's price (USDT).</summary>
    public decimal Price { get; set; }
    public DateTime? PublishedAt { get; set; }

    /// <summary>NULL while under review.</summary>
    public DateTime? ExpiresAt { get; set; }
    public DateTime? ExpiryNoticeSentAt { get; set; }

    /// <summary>The running order. No FK: the order already points at the listing.</summary>
    public Guid? ActiveOrderId { get; set; }

    // --- The item. AssetId and Certificate never leave the server. ---
    public string ItemAssetId { get; set; } = string.Empty;
    public string ItemClassId { get; set; } = string.Empty;
    public string? ItemInstanceId { get; set; }
    public string ItemCertificate { get; set; } = string.Empty;

    /// <summary>Survives a trade, unlike the asset id: "removed before" is looked up by it.</summary>
    public string ItemTraceKey { get; set; } = string.Empty;
    public decimal WearValue { get; set; }
    public int PaintSeed { get; set; }
    public string? PhaseName { get; set; }

    /// <summary>JSON list of name and wear.</summary>
    public string? Stickers { get; set; }

    // --- Price review ---

    /// <summary>The price that passed the deviation check; differs from <see cref="Price"/> = check pending.</summary>
    public decimal? PriceCheckedPrice { get; set; }

    /// <summary>The price an admin approved.</summary>
    public decimal? ApprovedPriceCeiling { get; set; }

    /// <summary>Approved reasons, not asked again at or below the approved price (except <c>PRICE_BELOW</c>).</summary>
    public MarketplaceReviewReason ApprovedReasons { get; set; }

    /// <summary>The networks the listing accepts.</summary>
    public ICollection<MarketplaceListingNetwork> Networks { get; set; } = new List<MarketplaceListingNetwork>();
}
