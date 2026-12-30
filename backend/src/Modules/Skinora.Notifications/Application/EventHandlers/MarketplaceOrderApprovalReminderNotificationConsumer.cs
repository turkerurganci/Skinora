using System.Globalization;
using Microsoft.Extensions.Logging;
using Skinora.Notifications.Application.Notifications;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Outbox;

namespace Skinora.Notifications.Application.EventHandlers;

/// <summary>
/// T183 — reminds the seller when half of the approval time is gone (03 §13.6).
/// </summary>
public sealed class MarketplaceOrderApprovalReminderNotificationConsumer
    : NotificationConsumerBase<MarketplaceOrderApprovalReminderEvent>
{
    public MarketplaceOrderApprovalReminderNotificationConsumer(
        INotificationDispatcher dispatcher,
        IProcessedEventStore processedEventStore,
        ILogger<MarketplaceOrderApprovalReminderNotificationConsumer> logger)
        : base(dispatcher, processedEventStore, logger)
    {
    }

    protected override string ConsumerName => "notifications.market-order-approval-reminder";

    protected override Task<IReadOnlyCollection<NotificationRequest>> BuildRequestsAsync(
        MarketplaceOrderApprovalReminderEvent domainEvent,
        CancellationToken cancellationToken)
    {
        return Task.FromResult<IReadOnlyCollection<NotificationRequest>>(
        [
            new NotificationRequest
            {
                UserId = domainEvent.SellerId,
                Type = NotificationType.MARKET_ORDER_APPROVAL_REMINDER,
                MarketplaceOrderId = domainEvent.OrderId,
                Parameters = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["ItemName"] = domainEvent.ItemName,
                    ["RemainingMinutes"] = domainEvent.RemainingMinutes.ToString(CultureInfo.InvariantCulture),
                },
            },
        ]);
    }
}
