using Skinora.Marketplace.Domain.Entities;

namespace Skinora.Marketplace.Application.Pricing;

/// <summary>T188 — how the marketplace reads and ages Steam prices (08 §11.9).</summary>
public static class SteamPriceRules
{
    /// <summary>A price older than this is read again.</summary>
    public static readonly TimeSpan RefreshAfter = TimeSpan.FromHours(24);

    /// <summary>A price older than this is no longer used.</summary>
    public static readonly TimeSpan UsableFor = TimeSpan.FromHours(48);

    public const int RequestsPerMinute = 10;

    /// <summary>
    /// What products nobody is looking at may use of it. The rest waits for a
    /// seller: a price asked for on the screen must not stand behind the backlog.
    /// </summary>
    public const int UnviewedRequestsPerMinute = 7;

    /// <summary>
    /// How long a product whose read brought no price steps aside. Items Steam never
    /// prices (above 1,800 USD) would otherwise use up the rate.
    /// </summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromHours(6);

    /// <summary>The same, while a seller is looking at the product.</summary>
    public static readonly TimeSpan RetryViewedAfter = TimeSpan.FromHours(1);

    /// <summary>
    /// The product's Steam price, or null when there is none young enough. Every
    /// reader (price check, price guide) goes through this, never through
    /// <see cref="MarketplaceProduct.SteamPrice"/> directly.
    /// </summary>
    public static decimal? UsablePrice(MarketplaceProduct product, DateTime nowUtc) =>
        product.SteamPriceFetchedAt is { } fetchedAt && nowUtc - fetchedAt <= UsableFor ? product.SteamPrice : null;
}
