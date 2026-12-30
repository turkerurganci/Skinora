using Microsoft.Extensions.Logging;
using Skinora.Notifications.Application.Notifications;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Outbox;

namespace Skinora.Notifications.Application.EventHandlers;

/// <summary>
/// T183 — tells the seller their payout waits for room in the daily limit (03 §13.18).
/// </summary>
public sealed class MarketplacePayoutQueuedNotificationConsumer
    : NotificationConsumerBase<MarketplacePayoutQueuedEvent>
{
    public MarketplacePayoutQueuedNotificationConsumer(
        INotificationDispatcher dispatcher,
        IProcessedEventStore processedEventStore,
        ILogger<MarketplacePayoutQueuedNotificationConsumer> logger)
        : base(dispatcher, processedEventStore, logger)
    {
    }

    protected override string ConsumerName => "notifications.market-payout-queued";

    protected override Task<IReadOnlyCollection<NotificationRequest>> BuildRequestsAsync(
        MarketplacePayoutQueuedEvent domainEvent,
        CancellationToken cancellationToken)
    {
        return Task.FromResult<IReadOnlyCollection<NotificationRequest>>(
        [
            new NotificationRequest
            {
                UserId = domainEvent.SellerId,
                Type = NotificationType.MARKET_PAYOUT_QUEUED,
                MarketplaceOrderId = domainEvent.OrderId,
                Parameters = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["ItemName"] = domainEvent.ItemName,
                },
            },
        ]);
    }
}
