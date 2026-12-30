using System.Globalization;
using Microsoft.Extensions.Logging;
using Skinora.Notifications.Application.Notifications;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Outbox;

namespace Skinora.Notifications.Application.EventHandlers;

/// <summary>
/// T183 — tells the seller an order waits for their approval (05 §12.12). Nothing
/// about the buyer is available here: the event does not carry it.
/// </summary>
public sealed class MarketplaceOrderReceivedNotificationConsumer
    : NotificationConsumerBase<MarketplaceOrderCreatedEvent>
{
    public MarketplaceOrderReceivedNotificationConsumer(
        INotificationDispatcher dispatcher,
        IProcessedEventStore processedEventStore,
        ILogger<MarketplaceOrderReceivedNotificationConsumer> logger)
        : base(dispatcher, processedEventStore, logger)
    {
    }

    protected override string ConsumerName => "notifications.market-order-received";

    protected override Task<IReadOnlyCollection<NotificationRequest>> BuildRequestsAsync(
        MarketplaceOrderCreatedEvent domainEvent,
        CancellationToken cancellationToken)
    {
        return Task.FromResult<IReadOnlyCollection<NotificationRequest>>(
        [
            new NotificationRequest
            {
                UserId = domainEvent.SellerId,
                Type = NotificationType.MARKET_ORDER_RECEIVED,
                MarketplaceOrderId = domainEvent.OrderId,
                Parameters = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["ItemName"] = domainEvent.ItemName,
                    ["ApprovalMinutes"] = domainEvent.ApprovalTimeoutMinutes.ToString(CultureInfo.InvariantCulture),
                },
            },
        ]);
    }
}
