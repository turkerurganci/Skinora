using System.Globalization;
using Microsoft.Extensions.Logging;
using Skinora.Notifications.Application.Notifications;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Outbox;

namespace Skinora.Notifications.Application.EventHandlers;

/// <summary>
/// T183 — tells the buyer the seller approved and the payment window is open. The
/// transaction exists by now, but the link stays <c>market-order</c>: S29 is the
/// buyer's page before and after approval (07 §13.9 N1).
/// </summary>
public sealed class MarketplaceOrderApprovedNotificationConsumer
    : NotificationConsumerBase<MarketplaceOrderConvertedEvent>
{
    public MarketplaceOrderApprovedNotificationConsumer(
        INotificationDispatcher dispatcher,
        IProcessedEventStore processedEventStore,
        ILogger<MarketplaceOrderApprovedNotificationConsumer> logger)
        : base(dispatcher, processedEventStore, logger)
    {
    }

    protected override string ConsumerName => "notifications.market-order-approved";

    protected override Task<IReadOnlyCollection<NotificationRequest>> BuildRequestsAsync(
        MarketplaceOrderConvertedEvent domainEvent,
        CancellationToken cancellationToken)
    {
        return Task.FromResult<IReadOnlyCollection<NotificationRequest>>(
        [
            new NotificationRequest
            {
                UserId = domainEvent.BuyerId,
                Type = NotificationType.MARKET_ORDER_APPROVED,
                MarketplaceOrderId = domainEvent.OrderId,
                Parameters = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["ItemName"] = domainEvent.ItemName,
                    ["PaymentMinutes"] = domainEvent.PaymentTimeoutMinutes.ToString(CultureInfo.InvariantCulture),
                },
            },
        ]);
    }
}
