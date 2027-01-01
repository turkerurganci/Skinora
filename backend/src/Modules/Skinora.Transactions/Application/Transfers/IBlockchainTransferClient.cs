using Skinora.Shared.Enums;

namespace Skinora.Transactions.Application.Transfers;

/// <summary>
/// HTTP port over the blockchain sidecar's outbound-transfer endpoints
/// (08 §3.1, §3.3, T73). The dispatcher hands the sidecar a
/// <see cref="TransferBroadcastRequest"/> and persists whatever txid comes
/// back; retry, admin alerting, and confirmation polling stay on this side
/// of the wire.
///
/// <para>
/// The sidecar exposes three flow-specific endpoints (payout / refund /
/// sweep) plus a status lookup; this port collapses them into a single
/// broadcast call discriminated by <see cref="BlockchainTransactionType"/>
/// so the dispatcher does not have to switch on the type itself.
/// </para>
/// </summary>
public interface IBlockchainTransferClient
{
    Task<TransferBroadcastResult> BroadcastAsync(
        TransferBroadcastRequest request,
        CancellationToken cancellationToken);

    /// <summary>
    /// Look up a previously broadcast txid against the solidity node to
    /// determine whether it has reached its network's finality (T148 —
    /// BlockchainNetworkPolicy: TRON 20 blocks, Ethereum `finalized`)
    /// (05 §3.3). Used by <c>OutgoingTransferConfirmationJob</c>.
    /// </summary>
    Task<TransferStatusResult> GetStatusAsync(
        string txHash,
        CancellationToken cancellationToken);

    /// <summary>
    /// T158 (g) — the status read with what the row says the transfer is
    /// (<see cref="TransferStatusExpectation"/>). On a network whose service
    /// verifies a hash its journal does not hold (Ethereum,
    /// <c>BlockchainNetworkPolicy.VerifiesUnjournalledTransferStatus</c>) the
    /// expectation travels with the request; the service answers
    /// <c>UNKNOWN</c> (<see cref="TransferStatusOutcome.Unverified"/>) when the
    /// receipt's Transfer log does not match it. Other implementations ignore it.
    /// </summary>
    Task<TransferStatusResult> GetStatusAsync(
        string txHash,
        TransferStatusExpectation? expected,
        CancellationToken cancellationToken) =>
        GetStatusAsync(txHash, cancellationToken);

    /// <summary>
    /// T157 — does the transaction <paramref name="request"/>.TxHash, already on
    /// the chain, carry exactly the stablecoin transfer an outbound row stands
    /// for (successful receipt, a Transfer log of the token's contract to the
    /// recipient for exactly the amount, from the sender when known)? Read-only.
    /// Used by the two-person closure tool (07 §9.32): the status call alone
    /// cannot tell a payout from someone's unrelated transaction for a hash the
    /// signing journal does not know. Only a network whose service offers the
    /// check answers; every other implementation keeps the default
    /// (<see cref="TransferVerifyOutcome.NotSupported"/>), which the tool treats
    /// as a refusal.
    /// </summary>
    Task<TransferVerifyResult> VerifyTransferAsync(
        TransferVerifyRequest request,
        CancellationToken cancellationToken) =>
        Task.FromResult(new TransferVerifyResult(TransferVerifyOutcome.NotSupported, null, "Not supported by this network's service."));

    /// <summary>
    /// T179 (⚠ PARA) — every successful transfer on chain with the request's
    /// token, sender, recipient and amount since a moment. TRON only: its
    /// service keeps no signing journal, so an earlier attempt can only be found
    /// here. Read-only. <c>null</c> = the chain could not be read completely, or
    /// the network's service has no such search; the caller must refuse.
    /// </summary>
    Task<TransferSearchResult?> SearchTransfersAsync(
        TransferSearchRequest request,
        CancellationToken cancellationToken) =>
        Task.FromResult<TransferSearchResult?>(null);

    /// <summary>
    /// T179 (⚠ PARA) — what the signing service remembers of one row, and
    /// whether its journal accounts for everything the sending account did.
    /// Ethereum only. Read-only. <c>null</c> = not answered; the caller must refuse.
    /// </summary>
    Task<SigningRecordResult?> ReadSigningRecordAsync(
        Guid blockchainTransactionId,
        string fromAddress,
        CancellationToken cancellationToken) =>
        Task.FromResult<SigningRecordResult?>(null);
}

/// <param name="Since">Transfers in older blocks are not looked at.</param>
public sealed record TransferSearchRequest(
    StablecoinType Token,
    string From,
    string To,
    decimal Amount,
    DateTime Since);

/// <param name="TxHashes">The matching transactions, lowercase.</param>
/// <param name="CompleteUntil">Time of the last irreversible block the search covers.</param>
public sealed record TransferSearchResult(
    IReadOnlyList<string> TxHashes,
    DateTime CompleteUntil);

/// <param name="Record">The row's latest signature; null = the journal holds none.</param>
/// <param name="JournalNextNonce">The nonce the journal would sign next.</param>
/// <param name="LatestNonce">The account's mined transaction count.</param>
/// <param name="PendingNonce">The same including the node's mempool.</param>
/// <param name="MissingNonces">Nonces used on chain that no journal record holds.</param>
public sealed record SigningRecordResult(
    SigningRecord? Record,
    int JournalNextNonce,
    int LatestNonce,
    int PendingNonce,
    int MissingNonces)
{
    /// <summary>The journal accounts for everything the account sent.</summary>
    public bool JournalIsComplete =>
        LatestNonce <= JournalNextNonce && PendingNonce <= JournalNextNonce && MissingNonces == 0;
}

/// <param name="Hashes">Every hash signed for it, lowercase (fee bumps included).</param>
/// <param name="NonceConflict">A transaction the service did not sign took its nonce.</param>
/// <param name="FinalAndReverted">One of the hashes is final on chain and reverted.</param>
public sealed record SigningRecord(
    IReadOnlyList<string> Hashes,
    bool NonceConflict,
    bool FinalAndReverted);

/// <param name="From">The account the tokens must leave; null = not checked.</param>
/// <param name="Amount">Exact amount (at most six decimals, never rounded).</param>
public sealed record TransferVerifyRequest(
    string TxHash,
    StablecoinType Token,
    string? From,
    string To,
    decimal Amount);

/// <param name="BlockNumber">The block the transaction is in, when the service found it.</param>
public sealed record TransferVerifyResult(
    TransferVerifyOutcome Outcome,
    long? BlockNumber,
    string? Message = null);

public enum TransferVerifyOutcome
{
    /// <summary>Successful transaction with exactly the expected Transfer log.</summary>
    Match,

    /// <summary>Succeeded, but no log moves the expected amount of the token to the recipient (from the sender).</summary>
    NoMatchingTransfer,

    /// <summary>The transaction reverted on chain.</summary>
    Reverted,

    /// <summary>The service's node does not know the hash.</summary>
    NotFound,

    /// <summary>The service could not answer (transport, 5xx, node down): not verified.</summary>
    Unavailable,

    /// <summary>The network's service has no such check; not verified.</summary>
    NotSupported,
}

/// <summary>
/// T158 (g) — the transfer a row expects on chain: the token contract, the
/// sender (deposit or hot wallet), the recipient and the exact amount
/// (08 §3.7.6 "Kesinleşme").
/// </summary>
public sealed record TransferStatusExpectation(
    string Contract,
    string FromAddress,
    string ToAddress,
    decimal Amount);

/// <param name="FeeCapUsd">
/// T152 — the fee cap of the row's network in USD
/// (<c>blockchain.ethereum.fee_cap_usd_per_transfer</c>, 08 §3.7.7) for a
/// SELLER_PAYOUT, a SWEEP and every refund type (refunds are capped too —
/// yönetici kararı 2026-10-18); null for a network without one (TRON). The
/// Ethereum service converts it with the live ETH price into the most the
/// signed transaction may cost (<c>gasLimit × maxFeePerGas</c>, per
/// transaction — yönetici kararı, T152 doğrulaması) and refuses to sign above
/// it (the send waits: <see cref="TransferBroadcastStatus.Deferred"/>).
/// </param>
/// <param name="FromHotWallet">
/// T158 (f) — a refund leaving the network's hot wallet (its deposit was swept,
/// 08 §3.7.6 "Kaynaklar"). Ethereum: the refund body says
/// <c>source: "HOT_WALLET"</c> and names no deposit. TRON (T220): it is sent
/// through the payout endpoint.
/// </param>
/// <param name="ReplacesRevertedTxHash">
/// T179 (⚠ PARA) — the row was opened again after this hash reverted on chain
/// (<c>OutboundRowRetry.PreviousTxHash</c>). Sent only to a network whose
/// service remembers row ids (Ethereum): without it the service answers the
/// same id with the old hash.
/// </param>
/// <param name="ExpectedFromAddress">
/// T179 (⚠ PARA, doğrulama tur 2) — a send from the hot wallet: the account the
/// row records as its sender. A service whose hot wallet is another one (the
/// two were not restarted together) signs nothing and answers "wait"
/// (<c>HOT_WALLET_MISMATCH</c>). Null = the backend does not know it; not checked.
/// </param>
public sealed record TransferBroadcastRequest(
    Guid BlockchainTransactionId,
    BlockchainTransactionType Type,
    StablecoinType Token,
    decimal Amount,
    string ToAddress,
    int? DepositIndex,
    string? DepositAddress,
    decimal? FeeCapUsd = null,
    bool FromHotWallet = false,
    string? ReplacesRevertedTxHash = null,
    string? ExpectedFromAddress = null);

/// <param name="PlatformSpendSun">
/// T160c düzeltme turu (F1) — TRON deposit sends (sweep, refunds, refund-fee
/// collection): the SUN this call cost the hot wallet — the TRX it sent the
/// deposit (activation, burn / Bandwidth top-up, fixed fallback) plus the fee
/// those sends burned (the service's <c>platformSpendSun</c>). Null for every
/// other send and when the service did not report it.
/// </param>
/// <param name="ServiceNotReached">
/// T172t (⚠ PARA) — the request provably never reached the service (no
/// connection was opened), so nothing can have been signed. A timeout or a
/// connection lost on the way is <b>not</b> this.
/// </param>
public sealed record TransferBroadcastResult(
    TransferBroadcastStatus Status,
    string? TxHash,
    string? ErrorCode,
    string? ErrorMessage,
    long? PlatformSpendSun = null,
    bool ServiceNotReached = false);

public enum TransferBroadcastStatus
{
    /// <summary>Sidecar broadcast the transaction; <c>TxHash</c> is non-null.</summary>
    Success,

    /// <summary>Sidecar returned 400 — bad request, do not retry.</summary>
    InvalidRequest,

    /// <summary>Sidecar 5xx / network / build / broadcast transient failure — caller retries.</summary>
    TransientFailure,

    /// <summary>
    /// T152 — the service refused to sign <i>for now</i> and nothing was signed:
    /// the network fee is above the platform's cap, no ETH price is available,
    /// or the sender has no ETH for gas (08 §3.7.7). The row stays PENDING
    /// without spending a retry and is asked again next minute; the 3-hour wait
    /// alarm is the service's (<c>ethereum-transfer-wait</c>).
    /// </summary>
    Deferred,
}

/// <param name="RealizedFeeSun">
/// TRX actually burned by the transfer, in SUN, straight from the chain
/// receipt. NULL until the sidecar can read it; legitimately <c>0</c> when the
/// transfer cost the sender nothing.
/// </param>
/// <param name="EnergyUsageTotal">Total Energy the call consumed.</param>
/// <param name="OriginEnergyUsage">
/// Energy the contract owner absorbed on the sender's behalf. A zero fee next
/// to a non-zero value here means the CONTRACT paid — not that the transfer
/// was free to arrange.
/// </param>
/// <param name="TxHash">
/// T152 — the hash the service reports for the transfer. On Ethereum a fee bump
/// re-signs the same nonce, so the transaction that enters the chain can carry
/// another hash than the one the row stored at broadcast; the confirmation job
/// records the reported one. Null when the service did not send one.
/// </param>
/// <param name="RealizedFeeWei">
/// T154 — Ethereum: what the transfer paid, in wei (receipt
/// <c>gasUsed × effectiveGasPrice</c>), parsed exactly from the service's
/// <c>realizedFeeWei</c> decimal string. NULL for TRON, and when the service
/// did not report a well-formed value.
/// </param>
/// <param name="PlatformSpendWei">
/// T160c düzeltme turu (F1) — Ethereum, final only: the ETH that left the
/// platform's wallets for the send, wei (deposit send: fuel value + fuel fee;
/// hot-wallet send: the receipt fee) — the service's <c>platformSpendWei</c>.
/// NULL when not reported or malformed.
/// </param>
/// <param name="NativePriceUsdt">
/// T160c düzeltme turu (F1) — final only: the native-asset/USDT price the
/// service reported with this read (<c>nativePriceUsdt</c>); the confirmation
/// job values the row's platform spend at it. NULL when absent, malformed or
/// not positive.
/// </param>
public sealed record TransferStatusResult(
    TransferStatusOutcome Outcome,
    long? BlockNumber,
    int? Confirmations,
    string? ContractRet,
    string? ErrorMessage,
    long? RealizedFeeSun = null,
    long? EnergyUsageTotal = null,
    long? OriginEnergyUsage = null,
    string? TxHash = null,
    decimal? RealizedFeeWei = null,
    decimal? PlatformSpendWei = null,
    decimal? NativePriceUsdt = null);

public enum TransferStatusOutcome
{
    /// <summary>Tx final by its network's rule (TRON `confirmations &gt;= 20`, Ethereum `finalized`) and on-chain result is SUCCESS.</summary>
    Confirmed,

    /// <summary>Tx solidified but the contract reverted/failed.</summary>
    Failed,

    /// <summary>Tx is broadcast but not yet finalized — keep polling.</summary>
    Pending,

    /// <summary>Sidecar unreachable / 5xx — caller retries on next tick.</summary>
    Unavailable,

    /// <summary>
    /// T158 (g) — final on chain, but the service could not tie the receipt to
    /// the row: a hash its journal does not hold whose Transfer log does not
    /// match the expectation (contractRet <c>UNKNOWN</c>). Fail closed: the row
    /// is neither CONFIRMED nor FAILED; it stays DETECTED and the service's
    /// <c>ethereum-transfer-status-unverified</c> alarm fires (DEPLOY_RUNBOOK §J).
    /// </summary>
    Unverified,

    /// <summary>
    /// T152 — the service answered about THIS transfer with a 4xx (unknown hash,
    /// nonce conflict, malformed hash). Row-specific: the confirmation job keeps
    /// asking about the network's other rows in the same run (only transport
    /// failures and 5xx end a network's turn).
    /// </summary>
    Rejected,
}
