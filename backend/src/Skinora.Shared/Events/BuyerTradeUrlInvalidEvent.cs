using Skinora.Shared.Domain;

namespace Skinora.Shared.Events;

/// <summary>
/// T172g — Steam answered "trade link invalid" for the buyer's stored trade
/// URL (the buyer regenerated it). Raised by confirm-ready, the delivery rounds
/// and the settlement check; the Notifications module tells the buyer to save
/// the new link on the transaction page (07 §7.6b). At most one per transaction
/// per 24 hours (<c>Transaction.BuyerTradeUrlInvalidNotifiedAt</c>).
/// </summary>
public record BuyerTradeUrlInvalidEvent(
    Guid EventId,
    Guid TransactionId,
    Guid BuyerId,
    string ItemName,
    DateTime OccurredAt) : IDomainEvent;
