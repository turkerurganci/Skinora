using Skinora.Shared.Domain;

namespace Skinora.Shared.Events;

/// <summary>
/// T183 — the seller's payout waits for room in the daily limit (03 §13.18).
/// Published once per order.
/// </summary>
/// <param name="EventId">Outbox / idempotency identity; one id per event, reused on redelivery.</param>
/// <param name="OrderId">The marketplace order; notification target (07 §13.9 N1).</param>
/// <param name="SellerId">Recipient: the seller's user id.</param>
/// <param name="ItemName">The product's Steam market name (<c>MarketHashName</c>), never the item's name tag: a name tag is free text its owner can use to give out contact details.</param>
/// <param name="OccurredAt">UTC time of the state change.</param>
public record MarketplacePayoutQueuedEvent(
    Guid EventId,
    Guid OrderId,
    Guid SellerId,
    string ItemName,
    DateTime OccurredAt) : IDomainEvent;
