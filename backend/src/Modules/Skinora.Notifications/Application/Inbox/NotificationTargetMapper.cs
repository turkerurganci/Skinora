using Skinora.Shared.Enums;

namespace Skinora.Notifications.Application.Inbox;

/// <summary>
/// Derives the <c>targetType</c> + <c>targetId</c> pair returned by 07 §8.1.
/// The spec table maps each <see cref="NotificationType"/> to either
/// <c>"transaction"</c>, <c>"flag"</c> or <c>null</c>; user-facing types in
/// the MVP all carry a Transaction reference, so the storage column
/// <see cref="Domain.Entities.Notification.TransactionId"/> covers them.
/// Admin-only types (<c>ADMIN_FLAG_ALERT</c> vb.)
/// only show up on admin inboxes — <c>ADMIN_FLAG_ALERT</c> resolves to its
/// dedicated <see cref="Domain.Entities.Notification.FlagId"/> column (WP8).
/// </summary>
public static class NotificationTargetMapper
{
    public static (string? TargetType, Guid? TargetId) Resolve(
        NotificationType type,
        Guid? transactionId,
        Guid? flagId = null,
        Guid? marketplaceOrderId = null) => type switch
        {
            // Admin-only — platform health outage is a platform-wide alert (WP16).
            NotificationType.ADMIN_PLATFORM_OUTAGE => (null, null),

            // Admin-only — reconciliation mismatch is per network, not per
            // transaction (T165).
            NotificationType.ADMIN_RECONCILIATION_MISMATCH => (null, null),

            // Admin-only — flag queue link, keyed by the dedicated FlagId
            // column (WP8 replaced the earlier TransactionId reinterpretation).
            NotificationType.ADMIN_FLAG_ALERT => flagId is null ? (null, null) : ("flag", flagId),

            // T183 — marketplace (07 §13.9 N1). The order types open one order (S29).
            NotificationType.MARKET_ORDER_RECEIVED
                or NotificationType.MARKET_ORDER_APPROVAL_REMINDER
                or NotificationType.MARKET_ORDER_APPROVED
                or NotificationType.MARKET_ORDER_CLOSED
                or NotificationType.MARKET_PAYOUT_QUEUED =>
                marketplaceOrderId is null ? (null, null) : ("market-order", marketplaceOrderId),

            // T183 — the remaining marketplace types open a page, not a record:
            // the target type alone is the address and the id stays null.
            NotificationType.MARKET_LISTING_EXPIRING
                or NotificationType.MARKET_LISTING_IN_REVIEW
                or NotificationType.MARKET_LISTING_APPROVED
                or NotificationType.MARKET_LISTING_REJECTED
                or NotificationType.MARKET_LISTING_REMOVED => ("market-listing", null),

            NotificationType.MARKET_LISTINGS_HIDDEN
                or NotificationType.MARKET_SELLER_REVIEW_APPROVED
                or NotificationType.MARKET_SELLER_REVIEW_REJECTED => ("market-selling", null),

            NotificationType.ADMIN_MARKET_REVIEW_PENDING
                or NotificationType.ADMIN_MARKET_CAPACITY_ALERT => ("market-admin", null),

            // Every other type targets a Transaction when one is attached.
            _ => transactionId is null ? (null, null) : ("transaction", transactionId),
        };
}
