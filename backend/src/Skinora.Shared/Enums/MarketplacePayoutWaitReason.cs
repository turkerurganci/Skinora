namespace Skinora.Shared.Enums;

/// <summary>T183 — why the payout queue waits (07 §13.8 AD63 <c>waitReason</c>).</summary>
/// <remarks>Travels as an int in outbox payloads: add new values at the end only.</remarks>
public enum MarketplacePayoutWaitReason
{
    /// <summary>The marketplace's daily share is used up.</summary>
    SHARE_FULL,

    /// <summary>The network's shared daily cap is used up.</summary>
    SHARED_CAP_FULL,

    /// <summary>P2P payouts go first and hold the room.</summary>
    P2P_PENDING,

    /// <summary>The room is held only by P2P payouts that wait for staff approval.</summary>
    P2P_AWAITING_APPROVAL,

    /// <summary>The room is held by rows that cannot leave (unknown outcome, stuck refund).</summary>
    HELD_BY_STUCK_ROWS,

    /// <summary>The signing service cannot be reached.</summary>
    SIGNER_UNAVAILABLE,
}
