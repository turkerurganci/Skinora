using Microsoft.Extensions.Logging;
using Skinora.Notifications.Application.Notifications;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Outbox;

namespace Skinora.Notifications.Application.EventHandlers;

/// <summary>
/// Translates a <see cref="DisputeAutoResolvedEvent"/> (T58 — 02 §10.1,
/// 03 §6.1 / §6.2) into a single buyer-facing
/// <see cref="NotificationType.DISPUTE_RESULT"/> notification populated
/// with the resolution message provided by the auto-checker (e.g.
/// <c>"Ödemeniz doğrulandı, işlem devam ediyor"</c>).
/// </summary>
public sealed class DisputeAutoResolvedNotificationConsumer
    : NotificationConsumerBase<DisputeAutoResolvedEvent>
{
    private readonly ITransactionItemNameSource _itemNames;

    public DisputeAutoResolvedNotificationConsumer(
        INotificationDispatcher dispatcher,
        IProcessedEventStore processedEventStore,
        ITransactionItemNameSource itemNames,
        ILogger<DisputeAutoResolvedNotificationConsumer> logger)
        : base(dispatcher, processedEventStore, logger)
    {
        _itemNames = itemNames;
    }

    protected override string ConsumerName => "notifications.dispute-auto-resolved";

    protected override async Task<IReadOnlyCollection<NotificationRequest>> BuildRequestsAsync(
        DisputeAutoResolvedEvent domainEvent,
        CancellationToken cancellationToken)
    {
        var itemName = await _itemNames.ResolveAsync(domainEvent.TransactionId, cancellationToken);

        var request = new NotificationRequest
        {
            UserId = domainEvent.BuyerId,
            Type = NotificationType.DISPUTE_RESULT,
            TransactionId = domainEvent.TransactionId,
            Parameters = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["Outcome"] = domainEvent.Outcome,
                // T172i (doğrulama tur 3 S4-1) — the body names the item.
                ["ItemName"] = itemName,
            },
        };

        return [request];
    }
}
