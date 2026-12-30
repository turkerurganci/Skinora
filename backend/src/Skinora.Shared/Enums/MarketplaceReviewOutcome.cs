namespace Skinora.Shared.Enums;

/// <summary>
/// T183 — the result a <c>MarketplaceReviewResolvedEvent</c> tells the seller;
/// each value maps to one <see cref="NotificationType"/> (06 §9.8).
/// </summary>
/// <remarks>Travels as an int in outbox payloads: add new values at the end only.</remarks>
public enum MarketplaceReviewOutcome
{
    /// <summary>Listing review approved.</summary>
    LISTING_APPROVED,

    /// <summary>Listing review rejected; the listing is closed.</summary>
    LISTING_REJECTED,

    /// <summary>Staff removed a listing; no open review is needed for this.</summary>
    LISTING_REMOVED,

    /// <summary>Seller (high-volume) review approved.</summary>
    SELLER_APPROVED,

    /// <summary>Seller (high-volume) review rejected.</summary>
    SELLER_REJECTED,
}
