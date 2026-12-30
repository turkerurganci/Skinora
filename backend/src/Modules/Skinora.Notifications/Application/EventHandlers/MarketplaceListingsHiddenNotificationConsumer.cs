using System.Globalization;
using Microsoft.Extensions.Logging;
using Skinora.Notifications.Application.Notifications;
using Skinora.Notifications.Application.Templates;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Outbox;

namespace Skinora.Notifications.Application.EventHandlers;

/// <summary>
/// T183 — <c>MARKET_LISTINGS_HIDDEN</c>: the reason, and how the listings return
/// (03 §13.15). A reason outside the closed list gives no notification: network
/// reasons are only shown on the page (02 §24.7).
/// </summary>
public sealed class MarketplaceListingsHiddenNotificationConsumer
    : NotificationConsumerBase<MarketplaceListingsHiddenEvent>
{
    private readonly ILogger _logger;

    public MarketplaceListingsHiddenNotificationConsumer(
        INotificationDispatcher dispatcher,
        IProcessedEventStore processedEventStore,
        ILogger<MarketplaceListingsHiddenNotificationConsumer> logger)
        : base(dispatcher, processedEventStore, logger)
    {
        _logger = logger;
    }

    protected override string ConsumerName => "notifications.market-listings-hidden";

    protected override Task<IReadOnlyCollection<NotificationRequest>> BuildRequestsAsync(
        MarketplaceListingsHiddenEvent domainEvent,
        CancellationToken cancellationToken)
    {
        NotificationPhrase? reason = domainEvent.Reason switch
        {
            MarketplaceListingsHiddenReason.NO_RESPONSE => new("ListingsHidden_NoResponse"),
            MarketplaceListingsHiddenReason.INVENTORY_PRIVATE => new("ListingsHidden_InventoryPrivate"),
            MarketplaceListingsHiddenReason.SALES_BAN when domainEvent.HiddenUntil is { } until =>
                new("ListingsHidden_SalesBanUntil", new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["Until"] = until.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                }),
            MarketplaceListingsHiddenReason.SALES_BAN => new("ListingsHidden_SalesBan"),
            MarketplaceListingsHiddenReason.SELLER_REVIEW => new("ListingsHidden_SellerReview"),
            MarketplaceListingsHiddenReason.ACCOUNT_CONDITION => new("ListingsHidden_AccountCondition"),
            _ => null,
        };

        if (reason is null)
        {
            _logger.LogError(
                "Listings-hidden event {EventId} carries unknown reason {Reason}; no notification.",
                domainEvent.EventId,
                (int)domainEvent.Reason);
            return Task.FromResult<IReadOnlyCollection<NotificationRequest>>([]);
        }

        return Task.FromResult<IReadOnlyCollection<NotificationRequest>>(
        [
            new NotificationRequest
            {
                UserId = domainEvent.SellerId,
                Type = NotificationType.MARKET_LISTINGS_HIDDEN,
                Phrases = new Dictionary<string, IReadOnlyList<NotificationPhrase>>(StringComparer.Ordinal)
                {
                    ["Reason"] = [reason],
                },
            },
        ]);
    }
}
