namespace Skinora.Transactions.Application.PaymentAddresses;

/// <summary>
/// HTTP port over the blockchain sidecar's HD wallet derivation endpoint
/// (08 §3.2). Implementations translate transport failures into
/// <see cref="BlockchainSidecarStatus"/> so callers do not need to leak
/// <c>HttpClient</c>/<c>HttpResponseMessage</c> up the stack.
/// </summary>
public interface IBlockchainSidecarClient
{
    /// <summary>
    /// Derive a Tron deposit address for the given BIP-44 index. The
    /// allocator (.NET) owns index allocation and persistence; the sidecar
    /// only computes <c>m/44'/195'/0'/0/{index}</c> from the master mnemonic.
    /// </summary>
    Task<BlockchainSidecarDeriveResult> DeriveAddressAsync(
        int index,
        Guid transactionId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Register a deposit address for active payment monitoring (T71 —
    /// 08 §3.4). Called when the buyer's payment window opens, i.e. on the
    /// <c>ACCEPTED → SELLER_CONFIRMED</c> transition (T139), which is also
    /// the first moment the buyer is shown the address (02 §2.2 step 3).
    /// Idempotent on <c>request.Address</c>: a duplicate call returns
    /// <c>BlockchainSidecarStatus.Success</c> and leaves the sidecar's
    /// pagination cursors and dedup set untouched, so the per-minute
    /// re-arm sweep can call it unconditionally.
    /// </summary>
    Task<BlockchainSidecarStatus> StartMonitoringAsync(
        PaymentMonitorStartRequest request,
        CancellationToken cancellationToken);

    /// <summary>
    /// Drop a deposit address from active payment monitoring (T139). Two
    /// callers: the post-cancel handover (the address moves to the gradual
    /// cadence, and leaving the active monitor running would have two
    /// registries polling the same address), and the window-closed sweep
    /// once the deposit has been emptied (05 §3.3 sweep) or the transaction
    /// reached a terminal state. Idempotent: returns Success whether or not
    /// the address was being monitored.
    /// </summary>
    Task<BlockchainSidecarStatus> StopMonitoringAsync(
        string address,
        CancellationToken cancellationToken);

    /// <summary>
    /// Register a deposit address for post-cancel monitoring (T75 — 08 §3.4).
    /// Idempotent on <c>request.Address</c>: a duplicate call returns
    /// <c>BlockchainSidecarStatus.Success</c> without disturbing the
    /// sidecar's existing cursor/dedup state.
    /// </summary>
    Task<BlockchainSidecarStatus> StartPostCancelMonitoringAsync(
        PostCancelMonitorStartRequest request,
        CancellationToken cancellationToken);

    /// <summary>
    /// Drop a deposit address from post-cancel monitoring (manual admin
    /// stop, successful late refund, or transaction terminal cleanup —
    /// T75). Idempotent: returns Success whether or not the entry was
    /// being tracked.
    /// </summary>
    Task<BlockchainSidecarStatus> StopPostCancelMonitoringAsync(
        string address,
        CancellationToken cancellationToken);

    /// <summary>
    /// Snapshot the on-chain balances (TRX + every supported TRC-20 token)
    /// of the given Tron addresses (T76 — 05 §3.3). The sidecar captures
    /// the solid block height once per request and returns it alongside
    /// per-address token maps keyed by symbol (USDT / USDC / TRX).
    ///
    /// Returns <see cref="BlockchainSidecarBalancesResult.Unavailable"/>
    /// when the sidecar is unreachable, the response is malformed, or the
    /// upstream TronGrid call fails — callers (the reconciliation job)
    /// surface this as a missed snapshot rather than a false mismatch.
    /// </summary>
    Task<BlockchainSidecarBalancesResult> GetWalletBalancesAsync(
        IReadOnlyList<string> addresses,
        CancellationToken cancellationToken);

    /// <summary>
    /// Broadcast a hot-wallet → cold-wallet TRC-20 transfer (T77 — 05 §3.3
    /// admin manuel cold wallet transfer flow). The sidecar signs with the
    /// shared <c>HOT_WALLET_PRIVATE_KEY</c> and returns the transaction
    /// hash on success; the backend persists the
    /// <see cref="Skinora.Payments.Domain.Entities.ColdWalletTransfer"/>
    /// ledger row using that hash. Validation errors (missing config,
    /// invalid amount) surface as <see cref="BlockchainSidecarStatus.InvalidRequest"/>;
    /// transport / broadcast retries surface as
    /// <see cref="BlockchainSidecarStatus.Unavailable"/>. The admin-facing
    /// HotWalletService must not write the ledger row when the status is
    /// anything other than <see cref="BlockchainSidecarStatus.Success"/>.
    /// </summary>
    Task<BlockchainSidecarTransferResult> SendHotToColdTransferAsync(
        HotToColdTransferRequest request,
        CancellationToken cancellationToken);

    /// <summary>
    /// T157 — the service's own wallets as the service sees them (hot, fuel,
    /// cold). Only the Ethereum service answers: its fuel wallet's address is
    /// derived from its key and exists nowhere in the configuration, so the
    /// admin wallet screen has to ask. TRON has no fuel wallet and keeps the
    /// default (<see cref="BlockchainSidecarStatus.NotConfigured"/> = "not
    /// asked"), which also keeps every other implementation of this port
    /// untouched.
    /// </summary>
    Task<BlockchainSidecarPlatformWalletsResult> GetPlatformWalletsAsync(
        CancellationToken cancellationToken) =>
        Task.FromResult(BlockchainSidecarPlatformWalletsResult.NotAsked);

    /// <summary>
    /// T198 (08 §11.4, ⚠ PARA) — up to when each deposit's transfers were read
    /// and accepted by the backend. Never throws for a failed call: an address
    /// without a usable answer is <see cref="DepositMonitorState.Unreadable"/>,
    /// and everything but <see cref="DepositMonitorState.Ok"/> means "wait".
    /// Only the Ethereum service answers; TRON (T221) and every other
    /// implementation of this port keep the default, which waits.
    /// </summary>
    Task<MonitorProgressResult> ReadMonitorProgressAsync(
        IReadOnlyCollection<string> addresses,
        CancellationToken cancellationToken) =>
        Task.FromResult(MonitorProgressResult.Unreadable);

    /// <summary>
    /// T198 (08 §11.5, ⚠ PARA) — what is left of the signer's 24-hour cap, or
    /// <c>null</c> for "no room": no answer, not a 200, another network, stale
    /// or contradicting itself. Only the Ethereum service answers.
    /// </summary>
    Task<OutflowCapacity?> ReadOutflowCapacityAsync(CancellationToken cancellationToken) =>
        Task.FromResult<OutflowCapacity?>(null);
}

/// <summary>
/// Outcome of <see cref="IBlockchainSidecarClient.GetPlatformWalletsAsync"/>
/// (T157). Addresses are in the service's display form (Ethereum: EIP-55).
/// </summary>
public sealed record BlockchainSidecarPlatformWalletsResult(
    BlockchainSidecarStatus Status,
    string? HotWalletAddress,
    string? FuelWalletAddress,
    string? ColdWalletAddress)
{
    /// <summary>The network's service has no such call (TRON) or is not configured.</summary>
    public static readonly BlockchainSidecarPlatformWalletsResult NotAsked =
        new(BlockchainSidecarStatus.NotConfigured, null, null, null);

    public static readonly BlockchainSidecarPlatformWalletsResult Unavailable =
        new(BlockchainSidecarStatus.Unavailable, null, null, null);
}

/// <summary>
/// Input payload for the sidecar <c>POST /api/transfer/cold-wallet</c>
/// endpoint (T77 — 05 §3.3). <paramref name="ColdTransferId"/> is the
/// backend's pre-allocated <c>ColdWalletTransfer</c> row id, surfaced in
/// sidecar logs for correlation; the sidecar does not persist it.
/// </summary>
/// <param name="FeeCapUsd">
/// T157 — Ethereum: the platform's per-transfer fee cap in USD
/// (<c>blockchain.ethereum.fee_cap_usd_per_transfer</c>); the Ethereum service
/// refuses a cold-wallet transfer without one (08 §3.7.7) and waits when the
/// fee is above it. Null for TRON (not sent).
/// </param>
public sealed record HotToColdTransferRequest(
    Guid ColdTransferId,
    string ToColdAddress,
    string Amount,
    string Token,
    string? FeeCapUsd = null);

/// <summary>
/// Discriminated outcome of <see cref="IBlockchainSidecarClient.SendHotToColdTransferAsync"/>.
/// <c>TxHash</c> is populated only when <c>Status = Success</c>.
/// </summary>
/// <param name="Reason">
/// T157 — for <see cref="BlockchainSidecarStatus.Deferred"/>: the service's
/// reason code (<c>FEE_ABOVE_CAP</c>, <c>ETH_PRICE_UNAVAILABLE</c>,
/// <c>HOT_WALLET_GAS_LOW</c>, <c>JOURNAL_BEHIND_CHAIN</c> …).
/// </param>
public sealed record BlockchainSidecarTransferResult(
    BlockchainSidecarStatus Status,
    string? TxHash,
    string? Reason = null);

/// <summary>
/// Input payload for the sidecar <c>POST /api/monitor/start</c> endpoint
/// (T71). Mirrors the five fields <c>startMonitorHandler</c> requires —
/// omitting any of them yields 400 <c>INVALID_MONITOR_REQUEST</c> — plus the
/// <see cref="PaymentMonitorCadence"/> the address is polled at.
/// </summary>
public sealed record PaymentMonitorStartRequest(
    string Address,
    Guid PaymentAddressId,
    Guid TransactionId,
    string ExpectedContract,
    string ExpectedSymbol,
    PaymentMonitorCadence Cadence,
    /// <summary>T158 (h) — <c>PaymentAddress.MonitorFromBlock</c>; null on TRON / pre-T158 rows (not sent).</summary>
    long? WatchFromBlock = null);

/// <summary>
/// How often the sidecar polls one deposit address (T139-ActiveMonitorQuotaAlarm,
/// owner decision 2026-10-02 — 08 §3.4). Required on purpose: a caller that
/// forgot it would either spend the TronGrid quota the slow cadence exists to
/// save or slow a live payment window.
/// </summary>
public enum PaymentMonitorCadence
{
    /// <summary>The buyer's payment is awaited (<c>SELLER_CONFIRMED</c>) — every 3 s (05 §3.3).</summary>
    Payment,

    /// <summary>
    /// The payment is confirmed; the address only stays watched for a late
    /// second payment or an overpayment until the sweep empties it — every
    /// 15 min by default (sidecar <c>PAYMENT_HOLDING_POLLING_INTERVAL_MS</c>).
    /// </summary>
    Holding,
}

/// <summary>
/// Input payload for the sidecar <c>POST /api/monitor/post-cancel-start</c>
/// endpoint (T75). All timestamps are UTC.
/// </summary>
public sealed record PostCancelMonitorStartRequest(
    string Address,
    Guid PaymentAddressId,
    Guid TransactionId,
    string ExpectedContract,
    string ExpectedSymbol,
    DateTime CancelledAt,
    /// <summary>Recovery override — null when the cancel pipeline starts
    /// monitoring fresh. The startup recovery job passes the persisted
    /// <c>PaymentAddress.MonitoringStatus</c> here so the sidecar resumes
    /// at the same state instead of recomputing from <c>cancelledAt</c>.
    /// </summary>
    string? InitialState = null,
    DateTime? InitialStateExpiresAt = null,
    /// <summary>T158 (h) — <c>PaymentAddress.MonitorFromBlock</c>; null on TRON / pre-T158 rows (not sent).</summary>
    long? WatchFromBlock = null);

/// <summary>
/// Discriminated outcome — distinguishes a successful derivation (200) from
/// an unconfigured sidecar (503) or any other transport/upstream failure.
/// </summary>
public sealed record BlockchainSidecarDeriveResult(
    BlockchainSidecarStatus Status,
    string? Address,
    string? DerivationPath,
    /// <summary>
    /// T158 (h) — the block the service says the new deposit is watched from
    /// (its last finalized head); always set on a successful Ethereum derive,
    /// null on TRON.
    /// </summary>
    long? WatchFromBlock = null);

public enum BlockchainSidecarStatus
{
    /// <summary>Sidecar returned a success envelope (HTTP 200).</summary>
    Success,

    /// <summary>Sidecar reported <c>HD_WALLET_NOT_CONFIGURED</c> (HTTP 503).</summary>
    NotConfigured,

    /// <summary>Sidecar 4xx (validation) — caller surfaces to operator/log.</summary>
    InvalidRequest,

    /// <summary>Sidecar 5xx, transport failure, or timeout — caller retries.</summary>
    Unavailable,

    /// <summary>
    /// T157 — the Ethereum service did not sign <i>for now</i> (503 with
    /// <c>deferred</c>, or <c>JOURNAL_BEHIND_CHAIN</c>): nothing was signed and
    /// the caller may ask again later.
    /// </summary>
    Deferred,
}

/// <summary>
/// Per-address balance snapshot returned by <see cref="IBlockchainSidecarClient.GetWalletBalancesAsync"/>
/// (T76 — 05 §3.3). <c>Tokens</c> is keyed by symbol (USDT / USDC / TRX) and
/// holds the raw integer amount as reported by TronGrid (6 decimals for the
/// stablecoins, SUN for TRX). The caller converts to a comparable scale
/// (decimal at scale 6, see 09 §14.3) before subtracting against the ledger.
/// </summary>
public sealed record BlockchainSidecarAddressBalances(
    string Address,
    IReadOnlyDictionary<string, string> Tokens);

/// <summary>
/// Discriminated outcome of <see cref="IBlockchainSidecarClient.GetWalletBalancesAsync"/>.
/// </summary>
public sealed record BlockchainSidecarBalancesResult(
    BlockchainSidecarStatus Status,
    long? BlockNumber,
    IReadOnlyList<BlockchainSidecarAddressBalances>? Balances)
{
    public static readonly BlockchainSidecarBalancesResult Unavailable =
        new(BlockchainSidecarStatus.Unavailable, null, null);

    /// <summary>
    /// T229 — <see cref="Unavailable"/> because the service is not open yet:
    /// nothing listens at its address, or it has not read its first final block.
    /// An error of a service that answers is never this.
    /// </summary>
    public static readonly BlockchainSidecarBalancesResult NotReady =
        Unavailable with { ServiceNotReady = true };

    /// <summary>See <see cref="NotReady"/>.</summary>
    public bool ServiceNotReady { get; init; }
}
