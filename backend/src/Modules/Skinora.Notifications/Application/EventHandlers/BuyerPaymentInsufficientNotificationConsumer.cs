using Microsoft.Extensions.Logging;
using Skinora.Notifications.Application.Notifications;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Outbox;

namespace Skinora.Notifications.Application.EventHandlers;

/// <summary>
/// Translates a <see cref="BuyerPaymentInsufficientEvent"/> (T72 — 02 §4.4
/// "Eksik tutar", 08 §3.4) into a single <see cref="NotificationRequest"/>
/// targeting the buyer. The body tells the buyer the received amount is being
/// refunded to their source address and that they must re-send the correct
/// total before timeout (02 §4.4 "alıcı doğru tutarı baştan gönderir").
/// </summary>
public sealed class BuyerPaymentInsufficientNotificationConsumer
    : NotificationConsumerBase<BuyerPaymentInsufficientEvent>
{
    private readonly ITransactionItemNameSource _itemNames;

    public BuyerPaymentInsufficientNotificationConsumer(
        INotificationDispatcher dispatcher,
        IProcessedEventStore processedEventStore,
        ITransactionItemNameSource itemNames,
        ILogger<BuyerPaymentInsufficientNotificationConsumer> logger)
        : base(dispatcher, processedEventStore, logger)
    {
        _itemNames = itemNames;
    }

    protected override string ConsumerName => "notifications.buyer-payment-insufficient";

    protected override async Task<IReadOnlyCollection<NotificationRequest>> BuildRequestsAsync(
        BuyerPaymentInsufficientEvent domainEvent,
        CancellationToken cancellationToken)
    {
        var itemName = await _itemNames.ResolveAsync(domainEvent.TransactionId, cancellationToken);

        var request = new NotificationRequest
        {
            UserId = domainEvent.BuyerId,
            Type = NotificationType.INSUFFICIENT_PAYMENT,
            TransactionId = domainEvent.TransactionId,
            Parameters = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                // T172i (doğrulama tur 3 S4-1) — the body names the item so a
                // user with several open transactions can tell which one this is.
                ["ItemName"] = itemName,
                ["ExpectedAmount"] = MoneyFormat.Display(domainEvent.ExpectedAmount),
                ["ReceivedAmount"] = MoneyFormat.Display(domainEvent.ReceivedAmount),
                ["Stablecoin"] = domainEvent.Stablecoin.ToString(),
                ["SourceAddress"] = domainEvent.SourceAddress,
                // K9 (T147) — where the refund is sent; a pre-T147 event has none and
                // its refund went to the sender.
                ["RefundAddress"] = domainEvent.RefundAddress ?? domainEvent.SourceAddress,
                // T159a — the refund is sent net of its own network fee; a
                // pre-T159a event has neither field and its refund went gross.
                ["RefundAmount"] = MoneyFormat.Display(domainEvent.RefundAmount ?? domainEvent.ReceivedAmount),
                ["GasFee"] = MoneyFormat.Display(domainEvent.GasFee ?? 0m),
            },
        };

        return [request];
    }
}
