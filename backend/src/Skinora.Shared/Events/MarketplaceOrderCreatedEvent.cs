using Skinora.Shared.Domain;

namespace Skinora.Shared.Events;

/// <summary>
/// T183 — a buyer placed a marketplace order (05 §12.12). Told to the seller as
/// <c>MARKET_ORDER_RECEIVED</c>. The buyer is deliberately not on the event:
/// nothing that leaves for the seller before approval may identify them (03 §13.1).
/// </summary>
/// <param name="EventId">Outbox / idempotency identity; one id per event, reused on redelivery.</param>
/// <param name="OrderId">The marketplace order; notification target (07 §13.9 N1).</param>
/// <param name="SellerId">Recipient: the seller's user id.</param>
/// <param name="ItemName">The product's Steam market name (<c>MarketHashName</c>), never the item's name tag: a name tag is free text its owner can use to give out contact details.</param>
/// <param name="ApprovalTimeoutMinutes">Approval time fixed on this order, not the current setting.</param>
/// <param name="OccurredAt">UTC time of the state change.</param>
public record MarketplaceOrderCreatedEvent(
    Guid EventId,
    Guid OrderId,
    Guid SellerId,
    string ItemName,
    int ApprovalTimeoutMinutes,
    DateTime OccurredAt) : IDomainEvent;
