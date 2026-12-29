using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Skinora.Shared.Blockchain;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Transactions.Application.Transfers;

/// <summary>
/// T172t (⚠ PARA, proje sahibi kararı 2026-12-27) — a payout or refund on a
/// network whose signing service does not remember row ids (TRON:
/// <see cref="BlockchainNetworkPolicy.OutboundSendsAreIdempotent"/> is false) is
/// never sent again after an attempt with an unknown outcome. Every attempt
/// there signs a new transfer, so a repeat could pay twice. A later attempt
/// that reverts (FAILED, with a hash) would also hide the first one: the refund
/// would leave as well.
/// </summary>
/// <remarks>
/// <para>
/// Such a row is <c>FAILED</c> without a hash and with
/// <see cref="BlockchainTransaction.DispatchStartedAt"/> set: "may have left"
/// (<see cref="PayoutRefundExclusivity.MayHaveLeft"/>). A person looks at the
/// chain (DEPLOY_RUNBOOK §M.5). Only an answer that proves nothing was signed
/// (<see cref="ProvesNothingWasSigned"/>) clears the stamp and lets the row be
/// tried again.
/// </para>
/// <para>
/// <b>Not covered on purpose.</b> Sweeps and refund-fee sweeps keep retrying:
/// the money stays inside the platform and a second one finds an empty deposit.
/// </para>
/// </remarks>
public static class SingleAttemptSends
{
    /// <summary>The error code of a row whose send was cut off before any answer was recorded.</summary>
    public const string InterruptedCode = "DISPATCH_INTERRUPTED";

    private static readonly BlockchainNetwork[] Networks = Enum.GetValues<BlockchainNetwork>()
        .Where(n => !BlockchainNetworkPolicy.For(n).OutboundSendsAreIdempotent)
        .ToArray();

    /// <summary>
    /// Every answer of the TRON service that is only given before the token
    /// transfer is signed (read from <c>sidecar-blockchain/src</c>). Anything
    /// not listed is unknown — above all <c>TRANSFER_BROADCAST_REJECTED</c>,
    /// <c>TRANSFER_BROADCAST_FAILED</c> and <c>INTERNAL_ERROR</c>.
    /// </summary>
    public static readonly IReadOnlySet<string> NotSignedCodes = new HashSet<string>(StringComparer.Ordinal)
    {
        // api/middleware.ts, api/transferHandlers.ts — refused before the transfer code runs
        "Unauthorized",
        "NETWORK_MISMATCH",
        "INVALID_TRANSFER_REQUEST",
        // transfer/TransferService.ts, transfer/RefundService.ts — configuration and input
        "HOT_WALLET_NOT_CONFIGURED",
        "TOKEN_CONTRACT_NOT_CONFIGURED",
        "INVALID_TRANSFER_AMOUNT",
        "DELEGATION_NOT_WIRED",
        "DEPOSIT_ADDRESS_MISMATCH",
        // wallet/hdRoot.ts, wallet/HdWalletService.ts — the deposit's key could not be derived
        "HD_WALLET_NOT_CONFIGURED",
        "INVALID_DERIVATION_INDEX",
        "HD_ROOT_NOT_MASTER",
        "INVALID_MASTER_MNEMONIC",
        "DERIVATION_FAILED",
        // transfer/TransferGuard.ts — amount limits
        "TRANSFER_LIMIT_NOT_CONFIGURED",
        "TRANSFER_AMOUNT_ABOVE_LIMIT",
        "DAILY_OUTFLOW_LIMIT_EXCEEDED",
        "OUTFLOW_HISTORY_UNAVAILABLE",
        "OUTFLOW_HISTORY_INCOMPLETE",
        // transfer/DepositRefundLimit.ts — deposit refund cap
        "DEPOSIT_REFUND_DAILY_LIMIT_EXCEEDED",
        "DEPOSIT_REFUND_LIMIT_NOT_CONFIGURED",
        "DEPOSIT_REFUND_LEDGER_UNAVAILABLE",
        // wallet/EnergyDelegationService.ts and its clients — preparing the deposit's
        // TRX / Energy; the FALLBACK_TRX_* broadcasts are that TRX, not the token
        "SWEEPER_NOT_CONFIGURED",
        "INVALID_FALLBACK_AMOUNT",
        "FEE_ESTIMATE_HTTP_ERROR",
        "FALLBACK_TRX_BUILD_FAILED",
        "FALLBACK_TRX_BROADCAST_REJECTED",
        "FALLBACK_TRX_BROADCAST_FAILED",
        "DEPOSIT_ACTIVATION_NOT_CONFIRMED",
        "DEPOSIT_TRANSFER_WOULD_REVERT",
        "DELEGATION_AND_FALLBACK_FAILED",
        "TRX_TOP_UP_NOT_CONFIRMED",
        "TRANSFER_WINDOW_ELAPSED",
        // tron/TronTransferClient.ts — the last two steps before signing
        "TRANSFER_NO_PRIVATE_KEY",
        "TRANSFER_BUILD_FAILED",
    };

    /// <summary>Whether a row of this network and type is sent at most once without a definite answer.</summary>
    public static bool Applies(BlockchainNetwork network, BlockchainTransactionType type) =>
        Networks.Contains(network) && OutboundApprovalGate.RequiresApproval(type);

    /// <summary>
    /// A queued row that was handed to the service and has no recorded answer:
    /// the process died during the send. It is not asked again.
    /// </summary>
    public static readonly Expression<Func<BlockchainTransaction, bool>> IsInterrupted = b =>
        b.Status == BlockchainTransactionStatus.PENDING
        && b.TxHash == null
        && b.DispatchStartedAt != null
        && Networks.Contains(b.Network)
        && OutboundApprovalGate.ApprovalTypes.Contains(b.Type);

    /// <summary>
    /// True when the request never reached the service, the service said "not
    /// now, nothing signed" (<c>deferred</c>), or it answered with a code it
    /// only gives before signing.
    /// </summary>
    public static bool ProvesNothingWasSigned(TransferBroadcastResult result) =>
        result.ServiceNotReached
        || result.Status == TransferBroadcastStatus.Deferred
        || (result.Status != TransferBroadcastStatus.Success
            && result.ErrorCode is { } code
            && NotSignedCodes.Contains(code));

    /// <summary>
    /// Stamps a row that <see cref="PayoutRefundExclusivity.ClaimAsync"/> does
    /// not (a refund other than <c>BUYER_REFUND</c>) before it is handed to the
    /// service, inside <see cref="PayoutRefundExclusivity.ClaimOtherRefundAsync"/>, together with the
    /// sender (<see cref="DispatchStamp"/>). False: the row is no longer open or already carries a stamp.
    /// </summary>
    public static Task<bool> TryStampAsync(
        AppDbContext db, Guid rowId, DateTime now, CancellationToken cancellationToken, string? sender = null) =>
        DispatchStamp.TrySetAsync(
            db.Set<BlockchainTransaction>()
                .IgnoreQueryFilters()
                .Where(b => b.Id == rowId
                    && b.Status == BlockchainTransactionStatus.PENDING
                    && b.TxHash == null),
            now, sender, cancellationToken);
}
