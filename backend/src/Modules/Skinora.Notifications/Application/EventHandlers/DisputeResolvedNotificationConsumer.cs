using Microsoft.Extensions.Logging;
using Skinora.Notifications.Application.Notifications;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Outbox;

namespace Skinora.Notifications.Application.EventHandlers;

/// <summary>
/// Translates a <see cref="DisputeResolvedEvent"/> (WP5 / T58 — admin dispute
/// resolution, 03 §6.4) into per-party <see cref="NotificationType.DISPUTE_RESULT"/>
/// notifications. Both the buyer and the seller learn the outcome.
/// </summary>
/// <remarks>
/// Locale coverage for these phrases is forward-deferred to the backend i18n
/// migration (WP17), matching the existing T49/T58 hard-coded Turkish reason
/// strings.
/// </remarks>
public sealed class DisputeResolvedNotificationConsumer
    : NotificationConsumerBase<DisputeResolvedEvent>
{
    private readonly ITransactionItemNameSource _itemNames;

    public DisputeResolvedNotificationConsumer(
        INotificationDispatcher dispatcher,
        IProcessedEventStore processedEventStore,
        ITransactionItemNameSource itemNames,
        ILogger<DisputeResolvedNotificationConsumer> logger)
        : base(dispatcher, processedEventStore, logger)
    {
        _itemNames = itemNames;
    }

    protected override string ConsumerName => "notifications.dispute-resolved";

    protected override async Task<IReadOnlyCollection<NotificationRequest>> BuildRequestsAsync(
        DisputeResolvedEvent domainEvent,
        CancellationToken cancellationToken)
    {
        // T172i (doğrulama tur 3 S4-1) — the body names the item.
        var itemName = await _itemNames.ResolveAsync(domainEvent.TransactionId, cancellationToken);

        var outcome = domainEvent.Outcome == DisputeResolutionOutcome.BUYER_FAVOR
            ? (domainEvent.BuyerRefunded
                ? "İtirazınız kabul edildi; iadeniz işleme alındı"
                : "İtirazınız kabul edildi")
            : "İtirazınız sonuçlandı; işlem satıcı lehine tamamlandı";

        var requests = new List<NotificationRequest>(2)
        {
            BuildRequest(domainEvent, domainEvent.BuyerId, outcome, itemName),
            BuildRequest(domainEvent, domainEvent.SellerId, outcome, itemName),
        };

        return requests;
    }

    private static NotificationRequest BuildRequest(
        DisputeResolvedEvent domainEvent,
        Guid recipientUserId,
        string outcome,
        string itemName) => new()
        {
            UserId = recipientUserId,
            Type = NotificationType.DISPUTE_RESULT,
            TransactionId = domainEvent.TransactionId,
            Parameters = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["Outcome"] = outcome,
                ["ItemName"] = itemName,
            },
        };
}
