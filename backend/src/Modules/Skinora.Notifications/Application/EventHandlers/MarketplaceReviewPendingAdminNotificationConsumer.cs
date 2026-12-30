using Microsoft.Extensions.Logging;
using Skinora.Notifications.Application.Notifications;
using Skinora.Notifications.Application.Templates;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Outbox;

namespace Skinora.Notifications.Application.EventHandlers;

/// <summary>
/// T183 — tells admins a listing or a seller waits for review, with every reason
/// (03 §13.17).
/// </summary>
public sealed class MarketplaceReviewPendingAdminNotificationConsumer
    : AdminBroadcastNotificationConsumerBase<MarketplaceReviewOpenedEvent>
{
    public MarketplaceReviewPendingAdminNotificationConsumer(
        INotificationDispatcher dispatcher,
        IProcessedEventStore processedEventStore,
        IAdminRecipientResolver adminRecipients,
        ILogger<MarketplaceReviewPendingAdminNotificationConsumer> logger)
        : base(dispatcher, processedEventStore, adminRecipients, logger)
    {
    }

    protected override string ConsumerName => "notifications.market-review-pending-admin";

    protected override AdminNotificationTemplate BuildAdminTemplate(MarketplaceReviewOpenedEvent domainEvent)
    {
        var phrases = new List<NotificationPhrase>
        {
            domainEvent.ListingId is null
                ? new NotificationPhrase("ReviewPending_Seller")
                : new NotificationPhrase("ReviewPending_Listing", new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["ItemName"] = domainEvent.ItemName ?? "-",
                }),
        };

        foreach (var reason in Enum.GetValues<MarketplaceReviewReason>())
        {
            if (domainEvent.Reasons.HasFlag(reason))
                phrases.Add(new NotificationPhrase($"ReviewReason_{reason}"));
        }

        return new AdminNotificationTemplate(
            Type: NotificationType.ADMIN_MARKET_REVIEW_PENDING,
            Parameters: new Dictionary<string, string>(StringComparer.Ordinal),
            Phrases: new Dictionary<string, IReadOnlyList<NotificationPhrase>>(StringComparer.Ordinal)
            {
                ["Summary"] = phrases,
            });
    }
}
