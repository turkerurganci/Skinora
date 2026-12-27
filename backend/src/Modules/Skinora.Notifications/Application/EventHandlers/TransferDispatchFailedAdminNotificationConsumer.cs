using Microsoft.Extensions.Logging;
using Skinora.Notifications.Application.Notifications;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Notifications;
using Skinora.Shared.Outbox;

namespace Skinora.Notifications.Application.EventHandlers;

/// <summary>
/// WP8 — translates a <see cref="TransferDispatchFailedEvent"/> (T73 —
/// 08 §3.3 "tüm denemeler başarısızsa admin'e critical alert") into an
/// <see cref="NotificationType.ADMIN_PAYMENT_FAILURE"/> in-app notification for
/// every admin. The outbound transfer (payout / refund / sweep) exhausted its
/// retries and is parked in FAILED awaiting a manual admin retry.
/// T172t (⚠ PARA): when the outcome is unknown the type is
/// <see cref="NotificationType.ADMIN_PAYMENT_OUTCOME_UNKNOWN"/> — the money may
/// have left, and the text says to look at the chain before sending by hand.
/// </summary>
public sealed class TransferDispatchFailedAdminNotificationConsumer
    : AdminBroadcastNotificationConsumerBase<TransferDispatchFailedEvent>
{
    public TransferDispatchFailedAdminNotificationConsumer(
        INotificationDispatcher dispatcher,
        IProcessedEventStore processedEventStore,
        IAdminRecipientResolver adminRecipients,
        IAdminMoneyAlarmObserver moneyAlarms,
        ILogger<TransferDispatchFailedAdminNotificationConsumer> logger)
        // T165 — money alarm (IAdminMoneyAlarmObserver): also reaches the
        // operator's Telegram chat / e-mail through Grafana.
        : base(dispatcher, processedEventStore, adminRecipients, moneyAlarms, logger)
    {
    }

    protected override string ConsumerName => "notifications.transfer-dispatch-failed-admin";

    protected override AdminNotificationTemplate BuildAdminTemplate(TransferDispatchFailedEvent domainEvent) =>
        new(
            Type: domainEvent.OutcomeUnknown
                ? NotificationType.ADMIN_PAYMENT_OUTCOME_UNKNOWN
                : NotificationType.ADMIN_PAYMENT_FAILURE,
            Parameters: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["TransactionId"] = domainEvent.TransactionId.ToString("D"),
                ["ErrorCode"] = $"{domainEvent.Type}:{domainEvent.LastErrorCode ?? "TRANSFER_DISPATCH_FAILED"}",
            },
            TransactionId: domainEvent.TransactionId);
}
