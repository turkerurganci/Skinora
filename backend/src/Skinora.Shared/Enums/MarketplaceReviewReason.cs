namespace Skinora.Shared.Enums;

/// <summary>
/// T182 — why a listing or a seller is under review (06 §2.39). A review can have
/// several reasons, so this is the one enum stored as an int.
/// </summary>
[Flags]
public enum MarketplaceReviewReason
{
    PRICE_ABOVE = 1,
    PRICE_BELOW = 2,
    DORMANT_ACCOUNT = 4,
    PREVIOUSLY_REMOVED = 8,

    /// <summary>Seller reviews only.</summary>
    HIGH_VOLUME = 16,
}
