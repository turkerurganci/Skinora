using System.Text.Json;
using Skinora.Shared.Enums;

namespace Skinora.API.Services.WalletClosures;

/// <summary>
/// Two-person request to send a failed outbound row again (T179 — 07 §9.37).
/// See <see cref="OutboundRowRetryService"/>.
/// </summary>
public interface IOutboundRowRetryService
{
    /// <summary>
    /// <c>FAILED</c> outbound rows and what the records already say against
    /// sending each again. Does not ask the chain.
    /// </summary>
    Task<IReadOnlyList<RetryCandidateDto>> ListCandidatesAsync(
        BlockchainNetwork? network, CancellationToken cancellationToken);

    Task<IReadOnlyList<RetryDto>> ListAsync(
        OutboundRowRetryStatus? status, BlockchainNetwork? network, CancellationToken cancellationToken);

    Task<RetryResult> ProposeAsync(
        Guid adminId, Guid blockchainTransactionId, string? reason,
        string? ipAddress, CancellationToken cancellationToken);

    /// <summary>Reads the evidence again; <paramref name="adminId"/> must not be the proposer.</summary>
    Task<RetryResult> ApproveAsync(
        Guid adminId, Guid retryId, string? ipAddress, CancellationToken cancellationToken);

    Task<RetryResult> RejectAsync(
        Guid adminId, Guid retryId, string? note,
        string? ipAddress, CancellationToken cancellationToken);
}

/// <param name="ChainToken">The stablecoin the row moves on chain; null when it cannot be resolved.</param>
/// <param name="BlockedBy">The error code a request would get from the records alone; null = none.</param>
public sealed record RetryCandidateDto(
    Guid BlockchainTransactionId,
    Guid TransactionId,
    BlockchainNetwork Network,
    BlockchainTransactionType Type,
    StablecoinType Token,
    StablecoinType? ChainToken,
    decimal Amount,
    string FromAddress,
    string ToAddress,
    string? TxHash,
    string? ErrorMessage,
    DateTime CreatedAt,
    string? BlockedBy,
    bool HasOpenRetry);

public sealed record RetryDto(
    Guid Id,
    OutboundRowRetryStatus Status,
    BlockchainNetwork Network,
    Guid BlockchainTransactionId,
    Guid TransactionId,
    BlockchainTransactionType RowType,
    StablecoinType Token,
    StablecoinType? ChainToken,
    decimal Amount,
    string FromAddress,
    string ToAddress,
    BlockchainTransactionStatus RowStatus,
    string? PreviousTxHash,
    string Reason,
    JsonElement ProposalEvidence,
    JsonElement? DecisionEvidence,
    Guid ProposedByAdminId,
    string ProposedByName,
    DateTime ProposedAt,
    Guid? DecidedByAdminId,
    string? DecidedByName,
    DateTime? DecidedAt,
    string? DecisionNote);

/// <summary>Why the tool refused; <see cref="RetryErrorCodes"/> holds the API code of each.</summary>
public enum RetryError
{
    Validation,
    SelfApproval,
    RowNotFound,
    RetryNotFound,
    RowNotOutbound,
    RowTransferUnresolved,
    HashSucceeded,
    HashNotFound,
    HashNotReverted,
    RowNotFailed,
    RowMayHaveLeft,
    RowChanged,
    RowNoLongerDue,
    PayoutSuperseded,
    RefundStarted,
    PayoutMayHaveLeft,
    HashNotFinal,
    UnmatchedTransferFound,
    EvidenceTooEarly,
    SignerRecordConflict,
    RetryAlreadyProposed,
    ClosureAlreadyProposed,
    RetryNotOpen,
    Conflict,
    ChainUnavailable,
}

/// <summary>07 §9.37 error codes — the response, the audit log and the candidate list use the same ones.</summary>
public static class RetryErrorCodes
{
    public static string Of(RetryError error) => error switch
    {
        RetryError.Validation => "VALIDATION_ERROR",
        RetryError.SelfApproval => "SELF_APPROVAL_FORBIDDEN",
        RetryError.RowNotFound => "ROW_NOT_FOUND",
        RetryError.RetryNotFound => "RETRY_NOT_FOUND",
        RetryError.RowNotOutbound => "ROW_NOT_OUTBOUND",
        RetryError.RowTransferUnresolved => "ROW_TRANSFER_UNRESOLVED",
        RetryError.HashSucceeded => "HASH_SUCCEEDED",
        RetryError.HashNotFound => "HASH_NOT_FOUND",
        RetryError.HashNotReverted => "HASH_NOT_REVERTED",
        RetryError.RowNotFailed => "ROW_NOT_FAILED",
        RetryError.RowMayHaveLeft => "ROW_MAY_HAVE_LEFT",
        RetryError.RowChanged => "ROW_CHANGED",
        RetryError.RowNoLongerDue => "ROW_NO_LONGER_DUE",
        RetryError.PayoutSuperseded => "PAYOUT_SUPERSEDED_BY_REFUND",
        RetryError.RefundStarted => "REFUND_STARTED",
        RetryError.PayoutMayHaveLeft => "PAYOUT_MAY_HAVE_LEFT",
        RetryError.HashNotFinal => "HASH_NOT_FINAL",
        RetryError.UnmatchedTransferFound => "UNMATCHED_TRANSFER_FOUND",
        RetryError.EvidenceTooEarly => "EVIDENCE_TOO_EARLY",
        RetryError.SignerRecordConflict => "SIGNER_RECORD_CONFLICT",
        RetryError.RetryAlreadyProposed => "RETRY_ALREADY_PROPOSED",
        RetryError.ClosureAlreadyProposed => "CLOSURE_ALREADY_PROPOSED",
        RetryError.RetryNotOpen => "RETRY_NOT_OPEN",
        RetryError.Conflict => "RETRY_CONFLICT",
        RetryError.ChainUnavailable => "CHAIN_SERVICE_UNAVAILABLE",
        _ => throw new ArgumentOutOfRangeException(nameof(error), error, null),
    };
}

public sealed record RetryResult(RetryDto? Value, RetryError? Error, string? Message)
{
    public static RetryResult Ok(RetryDto value) => new(value, null, null);

    public static RetryResult Fail(RetryError error, string message) => new(null, error, message);
}
