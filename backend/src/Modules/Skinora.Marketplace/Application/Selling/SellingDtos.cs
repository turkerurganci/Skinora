using Skinora.Marketplace.Application.Listings;

namespace Skinora.Marketplace.Application.Selling;

// T190 — requests and answers of MK6, MK7, MK8 and MK12 (07 §13.5). These go to the
// seller about the seller's own items, so assetId and steamPrice are fields here and
// nowhere else. Never reuse one of them in an answer for somebody else.

/// <summary>07 codes that only the marketplace has.</summary>
public static class SellingCodes
{
    public const string Closed = "MARKETPLACE_CLOSED";
    public const string Busy = "MARKET_BUSY";
    public const string ReadLimit = "RATE_LIMIT_EXCEEDED";
    public const string NetworkNotSellable = "NETWORK_NOT_SELLABLE";
    public const string SalesBanned = "MARKET_SALES_BANNED";
    public const string UnderReview = "SELLER_UNDER_REVIEW";
    public const string ReviewRejected = "SELLER_REVIEW_REJECTED";
    public const string ListingLimitReached = "LISTING_LIMIT_REACHED";
    public const string Congested = "MARKET_CONGESTED";

    public const string ListingNotFound = "LISTING_NOT_FOUND";
    public const string ListingHasOrder = "LISTING_HAS_ORDER";

    // Reasons of a single row.
    public const string ListingClosed = "LISTING_CLOSED";
    public const string InPrivateSale = "ITEM_IN_PRIVATE_SALE";
    public const string DuplicateItem = "DUPLICATE_ITEM";
    public const string NotReopenable = "LISTING_NOT_REOPENABLE";
    public const string NotFound = "NOT_FOUND";
    public const string UnexpectedError = "UNEXPECTED_ERROR";
}

/// <summary>An answer, or the reason the whole request was refused.</summary>
/// <param name="AccountGone">The signed-in account is closed or deleted.</param>
public sealed record SellingAnswer<T>(T? Value, SellerBlocker? Refusal, int RetryAfterSeconds = 0, bool AccountGone = false)
    where T : class
{
    public static SellingAnswer<T> Of(T value) => new(value, null);

    public static SellingAnswer<T> Refused(SellerBlocker reason, int retryAfterSeconds = 0) =>
        new(null, reason, retryAfterSeconds);

    public static SellingAnswer<T> Refused(string code, object? details = null) => new(null, new SellerBlocker(code, details));

    public static readonly SellingAnswer<T> Gone = new(null, null, AccountGone: true);
}

/// <summary>MK6.</summary>
/// <param name="InventoryComplete">False when Steam sent fewer items than it states: an item may be missing here.</param>
public sealed record SellInventoryDto(
    IReadOnlyList<SellerBlockerDto> Blockers,
    IReadOnlyList<SellNetworkDto> Networks,
    int RemainingListingSlots,
    bool InventoryComplete,
    IReadOnlyList<SellItemDto> Items);

public sealed record SellerBlockerDto(string Code, object? Details);

public sealed record SellNetworkDto(
    string Network,
    bool AcceptsNewOrders,
    string? PayoutAddress,
    DateTime? CooldownEndsAt,
    int? NewAddressCooldownHours,
    string MinPrice);

/// <param name="ItemSlug">Null while nobody has offered this product here.</param>
/// <param name="Phase">Always null, as <paramref name="Stickers"/> is always empty: the Steam service does not read them yet.</param>
public sealed record SellItemDto(
    string AssetId,
    string? ItemSlug,
    string Name,
    string? Exterior,
    string? ImageUrl,
    decimal? Wear,
    int? PaintSeed,
    string? Phase,
    IReadOnlyList<MarketStickerDto> Stickers,
    string? UnsellableReason,
    Guid? ListingId);

/// <summary>MK7. One of the two lists.</summary>
public sealed record PriceHintsRequest(IReadOnlyList<string?>? AssetIds, IReadOnlyList<Guid>? ListingIds);

public sealed record PriceHintsDto(IReadOnlyList<PriceHintDto> Items);

public sealed record PriceHintDto(
    string? AssetId, Guid? ListingId, string? CheapestPrice, string? SteamPrice, string SteamPriceStatus);

/// <summary>MK8.</summary>
public sealed record PublishRequest(IReadOnlyList<string?>? Networks, IReadOnlyList<PublishItemRequest?>? Items);

public sealed record PublishItemRequest(string? AssetId, string? Price);

public sealed record PublishResultDto(IReadOnlyList<PublishRowDto> Results);

/// <param name="ListingId">The new listing, or with <c>ITEM_ALREADY_LISTED</c> the one that is open.</param>
public sealed record PublishRowDto(
    string AssetId,
    string Outcome,
    Guid? ListingId,
    IReadOnlyList<string> HiddenReasons,
    IReadOnlyList<string> ReviewReasons,
    string? Reason);

/// <summary>MK12.</summary>
public sealed record ReopenRequest(IReadOnlyList<Guid>? ListingIds);

public sealed record ReopenResultDto(IReadOnlyList<ReopenRowDto> Results);

public sealed record ReopenRowDto(
    Guid ListingId,
    string Outcome,
    IReadOnlyList<string> HiddenReasons,
    IReadOnlyList<string> ReviewReasons,
    string? Reason);
