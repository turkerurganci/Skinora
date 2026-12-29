namespace Skinora.Marketplace.Application.Listings;

// T189 — the answers of MK1–MK4 (07 §13.4). They go to visitors who have not
// signed in: SteamID, user id, asset id, certificate, avatar, raw Steam name and
// Steam price are not fields here at all (05 §12.11, 07 §13.3).

/// <summary>MK1 while the marketplace is closed: nothing else is told.</summary>
public sealed record ClosedMarketStatusDto(bool IsOpen = false);

public sealed record MarketStatusDto(
    bool IsOpen,
    bool AcceptsNewOrders,
    IReadOnlyList<MarketNetworkDto> Networks,
    decimal CommissionRate,
    int ApprovalTimeoutMinutes,
    int PaymentTimeoutMinutes,
    int DeliveryTimeoutMinutes,
    int ListingLifetimeDays,
    int SettlementDays,
    string MinPrice,
    string MaxPrice);

public sealed record MarketNetworkDto(string Network, bool AcceptsNewOrders);

/// <summary>MK2.</summary>
public sealed record MarketProductListDto(
    IReadOnlyList<MarketProductCardDto> Items,
    IReadOnlyDictionary<string, int> ExteriorCounts,
    int TotalCount,
    int Page,
    int PageSize);

public sealed record MarketProductCardDto(
    string ItemSlug,
    string Name,
    string? Exterior,
    bool IsStatTrak,
    bool IsSouvenir,
    string? Rarity,
    string? ImageUrl,
    string LowestPrice,
    int SellerCount);

/// <summary>MK3.</summary>
public sealed record MarketProductPageDto(
    MarketProductDto Product,
    MarketCheapestOfferDto? CheapestOffer,
    MarketPageDto<MarketOfferDto> Offers);

public sealed record MarketProductDto(
    string ItemSlug,
    string Name,
    string Category,
    string? Weapon,
    string? Exterior,
    bool IsStatTrak,
    bool IsSouvenir,
    string? Rarity,
    string? ImageUrl,
    int SellerCount,
    decimal? WearMin,
    decimal? WearMax);

public sealed record MarketCheapestOfferDto(
    Guid ListingId,
    string Price,
    string CommissionAmount,
    string Network,
    string NetworkFeeAmount,
    string TotalAmount,
    SellerSummaryDto Seller);

public sealed record MarketOfferDto(
    Guid ListingId,
    string Price,
    SellerSummaryDto Seller,
    decimal Wear,
    int PaintSeed,
    string? Phase,
    IReadOnlyList<MarketStickerDto> Stickers,
    IReadOnlyList<string> SellableNetworks,
    bool IsCheapest,
    bool IsOwn);

public sealed record MarketStickerDto(string Name, decimal? Wear);

/// <summary>MK4.</summary>
public sealed record MarketSellerPageDto(
    SellerSummaryDto Seller,
    string MemberSince,
    IReadOnlyList<string> Labels,
    bool IsOwn,
    MarketPageDto<MarketSellerListingDto> Listings);

public sealed record MarketSellerListingDto(
    Guid ListingId,
    string ItemSlug,
    string Name,
    string? Exterior,
    string? ImageUrl,
    string Price,
    decimal Wear,
    IReadOnlyList<string> SellableNetworks);

/// <summary>What a buyer sees of a seller before the approval (07 §13.4).</summary>
/// <param name="SellerId">The account's random public id.</param>
/// <param name="DisplayName">Filtered (<see cref="SellerDisplayName"/>); null = nothing left of it.</param>
/// <param name="AverageApprovalSeconds">Null below three samples, as is <paramref name="DeliveryRate"/>.</param>
public sealed record SellerSummaryDto(
    Guid SellerId,
    string? DisplayName,
    string? Initial,
    decimal? ReputationScore,
    int CompletedSaleCount,
    int? AverageApprovalSeconds,
    decimal? DeliveryRate);

public sealed record MarketPageDto<T>(IReadOnlyList<T> Items, int TotalCount, int Page, int PageSize);
