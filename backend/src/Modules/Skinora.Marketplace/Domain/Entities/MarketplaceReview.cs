using Skinora.Shared.Domain;
using Skinora.Shared.Enums;

namespace Skinora.Marketplace.Domain.Entities;

/// <summary>T182 — a listing review, or a seller review when <see cref="ListingId"/> is NULL (06 §3.35).</summary>
public class MarketplaceReview : BaseEntity, IAuditableEntity
{
    public Guid SellerId { get; set; }
    public Guid? ListingId { get; set; }
    public MarketplaceReviewReason Reasons { get; set; }
    public MarketplaceReviewStatus Status { get; set; }

    // --- What was seen when it opened ---
    public decimal? PriceAtOpen { get; set; }
    public decimal? SteamPriceAtOpen { get; set; }
    public int? VolumeCountAtOpen { get; set; }
    public decimal? VolumeAmountAtOpen { get; set; }

    // --- Decision ---
    public DateTime? DecidedAt { get; set; }
    public Guid? DecidedByAdminId { get; set; }
    public string? DecisionNote { get; set; }
}
