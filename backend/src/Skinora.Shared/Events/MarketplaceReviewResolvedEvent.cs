using Skinora.Shared.Domain;
using Skinora.Shared.Enums;

namespace Skinora.Shared.Events;

/// <summary>
/// T183 — staff decided a review or removed a listing (03 §13.17). Told to the seller.
/// </summary>
/// <param name="EventId">Outbox / idempotency identity; one id per event, reused on redelivery.</param>
/// <param name="SellerId">Recipient: the seller's user id.</param>
/// <param name="Outcome">Selects the notification type.</param>
/// <param name="ItemName">The listing's Steam market name (never the name tag); <c>null</c> for the seller-review outcomes.</param>
/// <param name="Note">The staff note of a rejected or removed listing, shown to the seller as written. Not shown for the other outcomes.</param>
/// <param name="OccurredAt">UTC time of the state change.</param>
public record MarketplaceReviewResolvedEvent(
    Guid EventId,
    Guid SellerId,
    MarketplaceReviewOutcome Outcome,
    string? ItemName,
    string? Note,
    DateTime OccurredAt) : IDomainEvent;
