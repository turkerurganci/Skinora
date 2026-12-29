using Skinora.Shared.Domain;
using Skinora.Shared.Enums;

namespace Skinora.Transactions.Domain.Entities;

/// <summary>
/// A two-person request to send a <c>FAILED</c> outbound row again, after the
/// chain (and on Ethereum the signing journal) showed that it never moved money
/// (T179 — 06 §3.8c, 07 §9.37). ⚠ PARA.
/// </summary>
/// <remarks>
/// It does not declare anything: a row whose outcome is unknown cannot enter
/// here (owner decision). Such a row is settled first with DEPLOY_RUNBOOK §R.
/// </remarks>
public class OutboundRowRetry : BaseEntity, IAuditableEntity
{
    /// <summary>The <c>BlockchainTransaction</c> row to send again.</summary>
    public Guid BlockchainTransactionId { get; set; }

    public BlockchainNetwork Network { get; set; }

    /// <summary>
    /// The hash the row carried when the request was made: a transaction that
    /// reverted on chain. The approval takes it off the row. On Ethereum the
    /// dispatcher names it so the service signs anew instead of answering with
    /// the old transaction (<see cref="Application.Transfers.RetriedRows"/>).
    /// </summary>
    public string? PreviousTxHash { get; set; }

    /// <summary>SHA-256 of the row as it was read for the request; a different row at the approval is refused.</summary>
    public string RowFingerprint { get; set; } = string.Empty;

    public string Reason { get; set; } = string.Empty;

    /// <summary>What the chain and the journal answered at the request (JSON).</summary>
    public string ProposalEvidence { get; set; } = string.Empty;

    /// <summary>The same, read again at the approval (JSON); set when <c>APPROVED</c>.</summary>
    public string? DecisionEvidence { get; set; }

    public OutboundRowRetryStatus Status { get; set; } = OutboundRowRetryStatus.PROPOSED;

    public Guid ProposedByAdminId { get; set; }

    /// <summary>The approver, or whoever rejected/withdrew; NULL while <c>PROPOSED</c>.</summary>
    public Guid? DecidedByAdminId { get; set; }

    public DateTime? DecidedAt { get; set; }

    public string? DecisionNote { get; set; }

    // --- Navigation ---
    public BlockchainTransaction BlockchainTransaction { get; set; } = null!;
}
