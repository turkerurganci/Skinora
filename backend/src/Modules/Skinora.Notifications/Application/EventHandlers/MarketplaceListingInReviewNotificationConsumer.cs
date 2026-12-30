using Microsoft.Extensions.Logging;
using Skinora.Notifications.Application.Notifications;
using Skinora.Notifications.Application.Templates;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Outbox;

namespace Skinora.Notifications.Application.EventHandlers;

/// <summary>
/// T183 — tells the seller a listing waits for review. Only the price and
/// earlier-removal reasons are named; for the rest the seller reads that staff will
/// look at it (03 §13.17). A seller review is announced by
/// <see cref="MarketplaceListingsHiddenNotificationConsumer"/>.
/// </summary>
public sealed class MarketplaceListingInReviewNotificationConsumer
    : NotificationConsumerBase<MarketplaceReviewOpenedEvent>
{
    public MarketplaceListingInReviewNotificationConsumer(
        INotificationDispatcher dispatcher,
        IProcessedEventStore processedEventStore,
        ILogger<MarketplaceListingInReviewNotificationConsumer> logger)
        : base(dispatcher, processedEventStore, logger)
    {
    }

    protected override string ConsumerName => "notifications.market-listing-in-review";

    protected override Task<IReadOnlyCollection<NotificationRequest>> BuildRequestsAsync(
        MarketplaceReviewOpenedEvent domainEvent,
        CancellationToken cancellationToken)
    {
        if (domainEvent.ListingId is null)
            return Task.FromResult<IReadOnlyCollection<NotificationRequest>>([]);

        var reasons = new List<NotificationPhrase>();
        if (domainEvent.Reasons.HasFlag(MarketplaceReviewReason.PRICE_ABOVE))
            reasons.Add(new NotificationPhrase("ListingInReview_PriceAbove"));
        if (domainEvent.Reasons.HasFlag(MarketplaceReviewReason.PRICE_BELOW))
            reasons.Add(new NotificationPhrase("ListingInReview_PriceBelow"));
        if (domainEvent.Reasons.HasFlag(MarketplaceReviewReason.PREVIOUSLY_REMOVED))
            reasons.Add(new NotificationPhrase("ListingInReview_PreviouslyRemoved"));
        reasons.Add(new NotificationPhrase("ListingInReview_StaffWillLook"));

        return Task.FromResult<IReadOnlyCollection<NotificationRequest>>(
        [
            new NotificationRequest
            {
                UserId = domainEvent.SellerId,
                Type = NotificationType.MARKET_LISTING_IN_REVIEW,
                Parameters = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["ItemName"] = domainEvent.ItemName ?? string.Empty,
                },
                Phrases = new Dictionary<string, IReadOnlyList<NotificationPhrase>>(StringComparer.Ordinal)
                {
                    ["Reason"] = reasons,
                },
            },
        ]);
    }
}
