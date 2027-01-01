using Skinora.Shared.Enums;
using Skinora.Transactions.Application.Lifecycle;

namespace Skinora.Marketplace.Application.Orders;

/// <summary>
/// T194 — why an order closes before the approval, with what the reason carries
/// (06 §2.38, §9.6). What follows from it is <see cref="OrderClosingRule"/>.
/// </summary>
public sealed record OrderClosing
{
    private OrderClosing(MarketplaceOrderCloseReason reason) => Reason = reason;

    public MarketplaceOrderCloseReason Reason { get; }

    /// <summary>What blocked the approval; a code of the closed list in 07 §13.7. Only its owner reads it.</summary>
    public string? Detail { get; private init; }

    /// <summary>What the admin wrote; both parties read it.</summary>
    public string? Note { get; private init; }

    public Guid? AdminId { get; private init; }

    /// <summary>Admins only: the other party is never told (02 §24.4).</summary>
    public MarketplaceRestrictedParty? RestrictedParty { get; private init; }

    /// <summary>A reason that needs nothing else.</summary>
    public static OrderClosing Because(MarketplaceOrderCloseReason reason) => reason switch
    {
        MarketplaceOrderCloseReason.SELLER_SIDE_BLOCK or MarketplaceOrderCloseReason.SELLER_INVENTORY_PRIVATE
            or MarketplaceOrderCloseReason.BUYER_SIDE_BLOCK or MarketplaceOrderCloseReason.ACCOUNT_RESTRICTED
            or MarketplaceOrderCloseReason.ADMIN_CANCELLED =>
            throw new ArgumentOutOfRangeException(nameof(reason), reason, "This reason says more than its name."),
        _ => new OrderClosing(reason),
    };

    /// <summary>Something of the seller's; a private inventory is a reason of its own.</summary>
    public static OrderClosing BlockedBySeller(string detail) =>
        detail == OrderCloseDetails.InventoryPrivate
            ? new OrderClosing(MarketplaceOrderCloseReason.SELLER_INVENTORY_PRIVATE) { Detail = detail }
            : new OrderClosing(MarketplaceOrderCloseReason.SELLER_SIDE_BLOCK)
            {
                Detail = OrderCloseDetails.OfSeller.Contains(detail) ? detail : throw NotListed(detail),
            };

    public static OrderClosing BlockedByBuyer(string detail) =>
        new(MarketplaceOrderCloseReason.BUYER_SIDE_BLOCK)
        {
            Detail = OrderCloseDetails.OfBuyer.Contains(detail) ? detail : throw NotListed(detail),
        };

    public static OrderClosing Restricted(MarketplaceRestrictedParty party) =>
        new(MarketplaceOrderCloseReason.ACCOUNT_RESTRICTED) { RestrictedParty = party };

    public static OrderClosing CancelledByAdmin(Guid adminId, string note)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(note);
        return new OrderClosing(MarketplaceOrderCloseReason.ADMIN_CANCELLED) { AdminId = adminId, Note = note };
    }

    private static ArgumentOutOfRangeException NotListed(string detail) =>
        new(nameof(detail), detail, "Not in the closed list of 07 §13.7.");
}

/// <summary>The closed list of <c>closing.detail</c> (07 §13.7).</summary>
public static class OrderCloseDetails
{
    public const string ItemNotInInventory = "ITEM_NOT_IN_INVENTORY";
    public const string ItemNotTradeable = "ITEM_NOT_TRADEABLE";
    public const string ItemNotTraceable = "ITEM_NOT_TRACEABLE";
    public const string ItemTraceChanged = "ITEM_TRACE_CHANGED";
    public const string ItemInPrivateSale = "ITEM_IN_PRIVATE_SALE";
    public const string InventoryPrivate = "INVENTORY_PRIVATE";
    public const string BuyerTradeUrlInvalid = "BUYER_TRADE_URL_INVALID";

    private static readonly string[] AccountConditions =
    [
        TransactionErrorCodes.MobileAuthenticatorRequired,
        TransactionErrorCodes.SteamAccountLimited,
        TransactionErrorCodes.SteamAccountTooNew,
    ];

    /// <summary>Those of <c>SELLER_SIDE_BLOCK</c>.</summary>
    public static readonly IReadOnlyList<string> OfSeller =
    [
        ItemNotInInventory, ItemNotTradeable, ItemNotTraceable, ItemTraceChanged, ItemInPrivateSale,
        .. AccountConditions,
    ];

    public static readonly IReadOnlyList<string> OfBuyer = [BuyerTradeUrlInvalid, .. AccountConditions];

    /// <summary>What the seller reads on the listing that closed with the order.</summary>
    internal static MarketplaceListingCloseReason ListingReason(string? detail) => detail switch
    {
        ItemNotInInventory => MarketplaceListingCloseReason.ITEM_NOT_FOUND,
        ItemInPrivateSale => MarketplaceListingCloseReason.MOVED_TO_PRIVATE_SALE,
        ItemNotTradeable or ItemNotTraceable or ItemTraceChanged => MarketplaceListingCloseReason.ITEM_NOT_ELIGIBLE,
        // The inventory's privacy belongs to the account, not to the item.
        _ => MarketplaceListingCloseReason.ACCOUNT_CONDITION,
    };
}

/// <summary>T194 — the table of 05 §12.3.2: what each reason does to the listing and to the counters.</summary>
/// <param name="ListingCloses">Null = the listing returns to sale.</param>
/// <param name="Fault">The event the sales ban counts; null = nothing is held against the seller.</param>
/// <param name="CountsForBuyer">Towards the buyer's daily limit (02 §24.6).</param>
/// <param name="OffersNext">The buyer is told the price of the next offer (07 §13.7).</param>
public sealed record OrderClosingRule(
    MarketplaceListingCloseReason? ListingCloses,
    MarketplaceSellerFaultKind? Fault,
    bool CountsForBuyer,
    bool OffersNext)
{
    private static readonly OrderClosingRule Nobodys = new(null, null, false, OffersNext: true);
    private static readonly OrderClosingRule NobodysAndNoOffer = new(null, null, false, OffersNext: false);
    private static readonly OrderClosingRule Buyers = new(null, null, CountsForBuyer: true, OffersNext: false);

    /// <summary>A reason without a row is an error: its consequences are decided, not guessed.</summary>
    public static OrderClosingRule Of(OrderClosing closing)
    {
        ArgumentNullException.ThrowIfNull(closing);
        return closing.Reason switch
        {
            MarketplaceOrderCloseReason.SELLER_NO_RESPONSE =>
                new(null, MarketplaceSellerFaultKind.NO_RESPONSE, false, true),
            MarketplaceOrderCloseReason.SELLER_REJECTED => new(
                MarketplaceListingCloseReason.SELLER_REJECTED_ORDER, MarketplaceSellerFaultKind.ORDER_REJECTED, false, true),
            MarketplaceOrderCloseReason.SELLER_SIDE_BLOCK => new(
                OrderCloseDetails.ListingReason(closing.Detail), MarketplaceSellerFaultKind.SELLER_SIDE_BLOCK, false, true),
            MarketplaceOrderCloseReason.SELLER_INVENTORY_PRIVATE => new(
                OrderCloseDetails.ListingReason(closing.Detail), MarketplaceSellerFaultKind.INVENTORY_PRIVATE, false, true),
            MarketplaceOrderCloseReason.BUYER_SIDE_BLOCK or MarketplaceOrderCloseReason.BUYER_WITHDREW => Buyers,
            // To a buyer whose own account is restricted there is nothing to offer.
            MarketplaceOrderCloseReason.ACCOUNT_RESTRICTED =>
                closing.RestrictedParty == MarketplaceRestrictedParty.SELLER ? Nobodys : NobodysAndNoOffer,
            MarketplaceOrderCloseReason.STEAM_UNAVAILABLE or MarketplaceOrderCloseReason.SELLER_LIMIT_REACHED
                or MarketplaceOrderCloseReason.SELLER_SALES_BAN
                or MarketplaceOrderCloseReason.SELLER_UNDER_REVIEW => Nobodys,
            MarketplaceOrderCloseReason.MARKETPLACE_CLOSED or MarketplaceOrderCloseReason.ADMIN_CANCELLED =>
                NobodysAndNoOffer,
            _ => throw new ArgumentOutOfRangeException(
                nameof(closing), closing.Reason, "05 §12.3.2 has no row for this reason."),
        };
    }
}
