using Skinora.Shared.Domain;
using Skinora.Shared.Enums;

namespace Skinora.Marketplace.Domain.Entities;

/// <summary>T182 — a network's order gate and the lock of the payout share (06 §3.34). One seeded row per network.</summary>
/// <remarks>No <c>RowVersion</c>, for the reason given on <c>DepositRefundLimitLock</c>.</remarks>
public class MarketplaceNetworkState
{
    public BlockchainNetwork Network { get; set; }

    /// <summary>When the lock was last taken (diagnostics only).</summary>
    public DateTime? LockedAt { get; set; }

    /// <summary>Set = closed for new orders by the payout queue limit.</summary>
    public DateTime? QueueClosedAt { get; set; }

    /// <summary>Set = closed for new orders by the order cap.</summary>
    public DateTime? OrderCapClosedAt { get; set; }
    public DateTime? EvaluatedAt { get; set; }

    /// <summary>Why the queue waits (values in 07 §13.8 AD63); NULL = nothing waits.</summary>
    public string? PayoutWaitReason { get; set; }
}
