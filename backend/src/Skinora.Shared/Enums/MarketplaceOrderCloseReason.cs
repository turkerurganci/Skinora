namespace Skinora.Shared.Enums;

/// <summary>T182 — why an order closed before the approval (06 §2.38); the consequences are in 05 §12.3.2.</summary>
public enum MarketplaceOrderCloseReason
{
    SELLER_NO_RESPONSE,
    SELLER_REJECTED,
    SELLER_SIDE_BLOCK,
    SELLER_INVENTORY_PRIVATE,
    BUYER_SIDE_BLOCK,
    BUYER_WITHDREW,
    ACCOUNT_RESTRICTED,
    STEAM_UNAVAILABLE,
    SELLER_LIMIT_REACHED,
    SELLER_SALES_BAN,
    SELLER_UNDER_REVIEW,
    MARKETPLACE_CLOSED,
    ADMIN_CANCELLED,
}
