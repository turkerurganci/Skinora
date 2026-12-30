using System.Globalization;
using Microsoft.Extensions.Logging;
using Skinora.Notifications.Application.Notifications;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Outbox;

namespace Skinora.Notifications.Application.EventHandlers;

/// <summary>
/// T183 — tells the seller some listings end soon (03 §13.4).
/// </summary>
public sealed class MarketplaceListingExpiringNotificationConsumer
    : NotificationConsumerBase<MarketplaceListingExpiringEvent>
{
    public MarketplaceListingExpiringNotificationConsumer(
        INotificationDispatcher dispatcher,
        IProcessedEventStore processedEventStore,
        ILogger<MarketplaceListingExpiringNotificationConsumer> logger)
        : base(dispatcher, processedEventStore, logger)
    {
    }

    protected override string ConsumerName => "notifications.market-listing-expiring";

    protected override Task<IReadOnlyCollection<NotificationRequest>> BuildRequestsAsync(
        MarketplaceListingExpiringEvent domainEvent,
        CancellationToken cancellationToken)
    {
        return Task.FromResult<IReadOnlyCollection<NotificationRequest>>(
        [
            new NotificationRequest
            {
                UserId = domainEvent.SellerId,
                Type = NotificationType.MARKET_LISTING_EXPIRING,
                Parameters = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["ListingCount"] = domainEvent.ListingCount.ToString(CultureInfo.InvariantCulture),
                    ["NoticeDays"] = domainEvent.NoticeDays.ToString(CultureInfo.InvariantCulture),
                },
            },
        ]);
    }
}
