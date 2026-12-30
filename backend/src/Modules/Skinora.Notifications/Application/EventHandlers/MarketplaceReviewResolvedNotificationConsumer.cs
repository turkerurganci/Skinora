using Microsoft.Extensions.Logging;
using Skinora.Notifications.Application.Notifications;
using Skinora.Notifications.Application.Templates;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Outbox;

namespace Skinora.Notifications.Application.EventHandlers;

/// <summary>
/// T183 — tells the seller the result of a review or that staff removed a listing
/// (03 §13.17). The note is shown for a rejected or removed listing only.
/// </summary>
public sealed class MarketplaceReviewResolvedNotificationConsumer
    : NotificationConsumerBase<MarketplaceReviewResolvedEvent>
{
    private readonly ILogger _logger;

    public MarketplaceReviewResolvedNotificationConsumer(
        INotificationDispatcher dispatcher,
        IProcessedEventStore processedEventStore,
        ILogger<MarketplaceReviewResolvedNotificationConsumer> logger)
        : base(dispatcher, processedEventStore, logger)
    {
        _logger = logger;
    }

    protected override string ConsumerName => "notifications.market-review-resolved";

    protected override Task<IReadOnlyCollection<NotificationRequest>> BuildRequestsAsync(
        MarketplaceReviewResolvedEvent domainEvent,
        CancellationToken cancellationToken)
    {
        NotificationType? type = domainEvent.Outcome switch
        {
            MarketplaceReviewOutcome.LISTING_APPROVED => NotificationType.MARKET_LISTING_APPROVED,
            MarketplaceReviewOutcome.LISTING_REJECTED => NotificationType.MARKET_LISTING_REJECTED,
            MarketplaceReviewOutcome.LISTING_REMOVED => NotificationType.MARKET_LISTING_REMOVED,
            MarketplaceReviewOutcome.SELLER_APPROVED => NotificationType.MARKET_SELLER_REVIEW_APPROVED,
            MarketplaceReviewOutcome.SELLER_REJECTED => NotificationType.MARKET_SELLER_REVIEW_REJECTED,
            _ => null,
        };

        if (type is null)
        {
            _logger.LogError(
                "Review-resolved event {EventId} carries unknown outcome {Outcome}; no notification.",
                domainEvent.EventId,
                (int)domainEvent.Outcome);
            return Task.FromResult<IReadOnlyCollection<NotificationRequest>>([]);
        }

        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        if (domainEvent.ItemName is not null)
            parameters["ItemName"] = domainEvent.ItemName;

        var phrases = new Dictionary<string, IReadOnlyList<NotificationPhrase>>(StringComparer.Ordinal);
        if (domainEvent.Outcome is MarketplaceReviewOutcome.LISTING_REJECTED or MarketplaceReviewOutcome.LISTING_REMOVED)
        {
            phrases["Reason"] =
            [
                string.IsNullOrWhiteSpace(domainEvent.Note)
                    ? new NotificationPhrase("StaffNoteMissing")
                    : new NotificationPhrase("StaffNote", new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["Note"] = domainEvent.Note,
                    }),
            ];
        }

        return Task.FromResult<IReadOnlyCollection<NotificationRequest>>(
        [
            new NotificationRequest
            {
                UserId = domainEvent.SellerId,
                Type = type.Value,
                Parameters = parameters,
                Phrases = phrases,
            },
        ]);
    }
}
