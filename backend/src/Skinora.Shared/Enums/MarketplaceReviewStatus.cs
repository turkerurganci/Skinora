namespace Skinora.Shared.Enums;

/// <summary>T182 — the state of a marketplace review (06 §2.40).</summary>
public enum MarketplaceReviewStatus
{
    /// <summary>Waiting for an admin.</summary>
    PENDING,

    /// <summary>Approved.</summary>
    APPROVED,

    /// <summary>Rejected; a seller review can still be turned into an approval (03 §13.17).</summary>
    REJECTED,

    /// <summary>The listing closed before the decision.</summary>
    WITHDRAWN,
}
