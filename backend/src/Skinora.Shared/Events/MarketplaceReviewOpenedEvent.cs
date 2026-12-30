using Skinora.Shared.Domain;
using Skinora.Shared.Enums;

namespace Skinora.Shared.Events;

/// <summary>
/// T183 — a listing or a seller waits for a staff review (03 §13.17). Told to admins
/// as <c>ADMIN_MARKET_REVIEW_PENDING</c>; for a listing review also to the seller as
/// <c>MARKET_LISTING_IN_REVIEW</c>. In a seller review the seller is told by
/// <see cref="MarketplaceListingsHiddenEvent"/> instead.
/// </summary>
/// <param name="EventId">Outbox / idempotency identity; one id per event, reused on redelivery.</param>
/// <param name="ReviewId">The review record; correlates the event with its resolution in logs and audits.</param>
/// <param name="ListingId">The listing under review; <c>null</c> means a seller review.</param>
/// <param name="SellerId">Recipient: the seller's user id.</param>
/// <param name="ItemName">The listing's Steam market name (never the name tag); <c>null</c> in a seller review.</param>
/// <param name="Reasons">Every reason that applies. Admins read all of them; the seller reads only the price and earlier-removal reasons (the dormant-account rule is not explained).</param>
/// <param name="OccurredAt">UTC time of the state change.</param>
public record MarketplaceReviewOpenedEvent(
    Guid EventId,
    Guid ReviewId,
    Guid? ListingId,
    Guid SellerId,
    string? ItemName,
    MarketplaceReviewReason Reasons,
    DateTime OccurredAt) : IDomainEvent;
