using Skinora.Shared.Enums;

namespace Skinora.Marketplace.Application.Administration;

// T192 — requests and answers of AD53–AD59 (07 §13.8). They go to admins only, so they
// name the seller with SteamID and raw Steam name. Never reuse one of them elsewhere.

/// <summary>07 §13.8 codes.</summary>
public static class MarketAdminCodes
{
    public const string ValidationError = "VALIDATION_ERROR";
    public const string AccountSuspended = "ACCOUNT_SUSPENDED";
    public const string ReviewNotFound = "REVIEW_NOT_FOUND";
    public const string ReviewNotPending = "REVIEW_NOT_PENDING";
    public const string ReviewPriceChanged = "REVIEW_PRICE_CHANGED";
    public const string ListingNotFound = "LISTING_NOT_FOUND";
    public const string ListingAlreadyClosed = "LISTING_ALREADY_CLOSED";
    public const string Busy = "MARKET_BUSY";
}

/// <summary>Who decides.</summary>
public sealed record MarketAdmin(Guid Id, string? IpAddress);

/// <summary>An answer, or why there is none.</summary>
public sealed record AdminAnswer<T>(
    T? Value, string? Refusal = null, object? Details = null, int RetryAfterSeconds = 0)
    where T : class
{
    public static AdminAnswer<T> Of(T value) => new(value);

    public static AdminAnswer<T> Refused(string code, object? details = null, int retryAfterSeconds = 0) =>
        new(null, code, details, retryAfterSeconds);
}

// ---------------- decisions ----------------

/// <summary>AD55.</summary>
/// <param name="ExpectedPrice">The price the admin was looking at.</param>
public sealed record ApproveListingReviewRequest(string? ExpectedPrice, string? Note);

/// <summary>AD56 and AD59.</summary>
public sealed record StaffNoteRequest(string? Note);

/// <summary>AD57.</summary>
/// <param name="Decision"><c>APPROVE</c> or <c>REJECT</c>.</param>
public sealed record DecideSellerReviewRequest(string? Decision, string? Note);

/// <summary>AD55 and AD56: the decision in force, also when it was made before.</summary>
/// <param name="ListingStatus"><c>RESERVED</c> while the listing's order goes on.</param>
public sealed record ListingReviewDecisionDto(
    Guid ReviewId,
    string Status,
    DateTime? DecidedAt,
    Guid? DecidedByAdminId,
    string? Note,
    Guid ListingId,
    string ListingStatus,
    Guid? ActiveOrderId);

/// <summary>AD57.</summary>
public sealed record SellerReviewDecisionDto(
    Guid ReviewId, string Status, DateTime? DecidedAt, Guid? DecidedByAdminId, string? Note);

/// <summary>AD59.</summary>
public sealed record RemovedListingDto(string Status, Guid? ActiveOrderId);

// ---------------- lists ----------------

public sealed record AdminSellerDto(Guid UserId, string SteamId, string DisplayName, string? AvatarUrl);

public sealed record AdminReviewedListingDto(
    Guid ListingId, string ItemName, string? ImageUrl, decimal Wear, string Status, Guid? ActiveOrderId);

/// <summary>AD53.</summary>
/// <param name="Price">The price under review.</param>
/// <param name="SteamPrice">Steam's price when the review opened; null when it was not known.</param>
/// <param name="DeviationRatio">0.25 = a quarter above Steam's price, -0.25 = a quarter below.</param>
/// <param name="WaitingSeconds">Until now, or until the decision.</param>
public sealed record AdminListingReviewDto(
    Guid ReviewId,
    string Status,
    AdminReviewedListingDto Listing,
    AdminSellerDto Seller,
    string Price,
    string? SteamPrice,
    decimal? DeviationRatio,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<AdminPreviousRemovalDto> PreviousRemovals,
    long WaitingSeconds,
    DateTime? DecidedAt,
    string? Note);

/// <summary>An earlier listing of the same item that an admin took down.</summary>
public sealed record AdminPreviousRemovalDto(
    Guid ListingId, string? Note, DateTime? RemovedAt, Guid? AdminId, string? AdminName);

/// <summary>AD54. The counts and amounts are those of the time the review opened.</summary>
/// <param name="ThresholdCount">Today's setting, like <paramref name="ThresholdAmount"/>.</param>
public sealed record AdminSellerReviewDto(
    Guid ReviewId,
    string Status,
    AdminSellerDto Seller,
    int P2pOrderCount,
    string P2pAmount,
    int MarketOrderCount,
    string MarketAmount,
    int ThresholdCount,
    string ThresholdAmount,
    int HiddenListingCount,
    int ClosedOrderCount,
    DateTime OpenedAt,
    DateTime? DecidedAt,
    string? Note);

/// <summary>AD58 as it arrives.</summary>
public sealed record AdminListingsRequest
{
    public string? Q { get; init; }
    public string? Status { get; init; }
    public string? Network { get; init; }
    public string? Page { get; init; }
    public string? PageSize { get; init; }
}

/// <summary>AD58.</summary>
/// <param name="HiddenReasons">Why a listing for sale is not seen (07 §13.6); empty in every other state.</param>
/// <param name="PendingCloseReason">Set when an admin has decided and the listing closes with its order.</param>
public sealed record AdminListingDto(
    Guid ListingId,
    string ItemName,
    string? ImageUrl,
    decimal Wear,
    AdminSellerDto Seller,
    string Price,
    IReadOnlyList<string> Networks,
    string Status,
    string? CloseReason,
    string? PendingCloseReason,
    IReadOnlyList<string> HiddenReasons,
    DateTime? PublishedAt,
    DateTime? ExpiresAt,
    Guid? ActiveOrderId);

/// <summary>Enum names from a request: by name only, a number is not a name.</summary>
internal static class EnumName
{
    public static bool TryRead<TEnum>(string? text, out TEnum value) where TEnum : struct, Enum
    {
        value = default;
        if (text is null || !Enum.GetNames<TEnum>().Contains(text, StringComparer.Ordinal)) return false;
        value = Enum.Parse<TEnum>(text);
        return true;
    }

    /// <summary>The names of the set flags.</summary>
    public static IReadOnlyList<string> Of(MarketplaceReviewReason reasons) =>
        Enum.GetValues<MarketplaceReviewReason>().Where(r => reasons.HasFlag(r)).Select(r => r.ToString()).ToList();
}
