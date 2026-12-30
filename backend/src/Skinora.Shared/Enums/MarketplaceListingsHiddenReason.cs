namespace Skinora.Shared.Enums;

/// <summary>
/// T183 — why a seller's listings were hidden, as told to the seller by
/// <c>MARKET_LISTINGS_HIDDEN</c> (03 §13.15). A closed list on purpose: a
/// network reason (network closed, order cap, queue limit) and the seller's own
/// action (switch turned off, order limit reached by approving) are not values,
/// so they cannot be announced (02 §24.7).
/// </summary>
/// <remarks>Travels as an int in outbox payloads: add new values at the end only.</remarks>
public enum MarketplaceListingsHiddenReason
{
    /// <summary>The seller let an order's approval time run out (03 §13.7).</summary>
    NO_RESPONSE,

    /// <summary>The seller's Steam inventory is private (03 §13.10).</summary>
    INVENTORY_PRIVATE,

    /// <summary>A temporary sales ban started (03 §13.16).</summary>
    SALES_BAN,

    /// <summary>A high-volume seller review opened (03 §13.17).</summary>
    SELLER_REVIEW,

    /// <summary>
    /// An account condition no longer holds: Mobile Authenticator, trade
    /// eligibility, account flag, suspension or sanctions match. One value for
    /// all of them; the seller reads the detail on their own page.
    /// </summary>
    ACCOUNT_CONDITION,
}
