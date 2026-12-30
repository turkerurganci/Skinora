namespace Skinora.Shared.Enums;

/// <summary>
/// T183 — the alarms of 05 §12.12 that reach admins as
/// <c>ADMIN_MARKET_CAPACITY_ALERT</c>. Provider quota is not here: it keeps its
/// own Grafana rules (08 §11.7).
/// </summary>
/// <remarks>Travels as an int in outbox payloads: add new values at the end only.</remarks>
public enum MarketplaceCapacityAlertReason
{
    /// <summary>A payout has waited longer than <c>marketplace.payout_wait_alarm_hours</c>.</summary>
    PAYOUT_WAITING_TOO_LONG,

    /// <summary>A refund has waited longer than the same limit.</summary>
    REFUND_WAITING_TOO_LONG,

    /// <summary>The queue limit closed the network to new orders.</summary>
    NETWORK_CLOSED_BY_QUEUE,

    /// <summary>No payout was released for 30 minutes although it should have been.</summary>
    QUEUE_NOT_ADVANCING,

    /// <summary>The highest allowed sale does not fit the daily share or the shared cap.</summary>
    SALE_ABOVE_DAILY_LIMIT_POSSIBLE,

    /// <summary>Payouts waiting for staff approval add up to more than one daily share.</summary>
    APPROVAL_BACKLOG,

    /// <summary>The finality wait after the payment deadline is running long (05 §12.7).</summary>
    FINALITY_WAIT_EXTENDED,

    /// <summary>A confirmed payment has no block time and needs a staff decision (05 §12.7).</summary>
    PAYMENT_TIME_UNKNOWN,

    /// <summary>A detected payment is still not confirmed long after the grace period (05 §12.7).</summary>
    PAYMENT_NOT_CONFIRMED,
}
