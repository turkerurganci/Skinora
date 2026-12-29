namespace Skinora.Shared.Enums;

/// <summary>T182 — why a marketplace listing closed (06 §2.36).</summary>
public enum MarketplaceListingCloseReason
{
    SOLD,
    EXPIRED,
    REVIEW_REJECTED,
    ADMIN_REMOVED,
    SELLER_REMOVED,
    ITEM_NOT_FOUND,
    ITEM_NOT_ELIGIBLE,
    ACCOUNT_CONDITION,
    SELLER_REJECTED_ORDER,
    SELLER_CANCELLED_ORDER,
    SELLER_DID_NOT_DELIVER,
    ORDER_CANCELLED_BY_ADMIN,
    MOVED_TO_PRIVATE_SALE,
    ACCOUNT_DELETED,
}
