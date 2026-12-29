using Skinora.Shared.Domain;
using Skinora.Shared.Enums;

namespace Skinora.Marketplace.Domain.Entities;

/// <summary>T182 — items sharing one Steam market name, with the marketplace's Steam price (06 §3.31).</summary>
public class MarketplaceProduct : BaseEntity, IAuditableEntity
{
    /// <summary>Steam market name.</summary>
    public string MarketHashName { get; set; } = string.Empty;

    /// <summary>Url part.</summary>
    public string Slug { get; set; } = string.Empty;

    public MarketplaceProductCategory Category { get; set; }

    /// <summary>Steam's English weapon name. Not a closed list.</summary>
    public string? Weapon { get; set; }

    /// <summary>NULL for items without wear.</summary>
    public MarketplaceItemExterior? Exterior { get; set; }
    public bool IsStatTrak { get; set; }
    public bool IsSouvenir { get; set; }
    public string? Rarity { get; set; }
    public string? IconUrl { get; set; }

    /// <summary>The marketplace's own price; <c>ItemPriceCache</c> is not used (05 §12.2).</summary>
    public decimal? SteamPrice { get; set; }

    /// <summary>Last successful read.</summary>
    public DateTime? SteamPriceFetchedAt { get; set; }

    /// <summary>Last attempt, successful or not.</summary>
    public DateTime? SteamPriceAttemptedAt { get; set; }
}
