namespace Skinora.Shared.Enums;

/// <summary>T182 — the events the sales ban counts (06 §2.41).</summary>
public enum MarketplaceSellerFaultKind
{
    ORDER_REJECTED,
    SELLER_SIDE_BLOCK,
    INVENTORY_PRIVATE,
    CANCELLED_BEFORE_PAYMENT,
    NO_RESPONSE,
}
