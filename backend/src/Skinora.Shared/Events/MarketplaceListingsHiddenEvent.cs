using Skinora.Shared.Domain;
using Skinora.Shared.Enums;

namespace Skinora.Shared.Events;

/// <summary>
/// T183 — all of a seller's listings were hidden for a reason the seller has to
/// know (03 §13.15). Do not publish for a network reason or for the seller's own
/// action; <see cref="MarketplaceListingsHiddenReason"/> has no value for them.
/// </summary>
/// <param name="EventId">Outbox / idempotency identity; one id per event, reused on redelivery.</param>
/// <param name="SellerId">Recipient: the seller's user id.</param>
/// <param name="Reason">What the seller is told.</param>
/// <param name="HiddenUntil">UTC end of a sales ban; <c>null</c> when the end is not a fixed time.</param>
/// <param name="OccurredAt">UTC time of the state change.</param>
public record MarketplaceListingsHiddenEvent(
    Guid EventId,
    Guid SellerId,
    MarketplaceListingsHiddenReason Reason,
    DateTime? HiddenUntil,
    DateTime OccurredAt) : IDomainEvent;
