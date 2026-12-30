using Skinora.Shared.Domain;

namespace Skinora.Shared.Events;

/// <summary>
/// T183 — some of a seller's listings end soon (03 §13.4). One event per seller and
/// round, not one per listing.
/// </summary>
/// <param name="EventId">Outbox / idempotency identity; one id per event, reused on redelivery.</param>
/// <param name="SellerId">Recipient: the seller's user id.</param>
/// <param name="ListingCount">How many listings end within the notice window.</param>
/// <param name="NoticeDays">The notice window in days (<c>marketplace.listing_expiry_notice_days</c>).</param>
/// <param name="OccurredAt">UTC time of the state change.</param>
public record MarketplaceListingExpiringEvent(
    Guid EventId,
    Guid SellerId,
    int ListingCount,
    int NoticeDays,
    DateTime OccurredAt) : IDomainEvent;
