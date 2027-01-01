using Skinora.Shared.Domain;

namespace Skinora.Shared.Events;

/// <summary>
/// T227 (⚠ PARA) — the buyer's refund has been opened: its <c>BUYER_REFUND</c>
/// row exists. Published by <c>PaymentRefundToBuyerConsumer</c> in the save that
/// writes the row, so there is one event per refund and none for a refund that
/// was refused.
/// </summary>
/// <remarks>
/// <see cref="PaymentRefundToBuyerRequestedEvent"/> only asks for a refund; the
/// answer may be no (<see cref="RefundBlockedAdminAlertEvent"/>). Whatever tells
/// the buyer that their money is coming back listens to this event instead.
/// </remarks>
/// <param name="EventId">Outbox-level event identifier.</param>
/// <param name="TransactionId">Transaction whose payment is being refunded.</param>
/// <param name="BuyerId">Buyer receiving the refund.</param>
/// <param name="BuyerRefundAddress">Address the refund row is made out to.</param>
/// <param name="OccurredAt">UTC timestamp the refund was opened.</param>
public record PaymentRefundOpenedEvent(
    Guid EventId,
    Guid TransactionId,
    Guid BuyerId,
    string BuyerRefundAddress,
    DateTime OccurredAt) : IDomainEvent;
