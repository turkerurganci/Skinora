using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.Notifications.Application.Notifications;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Outbox;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Notifications.Application.EventHandlers;

/// <summary>
/// Translates the generic <see cref="TransactionStatusChangedEvent"/> into the
/// happy-path notification for the two P2P milestones that ride it (WP19). The
/// two legs address <b>different parties</b>:
/// <list type="bullet">
///   <item><c>SELLER_CONFIRMED</c> → <see cref="NotificationType.PAYMENT_WINDOW_OPEN"/>
///   "the seller is ready, send the payment to this address" (03 §3.4 step 1).
///   Recipient: buyer.</item>
///   <item><c>PAYMENT_RECEIVED</c> →
///   <see cref="NotificationType.DELIVERY_EXPECTED"/> "the money is in escrow,
///   send the item directly to the buyer" (03 §3.5 step 2 — step 3 is the
///   companion negative: the buyer gets a realtime update and no inbox row,
///   both of the transition's notifications being the seller's per the 06
///   §2.13 catalogue). Recipient: <b>seller</b> — this leg changed sides in
///   v3.0: the platform sends no trade offer, the seller sends the item.</item>
/// </list>
/// </summary>
/// <remarks>
/// One consumer covers both legs because they share the same generic event;
/// every other <c>ToStatus</c> yields no notification.
/// The event carries only the status pair, so the recipient (the buyer on the
/// SELLER_CONFIRMED leg, the seller on the PAYMENT_RECEIVED leg) and the
/// <c>{Amount}</c>/<c>{PaymentAddress}</c> parameters are read from a single
/// <see cref="Transaction"/> (+ active <c>PaymentAddress</c>) lookup. The event
/// is deliberately not enriched so the WP9 realtime relay it also feeds stays a
/// no-DB pass-through.
/// </remarks>
public sealed class HappyPathMilestoneNotificationConsumer
    : NotificationConsumerBase<TransactionStatusChangedEvent>
{
    private readonly AppDbContext _dbContext;

    public HappyPathMilestoneNotificationConsumer(
        INotificationDispatcher dispatcher,
        IProcessedEventStore processedEventStore,
        AppDbContext dbContext,
        ILogger<HappyPathMilestoneNotificationConsumer> logger)
        : base(dispatcher, processedEventStore, logger)
    {
        _dbContext = dbContext;
    }

    protected override string ConsumerName => "notifications.transaction-status-changed";

    protected override async Task<IReadOnlyCollection<NotificationRequest>> BuildRequestsAsync(
        TransactionStatusChangedEvent domainEvent,
        CancellationToken cancellationToken)
    {
        if (domainEvent.ToStatus is not (TransactionStatus.SELLER_CONFIRMED
            or TransactionStatus.PAYMENT_RECEIVED))
        {
            return [];
        }

        var data = await _dbContext.Set<Transaction>()
            .Where(t => t.Id == domainEvent.TransactionId)
            .Select(t => new
            {
                t.BuyerId,
                t.SellerId,
                t.TotalAmount,
                t.ItemName,
                ExpectedAmount = t.PaymentAddress != null ? (decimal?)t.PaymentAddress.ExpectedAmount : null,
                PaymentAddress = t.PaymentAddress != null ? t.PaymentAddress.Address : null,
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (data?.BuyerId is not { } buyerId)
        {
            return [];
        }

        // v3.0 — this notification changed sides. It used to tell the BUYER to
        // accept a platform-sent trade offer; now it tells the SELLER to send
        // the item directly to the buyer (02 §2.2 step 6).
        if (domainEvent.ToStatus == TransactionStatus.PAYMENT_RECEIVED)
        {
            return
            [
                new NotificationRequest
                {
                    UserId = data.SellerId,
                    Type = NotificationType.DELIVERY_EXPECTED,
                    TransactionId = domainEvent.TransactionId,
                    Parameters = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        // T172i (doğrulama tur 3 S4-1) — the body names the item.
                        ["ItemName"] = data.ItemName,
                    },
                },
            ];
        }

        // SELLER_CONFIRMED — buyer must send the expected total to the deposit address.
        var amount = data.ExpectedAmount ?? data.TotalAmount;
        return
        [
            new NotificationRequest
            {
                UserId = buyerId,
                Type = NotificationType.PAYMENT_WINDOW_OPEN,
                TransactionId = domainEvent.TransactionId,
                Parameters = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["Amount"] = MoneyFormat.Display(amount),
                    ["PaymentAddress"] = data.PaymentAddress ?? string.Empty,
                    // T172i (doğrulama tur 2 S4-2) — the body names the item so
                    // a buyer with several open transactions can tell rows apart.
                    ["ItemName"] = data.ItemName,
                },
            },
        ];
    }
}
