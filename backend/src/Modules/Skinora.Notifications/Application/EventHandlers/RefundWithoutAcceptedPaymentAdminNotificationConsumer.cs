using Microsoft.Extensions.Logging;
using Skinora.Notifications.Application.Notifications;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Notifications;
using Skinora.Shared.Outbox;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Transfers;

namespace Skinora.Notifications.Application.EventHandlers;

/// <summary>
/// T176 (⚠ PARA) — money alarm for a buyer refund requested on a transaction
/// that has no <c>ACCEPTED</c> payment row: nothing records that its money
/// arrived (05 §12.7). P2P still refunds the transaction's total, the
/// marketplace does not; the alarm is the same. It sits next to the refund
/// consumer on the same event, so all six places that request a refund are
/// covered and the refund consumer's own "refund blocked" alarm keeps meaning
/// "no refund was opened".
/// </summary>
public sealed class RefundWithoutAcceptedPaymentAdminNotificationConsumer
    : AdminBroadcastNotificationConsumerBase<PaymentRefundToBuyerRequestedEvent>
{
    /// <summary>The alarm's code in the admin inbox (<c>ErrorCode</c>).</summary>
    public const string ErrorCode = "REFUND_WITHOUT_ACCEPTED_PAYMENT";

    private readonly AppDbContext _db;

    public RefundWithoutAcceptedPaymentAdminNotificationConsumer(
        AppDbContext db,
        INotificationDispatcher dispatcher,
        IProcessedEventStore processedEventStore,
        IAdminRecipientResolver adminRecipients,
        IAdminMoneyAlarmObserver moneyAlarms,
        ILogger<RefundWithoutAcceptedPaymentAdminNotificationConsumer> logger)
        : base(dispatcher, processedEventStore, adminRecipients, moneyAlarms, logger)
    {
        _db = db;
    }

    protected override string ConsumerName => "notifications.refund-without-accepted-payment-admin";

    protected override async Task<IReadOnlyCollection<NotificationRequest>> BuildRequestsAsync(
        PaymentRefundToBuyerRequestedEvent domainEvent, CancellationToken cancellationToken) =>
        await RefundSources.FindAcceptedPaymentAsync(_db, domainEvent.TransactionId, cancellationToken) is null
            ? await base.BuildRequestsAsync(domainEvent, cancellationToken)
            : [];

    protected override AdminNotificationTemplate BuildAdminTemplate(PaymentRefundToBuyerRequestedEvent domainEvent) =>
        new(
            Type: NotificationType.ADMIN_PAYMENT_FAILURE,
            Parameters: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["TransactionId"] = domainEvent.TransactionId.ToString("D"),
                ["ErrorCode"] = ErrorCode,
            },
            TransactionId: domainEvent.TransactionId);
}
