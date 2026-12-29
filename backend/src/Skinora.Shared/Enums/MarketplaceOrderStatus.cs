namespace Skinora.Shared.Enums;

/// <summary>T182 — the state of an order up to the seller's approval (06 §2.37, 05 §12.3.2).</summary>
public enum MarketplaceOrderStatus
{
    /// <summary>Waiting for the seller; no transaction, no money asked.</summary>
    AWAITING_SELLER,

    /// <summary>Approved: from here on only <c>Transaction.Status</c> counts.</summary>
    CONVERTED,

    /// <summary>Closed before the approval; the reason is in <c>CloseReason</c>.</summary>
    CLOSED,
}
