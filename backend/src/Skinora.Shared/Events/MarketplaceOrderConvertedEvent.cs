using Skinora.Shared.Domain;

namespace Skinora.Shared.Events;

/// <summary>
/// T183 — the seller approved and the order became a transaction with the same id
/// (05 §12.4). Told to the buyer as <c>MARKET_ORDER_APPROVED</c>; the second look
/// (05 §12.6) is another consumer of this event and reads the rest by id.
/// </summary>
/// <param name="EventId">Outbox / idempotency identity; one id per event, reused on redelivery.</param>
/// <param name="OrderId">The order id; also the id of the new transaction.</param>
/// <param name="BuyerId">Recipient: the buyer's user id.</param>
/// <param name="ItemName">The product's Steam market name (<c>MarketHashName</c>), never the item's name tag: a name tag is free text its owner can use to give out contact details.</param>
/// <param name="PaymentTimeoutMinutes">Payment time fixed on this order.</param>
/// <param name="OccurredAt">UTC time of the state change.</param>
public record MarketplaceOrderConvertedEvent(
    Guid EventId,
    Guid OrderId,
    Guid BuyerId,
    string ItemName,
    int PaymentTimeoutMinutes,
    DateTime OccurredAt) : IDomainEvent;
