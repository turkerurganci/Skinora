using Microsoft.Extensions.Logging;
using Skinora.Notifications.Application.Notifications;
using Skinora.Notifications.Application.Templates;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Notifications;
using Skinora.Shared.Outbox;

namespace Skinora.Notifications.Application.EventHandlers;

/// <summary>
/// T183 (⚠ PARA) — tells admins about a marketplace money alarm (05 §12.12). Also a
/// backend money alarm (<see cref="IAdminMoneyAlarmObserver"/>), so it reaches the
/// operator when no admin has a channel connected.
/// </summary>
public sealed class MarketplaceCapacityAlertAdminNotificationConsumer
    : AdminBroadcastNotificationConsumerBase<MarketplaceCapacityAlertEvent>
{
    public MarketplaceCapacityAlertAdminNotificationConsumer(
        INotificationDispatcher dispatcher,
        IProcessedEventStore processedEventStore,
        IAdminRecipientResolver adminRecipients,
        IAdminMoneyAlarmObserver moneyAlarms,
        ILogger<MarketplaceCapacityAlertAdminNotificationConsumer> logger)
        : base(dispatcher, processedEventStore, adminRecipients, moneyAlarms, logger)
    {
    }

    protected override string ConsumerName => "notifications.market-capacity-alert-admin";

    protected override AdminNotificationTemplate BuildAdminTemplate(MarketplaceCapacityAlertEvent domainEvent)
    {
        // An unknown value still has to reach the admin: this is a money alarm.
        var phrases = new List<NotificationPhrase>
        {
            new(Enum.IsDefined(domainEvent.Reason)
                ? $"CapacityAlert_{domainEvent.Reason}"
                : "CapacityAlert_OTHER"),
        };

        if (domainEvent.WaitReason is { } waitReason && Enum.IsDefined(waitReason))
            phrases.Add(new NotificationPhrase($"PayoutWait_{waitReason}"));

        if (domainEvent.TransactionId is { } transactionId)
        {
            phrases.Add(new NotificationPhrase("CapacityAlert_Transaction", new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["TransactionId"] = transactionId.ToString("D"),
            }));
        }

        return new AdminNotificationTemplate(
            Type: NotificationType.ADMIN_MARKET_CAPACITY_ALERT,
            Parameters: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["Network"] = domainEvent.Network.ToString(),
            },
            Phrases: new Dictionary<string, IReadOnlyList<NotificationPhrase>>(StringComparer.Ordinal)
            {
                ["Reason"] = phrases,
            });
    }
}
