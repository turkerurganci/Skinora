using Skinora.Marketplace.Application.Listings;
using Skinora.Transactions.Application.Lifecycle;

namespace Skinora.Marketplace.Application.Orders;

// T193 — requests and answers of MK5 and MK19 (07 §13.7). They go to the buyer before the
// seller's approval: no Steam id, trade link, address or asset id is a field here, not even
// the buyer's own (07 §13.3).

/// <summary>07 §13.7 codes that only an order has.</summary>
public static class OrderCodes
{
    public const string TotalChanged = "ORDER_TOTAL_CHANGED";
    public const string ListingTaken = "LISTING_TAKEN";
    public const string ListingNotAvailable = "LISTING_NOT_AVAILABLE";
    public const string ListingNotFound = "LISTING_NOT_FOUND";
    public const string OwnListing = "OWN_LISTING";
    public const string BuyerBanned = "BUYER_MARKET_BANNED";
    public const string OpenOrderLimit = "OPEN_ORDER_LIMIT_REACHED";
    public const string PendingWithSeller = "ORDER_PENDING_WITH_SELLER";
    public const string AttemptLimit = "BUY_ATTEMPT_LIMIT_REACHED";
    public const string TradeUrlMissing = "BUYER_TRADE_URL_MISSING";
    public const string RefundAddressMissing = "BUYER_REFUND_ADDRESS_MISSING";
    public const string RequestIdReused = "REQUEST_ID_REUSED";
    public const string RequestInProgress = "ORDER_REQUEST_IN_PROGRESS";
    public const string OrderNotFound = "ORDER_NOT_FOUND";
    public const string OrderNotOpen = "ORDER_NOT_OPEN";
    public const string NotSeller = "NOT_ORDER_SELLER";
    public const string NotBuyer = "NOT_ORDER_BUYER";

    /// <summary>
    /// The buyer's own account or address is why: a failed attempt (02 §24.6). Everything
    /// else — the listing, a limit, Steam, no place for the reads — is not one.
    /// </summary>
    public static bool IsFailedAttempt(string code) => code is
        TradeUrlMissing or RefundAddressMissing
        or TransactionErrorCodes.MobileAuthenticatorRequired
        or TransactionErrorCodes.AccountFlagged
        or TransactionErrorCodes.SteamAccountLimited
        or TransactionErrorCodes.SteamAccountTooNew
        or TransactionErrorCodes.WalletChangeCooldownActive
        or TransactionErrorCodes.SanctionsMatch
        or TransactionErrorCodes.InvalidWalletAddress
        or TransactionErrorCodes.NetworkMinAmountNotMet;

    /// <summary>The listing is why, so another one may do (07 §13.7 <c>nextOffer</c>).</summary>
    public static bool HasNextOffer(string code) => code is ListingTaken or ListingNotAvailable;
}

/// <param name="Details">Given to the client as it is.</param>
public sealed record OrderRefusal(string Code, object? Details = null, int RetryAfterSeconds = 0);

/// <summary>An answer, or the reason there is none.</summary>
/// <param name="IsNew">False for a request that was sent again: its order is there already.</param>
/// <param name="AccountGone">The signed-in account is closed or deleted.</param>
public sealed record OrderAnswer<T>(T? Value, OrderRefusal? Refusal, bool IsNew = false, bool AccountGone = false)
    where T : class
{
    public static OrderAnswer<T> Of(T value, bool isNew = false) => new(value, null, isNew);

    public static OrderAnswer<T> Refused(OrderRefusal reason) => new(null, reason);

    public static readonly OrderAnswer<T> Gone = new(null, null, AccountGone: true);
}

/// <summary>MK5.</summary>
/// <param name="Blockers">What is known without asking Steam; the order asks everything again.</param>
public sealed record CheckoutDto(
    CheckoutListingDto Listing,
    string Price,
    decimal CommissionRate,
    string CommissionAmount,
    IReadOnlyList<NetworkQuoteDto> NetworkQuotes,
    bool HasTradeUrl,
    int ApprovalTimeoutMinutes,
    int PaymentTimeoutMinutes,
    IReadOnlyList<BuyerBlockerDto> Blockers);

public sealed record CheckoutListingDto(
    Guid ListingId,
    string ItemSlug,
    string Name,
    string? Exterior,
    string? ImageUrl,
    decimal Wear,
    int PaintSeed,
    string? Phase,
    IReadOnlyList<MarketStickerDto> Stickers,
    SellerSummaryDto Seller);

/// <param name="NewAddressCooldownHours">Set when the buyer has a refund address, but on another network: a first one here has to wait.</param>
public sealed record NetworkQuoteDto(
    string Network,
    string NetworkFeeAmount,
    string TotalAmount,
    bool HasRefundAddress,
    DateTime? RefundCooldownEndsAt,
    int? NewAddressCooldownHours);

public sealed record BuyerBlockerDto(string Code, object? Details);

/// <summary>Another listing of the same product. Shown, never ordered on its own.</summary>
public sealed record NextOfferDto(
    Guid ListingId,
    string Price,
    string TotalAmount,
    string PriceDifference,
    decimal Wear,
    SellerSummaryDto Seller);

/// <summary>MK19.</summary>
public sealed record PlaceOrderRequest(
    Guid? ClientRequestId, Guid? ListingId, string? Network, string? ExpectedPrice, string? ExpectedTotal);

/// <summary>MK21.</summary>
/// <param name="Counterparty"><see cref="OrderSellerDto"/> to the buyer, <see cref="OrderBuyerDto"/> to the seller.</param>
/// <param name="SellerReceives">Only to the seller.</param>
/// <param name="Listing">Only to the seller, and only of an order that has ended.</param>
public sealed record MarketOrderDto(
    Guid OrderId,
    string Number,
    string Role,
    string Stage,
    int? RemainingSeconds,
    bool IsFrozen,
    bool IsExtended,
    int ApprovalTimeoutMinutes,
    int PaymentTimeoutMinutes,
    int DeliveryTimeoutMinutes,
    OrderItemDto Item,
    object Counterparty,
    string Price,
    string CommissionAmount,
    string NetworkFeeAmount,
    string TotalAmount,
    string Network,
    string? SellerReceives,
    OrderListingDto? Listing,
    OrderClosingDto? Closing,
    NextOfferDto? NextOffer,
    string? PayoutState,
    string? RefundState,
    IReadOnlyList<object> PaymentNotices,
    int? RemainingWithdrawals,
    IReadOnlyList<string> Actions,
    IReadOnlyList<OrderLogEntryDto> Log,
    DateTime CreatedAt);

public sealed record OrderItemDto(
    string ItemSlug,
    string Name,
    string? Exterior,
    string? ImageUrl,
    decimal Wear,
    int PaintSeed,
    string? Phase,
    IReadOnlyList<MarketStickerDto> Stickers);

/// <param name="SellerId">The account's random public id.</param>
/// <param name="DisplayName">Filtered (<see cref="SellerDisplayName"/>).</param>
public sealed record OrderSellerDto(Guid SellerId, string? DisplayName, string? Initial, decimal? ReputationScore);

/// <summary>⚠ GÜVENLİK — before the approval the seller learns nothing else about the buyer (07 §13.7).</summary>
public sealed record OrderBuyerDto(decimal? ReputationScore);

/// <summary>What became of the seller's listing (07 §13.7).</summary>
/// <param name="HiddenReasons">In the words of 07 §13.6; empty when buyers see it.</param>
public sealed record OrderListingDto(Guid ListingId, string Status, IReadOnlyList<string> HiddenReasons);

/// <summary>MK23, MK24.</summary>
public sealed record OrderStoppedDto(MarketOrderDto Order);

/// <param name="Detail">Only when the block is the reader's own.</param>
public sealed record OrderClosingDto(string Code, string? Detail, string? Note);

public sealed record OrderLogEntryDto(string Code, DateTime At, string? TxHash);
