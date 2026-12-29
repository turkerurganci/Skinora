using Skinora.Shared.Domain;
using Skinora.Shared.Enums;

namespace Skinora.Marketplace.Domain.Entities;

/// <summary>T182 — an order: the only record until the seller approves, the transaction's marketplace part afterwards (06 §3.33).</summary>
public class MarketplaceOrder : BaseEntity, IAuditableEntity
{
    public MarketplaceOrder()
    {
        // Public id: EF's own generator would make it sequential.
        // The transaction takes the same id on conversion (05 §12.4).
        Id = Guid.NewGuid();
    }

    /// <summary>The short number users see (<c>SK-…</c>). Picked at random, so it gives no totals away.</summary>
    public int Number { get; set; }
    public Guid ListingId { get; set; }
    public Guid SellerId { get; set; }
    public Guid BuyerId { get; set; }
    public string ItemAssetId { get; set; } = string.Empty;

    /// <summary>Made by the buyer's browser; the same request never opens two orders.</summary>
    public Guid ClientRequestId { get; set; }
    public MarketplaceOrderStatus Status { get; set; }

    // --- Closing ---
    public MarketplaceOrderCloseReason? CloseReason { get; set; }

    /// <summary>What the block was (values in 07 §13.7). Not given to the other party.</summary>
    public string? CloseDetail { get; set; }

    /// <summary>The admin's reason; both parties see it.</summary>
    public string? CloseNote { get; set; }

    /// <summary>Admins only.</summary>
    public MarketplaceRestrictedParty? RestrictedParty { get; set; }

    // --- Fixed when the order is placed ---
    public decimal Price { get; set; }
    public decimal CommissionRate { get; set; }
    public decimal CommissionAmount { get; set; }
    public decimal NetworkFeeAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public BlockchainNetwork Network { get; set; }

    /// <summary>Emptied only by the clean-up of 06 §9.11.</summary>
    public string? SellerPayoutAddress { get; set; }

    /// <summary>Emptied only by the clean-up of 06 §9.11.</summary>
    public string? BuyerRefundAddress { get; set; }

    /// <summary>Emptied when the order closes (06 §9.11).</summary>
    public string? BuyerTradeUrl { get; set; }
    public int PaymentTimeoutMinutes { get; set; }
    public int PaymentGraceMinutes { get; set; }
    public int DeliveryTimeoutMinutes { get; set; }

    // --- The seller's approval ---
    public DateTime ApprovalDeadline { get; set; }
    public DateTime? ApprovalReminderSentAt { get; set; }

    /// <summary>Start of the running attempt.</summary>
    public DateTime? ApprovalStartedAt { get; set; }

    /// <summary>NULL = the seller never tried.</summary>
    public DateTime? ApprovalFirstAttemptedAt { get; set; }

    /// <summary>JSON, the last 20 attempts. Admins only.</summary>
    public string? ApprovalAttempts { get; set; }

    // --- Freeze (02 §3.3) ---
    public DateTime? TimeoutFrozenAt { get; set; }
    public TimeoutFreezeReason? TimeoutFreezeReason { get; set; }
    public int? TimeoutRemainingSeconds { get; set; }

    public DateTime? ConvertedAt { get; set; }
    public DateTime? ClosedAt { get; set; }
    public Guid? ClosedByAdminId { get; set; }

    /// <summary>When the seller's payout first had to wait for room (05 §12.10).</summary>
    public DateTime? PayoutQueuedAt { get; set; }
}
