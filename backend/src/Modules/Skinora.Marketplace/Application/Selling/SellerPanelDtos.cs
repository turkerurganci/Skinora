namespace Skinora.Marketplace.Application.Selling;

// T191 — requests and answers of MK9–MK11, MK13, MK14, MK17 and MK18 (07 §13.6). They
// go to the seller about the seller's own listings; MK14's assetId is a field here and
// must never be reused in an answer for somebody else.

/// <summary>MK9.</summary>
public sealed record ChangePricesRequest(
    bool? Preview, string? Mode, decimal? Percent, IReadOnlyList<ChangePriceItem?>? Items, bool? SendToReview);

/// <param name="Price">Only with the mode <c>SET</c>.</param>
/// <param name="ExpectedPrice">The price the seller was looking at.</param>
public sealed record ChangePriceItem(Guid? ListingId, string? Price, string? ExpectedPrice);

public sealed record ChangePricesDto(IReadOnlyList<ChangedPriceDto> Results);

/// <param name="OldPrice">Null when there is no such listing.</param>
/// <param name="NewPrice">What the price is, or would be; null when it was not worked out.</param>
public sealed record ChangedPriceDto(Guid ListingId, string Outcome, string? OldPrice, string? NewPrice, string? Reason);

/// <summary>MK10. One of the two.</summary>
public sealed record ExtendRequest(bool? All, IReadOnlyList<Guid>? ListingIds);

/// <param name="ExpiresAt">Null when nothing was extended.</param>
public sealed record ExtendedDto(int ExtendedCount, DateTime? ExpiresAt, IReadOnlyList<NotExtendedDto> Skipped);

public sealed record NotExtendedDto(Guid ListingId, string Reason);

/// <summary>MK11.</summary>
public sealed record RemovedListingDto(string Status, string CloseReason);

/// <summary>One reason that hides all of a seller's listings.</summary>
/// <param name="Until">The end of a sales ban.</param>
/// <param name="Count">Approved orders that are not delivered yet, with <c>ORDER_LIMIT</c>.</param>
/// <param name="Conditions">What is missing, with <c>ACCOUNT_CONDITION</c>.</param>
/// <param name="CanReopen">The seller lifts it with MK18.</param>
public sealed record HiddenReasonDto(
    string Code, DateTime? Until, int? Count, IReadOnlyList<string> Conditions, bool CanReopen);

/// <summary>MK13.</summary>
public sealed record SellerPanelDto(
    bool IsSelling,
    IReadOnlyList<HiddenReasonDto> HiddenReasons,
    IReadOnlyList<PendingOrderDto> PendingOrders,
    string ListedValue,
    string AwaitingSettlementTotal,
    int? AverageApprovalSeconds,
    decimal? ReputationScore,
    bool HasExternalNotificationChannel,
    int ListingCount,
    IReadOnlyList<NetworkListingCountDto> ListingCountByNetwork,
    int OpenOrderCount);

public sealed record PendingOrderDto(Guid OrderId, string Number, string ItemName, int ApprovalRemainingSeconds);

public sealed record NetworkListingCountDto(string Network, int Count);

/// <summary>The query of MK14 as it arrives.</summary>
/// <param name="AssetIds">Separated by commas.</param>
public sealed record SellerListingsRequest(string? State, string? AssetIds, string? Page, string? PageSize);

/// <summary>MK14.</summary>
/// <param name="IsCheapest">Null while the marketplace is closed.</param>
/// <param name="CloseNote">The admin's words, when an admin closed it.</param>
public sealed record SellerListingDto(
    Guid ListingId,
    string AssetId,
    string ItemSlug,
    string Name,
    string? Exterior,
    string? ImageUrl,
    decimal Wear,
    string Status,
    bool? IsCheapest,
    IReadOnlyList<string> HiddenReasons,
    string? CloseReason,
    string? CloseNote,
    bool CanReopen,
    string Price,
    string? CheapestOtherPrice,
    DateTime? ExpiresAt,
    IReadOnlyList<string> Networks,
    Guid? ActiveOrderId);

/// <summary>MK17.</summary>
public sealed record AvailabilityRequest(bool? IsSelling);

public sealed record AvailabilityDto(bool IsSelling, IReadOnlyList<HiddenReasonDto> HiddenReasons);

/// <summary>MK18.</summary>
public sealed record SellingReopenedDto(int VisibleCount, IReadOnlyList<HiddenReasonDto> HiddenReasons);
