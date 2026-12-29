namespace Skinora.Shared.Enums;

/// <summary>T182 — the state of a marketplace listing (06 §2.35, 05 §12.3.1). "Hidden" is not a state: it is computed.</summary>
public enum MarketplaceListingStatus
{
    /// <summary>Waiting for an admin; not in the list.</summary>
    IN_REVIEW,

    /// <summary>For sale.</summary>
    ACTIVE,

    /// <summary>Has a running order.</summary>
    RESERVED,

    /// <summary>Closed; the reason is in <c>CloseReason</c>.</summary>
    CLOSED,
}
