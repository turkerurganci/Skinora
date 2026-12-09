using Microsoft.Extensions.Logging;
using Skinora.Notifications.Application.Notifications;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Outbox;

namespace Skinora.Notifications.Application.EventHandlers;

/// <summary>
/// T172g — translates a <see cref="BuyerTradeUrlInvalidEvent"/> (Steam
/// rejected the buyer's stored trade link: the buyer regenerated it) into a
/// <c>BUYER_TRADE_URL_INVALID</c> notification for the BUYER: save the new
/// link on the transaction page (07 §7.6c); delivery / payout waits until then.
/// </summary>
/// <remarks>
/// The publisher (<c>PartnerTraceRecording.MarkBuyerTradeUrlInvalidAsync</c>)
/// already limits this to one event per transaction per 24 hours; the
/// processed-event store here only guards against outbox replays.
/// </remarks>
public sealed class BuyerTradeUrlInvalidNotificationConsumer
    : NotificationConsumerBase<BuyerTradeUrlInvalidEvent>
{
    public BuyerTradeUrlInvalidNotificationConsumer(
        INotificationDispatcher dispatcher,
        IProcessedEventStore processedEventStore,
        ILogger<BuyerTradeUrlInvalidNotificationConsumer> logger)
        : base(dispatcher, processedEventStore, logger)
    {
    }

    protected override string ConsumerName => "notifications.buyer-trade-url-invalid";

    protected override Task<IReadOnlyCollection<NotificationRequest>> BuildRequestsAsync(
        BuyerTradeUrlInvalidEvent domainEvent,
        CancellationToken cancellationToken)
    {
        IReadOnlyCollection<NotificationRequest> requests =
        [
            new NotificationRequest
            {
                UserId = domainEvent.BuyerId,
                Type = NotificationType.BUYER_TRADE_URL_INVALID,
                TransactionId = domainEvent.TransactionId,
                Parameters = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["ItemName"] = domainEvent.ItemName,
                },
            },
        ];
        return Task.FromResult(requests);
    }
}
