using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.Payments.Domain.Entities;
using Skinora.Platform.Application.Wallets;
using Skinora.Platform.Domain.Entities;
using Skinora.Platform.Infrastructure.Configuration;
using Skinora.Realtime.Application;
using Skinora.Realtime.Application.Contracts;
using Skinora.Shared.Blockchain;
using Skinora.Shared.Domain.Seed;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Application.PaymentAddresses;
using Skinora.Transactions.Application.Reconciliation;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.API.Services.Reconciliation;

/// <summary>
/// Compares on-chain balances against the platform ledger (T76 — 05 §3.3).
///
/// <para>
/// Reconciliation runs once per day from the recurring
/// <see cref="ReconciliationJob"/>. Three scopes are compared:
/// </para>
/// <list type="bullet">
///   <item><b>DepositAddress</b> — every <see cref="PaymentAddress"/> whose
///   monitoring is still active. Expected = sum of CONFIRMED inflows minus
///   CONFIRMED outflows recorded in <see cref="BlockchainTransaction"/>.
///   T172f: an outflow belongs to the deposit by its on-chain sender
///   (<c>FromAddress</c> on the deposit's network), not only by
///   <c>PaymentAddressId</c> — refunds carry no <c>PaymentAddressId</c>
///   (<c>CK_BlockchainTransactions_Type_Outbound</c>).</item>
///   <item><b>HotWallet</b> — the address from
///   <see cref="IPlatformWalletAddressProvider"/> (<c>HOT_WALLET_ADDRESS</c>).
///   Expected = CONFIRMED SWEEP inflows minus outbound transfers and minus
///   hot→cold ledger transfers.</item>
///   <item><b>ColdWallet</b> — the address from
///   <see cref="IPlatformWalletAddressProvider"/> (<c>COLD_WALLET_ADDRESS</c>).
///   Expected = sum of <see cref="ColdWalletTransfer"/> inflows. MVP has no
///   cold→external outflow path.</item>
/// </list>
///
/// <para>
/// TRX is not reconciled; the platform has no TRX-denominated ledger.
/// Stablecoin scope is fixed at USDT + USDC per 08 §3.3 token allowlist.
/// T172f: a row counts toward the token it moves ON CHAIN — a row carrying a
/// contract (<c>ActualTokenAddress</c>: wrong token, spam) counts toward the
/// allowlisted token of that contract on the row's network, and not at all
/// when the contract is not allowlisted (spam, the Ethereum native-ETH
/// transfer log). <c>Token</c> of those rows is the EXPECTED stablecoin
/// (06 §3.8), not what moved.
/// </para>
///
/// <para>
/// Tolerance is zero (05 §3.3 financial calculation invariant). To avoid
/// false positives during in-flight payments, only <c>Status = CONFIRMED</c>
/// blockchain transactions count toward the expected total; pending /
/// detected rows are excluded so a payment mid-finalization does not show
/// up as a deposit "shortfall".
/// </para>
///
/// <para>
/// T180 (⚠ PARA) — every watched deposit is read, page by page in <c>Id</c>
/// order (05 §12.10, 08 §11.8); until T180 only the 98 oldest ones were. Each
/// chunk is compared with the ledger right after it is read (a long round
/// must not compare an early balance with a late ledger), but nothing leaves
/// the round — audit row, admin event, metric — before <b>every</b> page has
/// been read: a round cut short by a failed chunk, a cancellation or an
/// exception produces no mismatch. The job only reads the chain and the
/// ledger; it starts, stops or holds no payment.
/// </para>
/// </summary>
public sealed class ReconciliationService : IReconciliationService
{
    /// <summary>Deposit addresses read from the database per page (05 §12.10).</summary>
    public const int DepositPageSize = 98;

    /// <summary>The blockchain services accept at most 100 addresses per balances request (07).</summary>
    private const int MaxAddressesPerRequest = 100;

    /// <summary>Supported stablecoin tokens (08 §3.3 allowlist).</summary>
    public static readonly IReadOnlyList<StablecoinType> SupportedTokens =
    [
        StablecoinType.USDT,
        StablecoinType.USDC,
    ];

    /// <summary>
    /// TRC-20 token decimals — both USDT and USDC are 6 on Tron (08 §3.4).
    /// Raw uint values from TronGrid are divided by 10^6 before comparison.
    /// </summary>
    private const int TokenDecimals = 6;

    private static readonly decimal TokenScale = (decimal)Math.Pow(10, TokenDecimals);

    /// <summary>
    /// Deposit → hot wallet types, the hot wallet's inflow: the sale's
    /// <see cref="BlockchainTransactionType.SWEEP"/> and (T160c) the
    /// collection of withheld refund fees.
    /// </summary>
    private static readonly BlockchainTransactionType[] HotWalletInflowTypes =
    [
        BlockchainTransactionType.SWEEP,
        BlockchainTransactionType.REFUND_FEE_SWEEP,
    ];

    /// <summary>
    /// Outbound BlockchainTransaction types for the hot wallet — these are
    /// the on-chain transfers that draw the hot wallet down.
    /// <see cref="BlockchainTransactionType.SWEEP"/> is treated as an
    /// <i>inflow</i> for the hot wallet (deposit → hot).
    /// </summary>
    private static readonly BlockchainTransactionType[] HotWalletOutboundTypes =
    [
        BlockchainTransactionType.SELLER_PAYOUT,
        BlockchainTransactionType.BUYER_REFUND,
        BlockchainTransactionType.EXCESS_REFUND,
        BlockchainTransactionType.WRONG_TOKEN_REFUND,
        BlockchainTransactionType.LATE_PAYMENT_REFUND,
        BlockchainTransactionType.INCORRECT_AMOUNT_REFUND,
    ];

    /// <summary>
    /// Inbound BlockchainTransaction types at a deposit address — payments
    /// observed by the monitor (08 §3.4).
    /// </summary>
    private static readonly BlockchainTransactionType[] DepositInflowTypes =
    [
        BlockchainTransactionType.BUYER_PAYMENT,
        BlockchainTransactionType.WRONG_TOKEN_INCOMING,
        BlockchainTransactionType.SPAM_TOKEN_INCOMING,
    ];

    /// <summary>
    /// Deposit → hot wallet types: anchored to their source deposit by
    /// <c>PaymentAddressId</c> (<c>CK_BlockchainTransactions_Type_Sweep</c>,
    /// <c>…_RefundFeeSweep</c>) as well as by their sender.
    /// </summary>
    private static readonly BlockchainTransactionType[] DepositAnchoredOutflowTypes =
    [
        BlockchainTransactionType.SWEEP,
        BlockchainTransactionType.REFUND_FEE_SWEEP,
    ];

    /// <summary>
    /// Outbound BlockchainTransaction types at a deposit address — any
    /// transfer that leaves the deposit (sweep to hot, direct refund to
    /// the buyer when sweep has not yet happened, late refunds, ...).
    /// T172f: matched by the row's sender (<c>FromAddress</c> = the deposit,
    /// same network) — a refund after the sweep leaves the hot wallet and
    /// carries the hot wallet as its sender, so it never counts here.
    /// </summary>
    private static readonly BlockchainTransactionType[] DepositOutflowTypes =
    [
        BlockchainTransactionType.SWEEP,
        // T160c — collection of withheld refund fees (deposit → hot).
        BlockchainTransactionType.REFUND_FEE_SWEEP,
        BlockchainTransactionType.BUYER_REFUND,
        BlockchainTransactionType.EXCESS_REFUND,
        BlockchainTransactionType.WRONG_TOKEN_REFUND,
        BlockchainTransactionType.LATE_PAYMENT_REFUND,
        BlockchainTransactionType.INCORRECT_AMOUNT_REFUND,
    ];

    private readonly AppDbContext _db;
    private readonly IBlockchainServiceRegistry _services;
    private readonly INotificationRealtimePublisher _realtime;
    private readonly IPlatformWalletAddressProvider _walletAddresses;
    private readonly IReconciliationRunObserver _runObserver;
    private readonly IOutboxService _outbox;
    private readonly IStablecoinContractRegistry _contracts;
    private readonly TimeProvider _clock;
    private readonly ILogger<ReconciliationService> _logger;
    /// <summary>T180 — how a failed balance chunk is read again (none unless the host registers a policy).</summary>
    public ReconciliationChunkRetryPolicy ChunkRetry { get; }

    /// <summary>T229 — how long a service that is not open yet is waited for (not at all unless the host registers a policy).</summary>
    public ReconciliationReadinessPolicy Readiness { get; }

    public ReconciliationService(
        AppDbContext db,
        IBlockchainServiceRegistry services,
        INotificationRealtimePublisher realtime,
        IPlatformWalletAddressProvider walletAddresses,
        IReconciliationRunObserver runObserver,
        IOutboxService outbox,
        IStablecoinContractRegistry contracts,
        TimeProvider clock,
        ILogger<ReconciliationService> logger,
        ReconciliationChunkRetryPolicy? chunkRetry = null,
        ReconciliationReadinessPolicy? readiness = null)
    {
        _db = db;
        _services = services;
        _realtime = realtime;
        _walletAddresses = walletAddresses;
        _runObserver = runObserver;
        _outbox = outbox;
        _contracts = contracts;
        _clock = clock;
        _logger = logger;
        ChunkRetry = chunkRetry ?? ReconciliationChunkRetryPolicy.None;
        Readiness = readiness ?? ReconciliationReadinessPolicy.None;
    }

    /// <remarks>
    /// T148 — one pass per network that has a service (05 §3.3a): that
    /// network's deposits, hot and cold wallets, balances read from that
    /// network's service. A network whose service is down aborts only its own
    /// pass. With a single configured network the outcome is that pass's;
    /// with several, counts are summed and <c>BlockNumber</c> is null (block
    /// heights of different chains do not compare).
    /// T229 — a network whose service is not open yet is left for later, so it
    /// holds up no other network, and is tried again every
    /// <see cref="ReconciliationReadinessPolicy.Interval"/>. Nothing is reported
    /// meanwhile: the last stored result (T226) stands. After
    /// <see cref="ReconciliationReadinessPolicy.MaxWait"/> a closed service fails
    /// the network's round like any other error.
    /// </remarks>
    public async Task<ReconciliationOutcome> RunAsync(CancellationToken cancellationToken)
    {
        // T180 — how long the round takes (reconciliation-run-too-long alarm).
        using var run = _runObserver.BeginRun();
        var startedAt = _clock.GetUtcNow();
        var outcomes = new List<ReconciliationOutcome>();
        var waiting = _services.ConfiguredNetworks.ToList();
        for (var first = true; waiting.Count > 0; first = false)
        {
            if (!first) await Task.Delay(Readiness.Interval, _clock, cancellationToken);
            var mayWait = _clock.GetUtcNow() - startedAt < Readiness.MaxWait;
            var notReady = new List<BlockchainNetwork>();
            foreach (var network in waiting)
            {
                if (await RunForNetworkAsync(network, mayWait, cancellationToken) is { } outcome)
                    outcomes.Add(outcome);
                else
                    notReady.Add(network);
            }
            if (first && notReady.Count > 0)
            {
                _logger.LogInformation(
                    "Reconciliation waits for the blockchain service of {Networks}: not open yet; trying every {Interval} for {MaxWait}.",
                    string.Join(", ", notReady), Readiness.Interval, Readiness.MaxWait);
            }
            waiting = notReady;
        }

        return outcomes.Count switch
        {
            0 => new ReconciliationOutcome(0, false, false, 0, null),
            1 => outcomes[0],
            _ => new ReconciliationOutcome(
                outcomes.Sum(o => o.DepositAddressesChecked),
                outcomes.Any(o => o.HotWalletChecked),
                outcomes.Any(o => o.ColdWalletChecked),
                outcomes.Sum(o => o.MismatchCount),
                null),
        };
    }

    /// <returns>Null when the service is not open yet and <paramref name="mayWait"/>: nothing was read or reported.</returns>
    private async Task<ReconciliationOutcome?> RunForNetworkAsync(
        BlockchainNetwork network, bool mayWait, CancellationToken cancellationToken)
    {
        // Deployment configuration, not an admin-editable setting: the same
        // env var the signer pins its destinations to (05 §3.3, owner decision
        // 2026-09-16). Unset behaves exactly as the old "NONE" sentinel did.
        var wallets = _walletAddresses.For(network);
        var hotWallet = wallets.HotWalletAddress;
        var coldWallet = wallets.ColdWalletAddress;

        if (string.IsNullOrEmpty(hotWallet))
        {
            _logger.LogWarning(
                "Reconciliation skipping {Network} hot wallet scope: {Key} is unconfigured.",
                network, HotWalletKeyFor(network));
        }
        if (string.IsNullOrEmpty(coldWallet))
        {
            _logger.LogInformation(
                "Reconciliation skipping {Network} cold wallet scope: {Key} is unconfigured.",
                network, ColdWalletKeyFor(network));
        }

        // Collected in memory; written only after every page was read.
        var mismatches = new List<DetectedMismatch>();
        var depositsRead = 0;
        var depositMissing = 0;
        var hotChecked = false;
        var coldChecked = false;
        var anyTarget = false;
        long? lowestBlock = null;

        await foreach (var chunk in ReadTargetsInChunksAsync(network, hotWallet, coldWallet, cancellationToken))
        {
            // Only the round's first request may find the service "not open yet".
            mayWait = mayWait && !anyTarget;
            anyTarget = true;
            var snapshot = await ReadChunkAsync(network, chunk, mayWait, cancellationToken);
            if (snapshot.Status != BlockchainSidecarStatus.Success || snapshot.Balances is null)
            {
                // The balances client turns a cancelled request into "unavailable".
                cancellationToken.ThrowIfCancellationRequested();
                if (mayWait && snapshot.ServiceNotReady) return null;

                // T158 (i) — not a mismatch, but the network's books went unchecked
                // this round: the admin alarm (reconciliation-network-failed) sees it.
                _logger.LogError(
                    "Reconciliation of {Network} aborted: its service returned {Status} after {Deposits} deposit address(es) — this round did not check the network's balances (admin alarm). {UnrecordedMismatches} mismatch(es) found before that were not recorded.",
                    network, snapshot.Status, depositsRead, mismatches.Count);
                _runObserver.Report(network, succeeded: false);
                return new ReconciliationOutcome(0, false, false, 0, null);
            }

            if (snapshot.BlockNumber is { } block && (lowestBlock is null || block < lowestBlock))
            {
                lowestBlock = block;
            }

            // Canonical comparer (06 §1.4, T145): the sidecar may echo an EVM
            // address in a different letter case than the one stored/configured.
            // TRON base58 still compares exactly.
            var snapshotByAddress = snapshot.Balances
                .GroupBy(b => b.Address, BlockchainAddress.Comparer)
                .ToDictionary(g => g.Key, g => g.First().Tokens, BlockchainAddress.Comparer);
            var detectedAt = _clock.GetUtcNow().UtcDateTime;

            foreach (var target in chunk)
            {
                if (target.DepositId is not { } depositId) continue;
                depositsRead++;
                if (!snapshotByAddress.TryGetValue(target.Address, out var tokens))
                {
                    _logger.LogWarning(
                        "Reconciliation snapshot missing deposit address {Address}.", target.Address);
                    depositMissing++;
                    continue;
                }
                mismatches.AddRange(await CompareDepositAddressAsync(
                    network, depositId, target.Address, tokens,
                    snapshot.BlockNumber, detectedAt, cancellationToken));
            }

            if (!hotChecked
                && !string.IsNullOrEmpty(hotWallet)
                && snapshotByAddress.TryGetValue(hotWallet, out var hotTokens))
            {
                mismatches.AddRange(await CompareHotWalletAsync(
                    network, hotWallet, hotTokens, snapshot.BlockNumber, detectedAt, cancellationToken));
                hotChecked = true;
            }

            if (!coldChecked
                && !string.IsNullOrEmpty(coldWallet)
                && snapshotByAddress.TryGetValue(coldWallet, out var coldTokens))
            {
                mismatches.AddRange(await CompareColdWalletAsync(
                    coldWallet, coldTokens, snapshot.BlockNumber, detectedAt, cancellationToken));
                coldChecked = true;
            }
        }

        if (!anyTarget)
        {
            _logger.LogInformation(
                "Reconciliation run skipped — no active deposit addresses and no wallet settings configured.");
            return new ReconciliationOutcome(0, false, false, 0, null);
        }

        // Every page was read: only now does the round have a result.
        _runObserver.Report(network, succeeded: true);
        foreach (var mismatch in mismatches)
        {
            await RecordMismatchAsync(mismatch, cancellationToken);
        }

        var depositMismatches = mismatches.Count(m => m.Scope == ReconciliationScope.DepositAddress);
        var hotMismatches = mismatches.Count(m => m.Scope == ReconciliationScope.HotWallet);
        var coldMismatches = mismatches.Count(m => m.Scope == ReconciliationScope.ColdWallet);

        // T165 kapanış (yeniden doğrulama Y2, ⚠ PARA): a deposit address the
        // snapshot left out was NOT compared. A balanced count over the rest is
        // not "the deposit scope is balanced" — reporting 0 would resolve a
        // mismatch that may still stand at the missing address. Report the scope
        // only when it was compared in full, or when it found mismatches anyway
        // (a positive count can only keep the alarm firing).
        int? depositReported = depositMissing == 0 || depositMismatches > 0
            ? depositMismatches
            : null;
        if (depositMissing > 0)
        {
            _logger.LogWarning(
                "Reconciliation of {Network}: {Missing} deposit address(es) missing from the snapshot — the deposit scope is {Reported} this round.",
                network, depositMissing,
                depositReported is null ? "not reported (previous value kept)" : "reported with the mismatches found");
        }

        await ReportMismatchesAsync(
            network,
            depositReported,
            hotChecked ? hotMismatches : null,
            coldChecked ? coldMismatches : null,
            _clock.GetUtcNow().UtcDateTime,
            cancellationToken);

        if (mismatches.Count == 0)
        {
            _logger.LogInformation(
                "Reconciliation run complete: {Deposits} deposit address(es) + hot:{Hot} + cold:{Cold} all balanced (block {Block}).",
                depositsRead, hotChecked, coldChecked, lowestBlock);
        }
        else
        {
            _logger.LogWarning(
                "Reconciliation run complete with {MismatchCount} mismatch(es) across {Deposits} deposit address(es) + hot:{Hot} + cold:{Cold} (block {Block}).",
                mismatches.Count, depositsRead, hotChecked, coldChecked, lowestBlock);
        }

        return new ReconciliationOutcome(
            depositsRead,
            hotChecked,
            coldChecked,
            mismatches.Count,
            lowestBlock);
    }

    /// <summary>
    /// T180 — every address of the round in request-sized chunks: the watched
    /// deposits page by page in <c>Id</c> order, then the hot and cold wallets.
    /// The cursor is the last <c>Id</c> read, not an offset: a deposit created
    /// or stopped during the round neither shifts the pages nor makes an
    /// address appear twice or be skipped. A deposit created during the round
    /// is read when its <c>Id</c> sorts after the cursor, otherwise by the next
    /// daily round. Chunks run across page borders, so a page of 98 does not
    /// leave a short request behind.
    /// </summary>
    private async IAsyncEnumerable<IReadOnlyList<ReadTarget>> ReadTargetsInChunksAsync(
        BlockchainNetwork network,
        string? hotWallet,
        string? coldWallet,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var chunkSize = BlockchainNetworkPolicy.For(network).BalanceSnapshotChunkSize ?? MaxAddressesPerRequest;
        var pending = new List<ReadTarget>(chunkSize);

        Guid? cursor = null;
        while (true)
        {
            var query = _db.Set<PaymentAddress>()
                .AsNoTracking()
                .IgnoreQueryFilters()
                .Where(pa => !pa.IsDeleted
                    && pa.MonitoringStatus != MonitoringStatus.STOPPED
                    && pa.Network == network);
            if (cursor is { } last)
            {
                query = query.Where(pa => pa.Id.CompareTo(last) > 0);
            }

            var page = await query
                .OrderBy(pa => pa.Id)
                .Select(pa => new { pa.Id, pa.Address })
                .Take(DepositPageSize)
                .ToListAsync(cancellationToken);

            foreach (var deposit in page)
            {
                pending.Add(new ReadTarget(deposit.Address, deposit.Id));
                if (pending.Count < chunkSize) continue;
                yield return pending;
                pending = new List<ReadTarget>(chunkSize);
            }

            if (page.Count < DepositPageSize) break;
            cursor = page[^1].Id;
        }

        var wallets = new List<string>(2);
        if (!string.IsNullOrEmpty(hotWallet)) wallets.Add(hotWallet);
        if (!string.IsNullOrEmpty(coldWallet) && !BlockchainAddress.AreEqual(coldWallet, hotWallet))
        {
            wallets.Add(coldWallet);
        }
        foreach (var wallet in wallets)
        {
            pending.Add(new ReadTarget(wallet, DepositId: null));
            if (pending.Count < chunkSize) continue;
            yield return pending;
            pending = new List<ReadTarget>(chunkSize);
        }

        if (pending.Count > 0) yield return pending;
    }

    /// <summary>
    /// T158 (i) — one balance request of the network's
    /// <see cref="BlockchainNetworkPolicy.BalanceSnapshotChunkSize"/> (Ethereum
    /// 10; TRON 10 since T172k — two TronGrid round trips per unswept deposit). The Ethereum service paces its reads through a
    /// 200 CU/s pacer it shares with the payment scanner and its 6-hourly
    /// reconciliation, interleaved per call: an address is 3 calls (72 CU),
    /// each waiting at most one scanner <c>eth_getLogs</c> (60 CU) and one
    /// reconciliation call (≤ 26 CU), so 3 × (60 + 26) + 72 = 330 CU = 1.65 s
    /// worst case per address — so 1 request for every deposit cannot finish
    /// in any fixed budget. A 10-address chunk takes up to ≈ 16.5 s (12.5 s
    /// measured with the scanner only), and each request runs under the 30-s
    /// chain-read budget, not the 10-s wallet one
    /// (<see cref="HttpBlockchainSidecarClient.GetWalletBalancesAsync"/>); the
    /// T158 chunk of 20 (≈ 33 s worst case) ran on the 10-s client (T158
    /// doğrulaması, bulgu (i)).
    /// <para>
    /// T180 (08 §11.8) — a chunk that fails is read again up to
    /// <see cref="ReconciliationChunkRetryPolicy.MaxRetries"/> times, spaced by
    /// <see cref="ReconciliationChunkRetryPolicy.Delay"/>. One that still fails
    /// fails the network's round — a partial snapshot would leave the missing
    /// addresses unchecked without saying so.
    /// </para>
    /// </summary>
    private async Task<BlockchainSidecarBalancesResult> ReadChunkAsync(
        BlockchainNetwork network, IReadOnlyList<ReadTarget> chunk, bool mayWait, CancellationToken cancellationToken)
    {
        var addresses = chunk.Select(t => t.Address).ToList();
        var sidecar = _services.Sidecar(network);
        for (var attempt = 0; ; attempt++)
        {
            var result = await sidecar.GetWalletBalancesAsync(addresses, cancellationToken);
            if (result.Status == BlockchainSidecarStatus.Success && result.Balances is not null)
            {
                return result;
            }
            if (mayWait && result.ServiceNotReady) return result; // RunAsync tries the network again
            if (attempt >= ChunkRetry.MaxRetries)
            {
                _logger.LogWarning(
                    "Reconciliation of {Network}: a balance chunk of {Count} address(es) returned {Status} on attempt {Attempt} — the round is abandoned.",
                    network, addresses.Count, result.Status, attempt + 1);
                return result;
            }
            _logger.LogWarning(
                "Reconciliation of {Network}: a balance chunk of {Count} address(es) returned {Status} on attempt {Attempt}; reading it again in {Delay}.",
                network, addresses.Count, result.Status, attempt + 1, ChunkRetry.Delay);
            await Task.Delay(ChunkRetry.Delay, _clock, cancellationToken);
        }
    }

    /// <summary>
    /// T165 — the round's mismatches leave the panel (05 §3.3 "admin'e critical
    /// alert"). Until T165 a mismatch was an AuditLog row, a warning log line and
    /// a SignalR banner for whoever had the admin panel open — nothing reached
    /// Telegram or e-mail. Two independent paths now:
    /// <list type="number">
    ///   <item>the metric (<see cref="IReconciliationRunObserver.ReportMismatches"/>)
    ///   → the <c>reconciliation-mismatch</c> money alarm to the operator's
    ///   Telegram chat and e-mail; "resolved" when a later round of the scope
    ///   is balanced. Reported first: it needs no database.</item>
    ///   <item>one <see cref="ReconciliationMismatchAdminAlertEvent"/> per network
    ///   round with mismatches → <c>ADMIN_RECONCILIATION_MISMATCH</c> in every
    ///   admin's inbox and on each admin's connected channels. Daily while the
    ///   books stay apart, which doubles as the reminder.</item>
    /// </list>
    /// A scope the round did not compare (null) reports nothing; see
    /// <see cref="IReconciliationRunObserver.ReportMismatches"/>.
    /// </summary>
    private async Task ReportMismatchesAsync(
        BlockchainNetwork network,
        int? depositMismatches,
        int? hotMismatches,
        int? coldMismatches,
        DateTime detectedAt,
        CancellationToken cancellationToken)
    {
        if (depositMismatches is { } deposit)
        {
            _runObserver.ReportMismatches(network, ReconciliationScope.DepositAddress, deposit);
        }
        if (hotMismatches is { } hot)
        {
            _runObserver.ReportMismatches(network, ReconciliationScope.HotWallet, hot);
        }
        if (coldMismatches is { } cold)
        {
            _runObserver.ReportMismatches(network, ReconciliationScope.ColdWallet, cold);
        }

        var total = (depositMismatches ?? 0) + (hotMismatches ?? 0) + (coldMismatches ?? 0);
        if (total == 0) return;

        await _outbox.PublishAsync(
            new ReconciliationMismatchAdminAlertEvent(
                EventId: Guid.NewGuid(),
                Network: network.ToString(),
                MismatchCount: total,
                DepositAddressMismatches: depositMismatches ?? 0,
                HotWalletMismatches: hotMismatches ?? 0,
                ColdWalletMismatches: coldMismatches ?? 0,
                OccurredAt: detectedAt),
            cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
    }

    private static string HotWalletKeyFor(BlockchainNetwork network) =>
        network == BlockchainNetwork.TRON
            ? EnvPlatformWalletAddressProvider.HotWalletConfigurationKey
            : EnvPlatformWalletAddressProvider.EthereumHotWalletConfigurationKey;

    private static string ColdWalletKeyFor(BlockchainNetwork network) =>
        network == BlockchainNetwork.TRON
            ? EnvPlatformWalletAddressProvider.ColdWalletConfigurationKey
            : EnvPlatformWalletAddressProvider.EthereumColdWalletConfigurationKey;

    /// <remarks>
    /// T172f (⚠ PARA) — the deposit's ledger is every CONFIRMED row of the
    /// deposit's network that moved tokens into or out of this address:
    /// <list type="bullet">
    ///   <item>inflows by <c>PaymentAddressId</c> (the webhook writes it on
    ///   every inbound row; 06 §3.8 CHECKs);</item>
    ///   <item>outflows by their on-chain sender — <c>FromAddress</c> equal to
    ///   the deposit, on the same network. The dispatcher writes the sender
    ///   before it signs (the deposit, or the hot wallet for a refund after the
    ///   sweep — 06 §3.8 <c>FromAddress</c>); <c>RefundFeeSweepQueueJob</c>
    ///   already attributes withheld refund fees to the deposit the same way.
    ///   Refunds cannot be matched by <c>PaymentAddressId</c>: the Outbound
    ///   CHECK requires it NULL, which is why, until T172f, every refund from a
    ///   deposit was missing here and each refunded deposit raised a nightly
    ///   false mismatch (T172 prova, 2026-12-04/05).</item>
    ///   <item>sweeps and refund-fee collections also by <c>PaymentAddressId</c>
    ///   (rows written before their sender was).</item>
    /// </list>
    /// Each row is read once (one WHERE), so a sweep matched both ways is not
    /// counted twice. The address parameter goes through the column's
    /// canonical converter (06 §1.4): an EVM address is lowercased whatever
    /// case it was written in, a TRON base58 address is passed as is. The
    /// comparison itself runs in SQL under the column's default collation,
    /// i.e. case-insensitively for TRON too; harmless, because
    /// <c>UQ (Network, Address)</c> under the same collation and base58check
    /// both rule out two deposits differing only in letter case.
    /// </remarks>
    private async Task<IReadOnlyList<DetectedMismatch>> CompareDepositAddressAsync(
        BlockchainNetwork network,
        Guid paymentAddressId,
        string address,
        IReadOnlyDictionary<string, string> onChainTokens,
        long? blockNumber,
        DateTime detectedAt,
        CancellationToken cancellationToken)
    {
        var ledgerRows = await _db.Set<BlockchainTransaction>()
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Where(bx => bx.Status == BlockchainTransactionStatus.CONFIRMED
                         && bx.Network == network
                         && ((bx.PaymentAddressId == paymentAddressId
                                 && (DepositInflowTypes.Contains(bx.Type)
                                     || DepositAnchoredOutflowTypes.Contains(bx.Type)))
                             || (bx.FromAddress == address
                                 && DepositOutflowTypes.Contains(bx.Type))))
            .GroupBy(bx => new { bx.Type, bx.Token, bx.ActualTokenAddress })
            .Select(g => new LedgerGroupRow(
                g.Key.Type, g.Key.Token, g.Key.ActualTokenAddress, g.Sum(x => x.Amount)))
            .ToListAsync(cancellationToken);

        var expectedByToken = ComputeSignedExpected(
            ToChainTokens(network, ledgerRows),
            inflowTypes: DepositInflowTypes,
            outflowTypes: DepositOutflowTypes);

        return Compare(
            ReconciliationScope.DepositAddress, address, expectedByToken, onChainTokens, blockNumber, detectedAt);
    }

    private async Task<IReadOnlyList<DetectedMismatch>> CompareHotWalletAsync(
        BlockchainNetwork network,
        string hotWallet,
        IReadOnlyDictionary<string, string> onChainTokens,
        long? blockNumber,
        DateTime detectedAt,
        CancellationToken cancellationToken)
    {
        // T172c (⚠ PARA) — a seller payout only ever leaves the network's hot
        // wallet, but before T172c nothing wrote its FromAddress: those rows
        // (and a payout sent while the hot wallet address was unconfigured)
        // carry an empty sender. They are still this network's hot-wallet
        // outflow, so an empty-sender payout counts here — on its own network
        // only (an address cannot tell the network of an empty sender, the
        // Network column does). Every other type is still matched by address.
        var ledgerRows = await _db.Set<BlockchainTransaction>()
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Where(bx => bx.Status == BlockchainTransactionStatus.CONFIRMED
                         && ((bx.ToAddress == hotWallet && HotWalletInflowTypes.Contains(bx.Type))
                             || (bx.FromAddress == hotWallet
                                 && HotWalletOutboundTypes.Contains(bx.Type))
                             || (bx.Type == BlockchainTransactionType.SELLER_PAYOUT
                                 && bx.Network == network
                                 && bx.FromAddress == "")))
            .GroupBy(bx => new { bx.Type, bx.Token, bx.ActualTokenAddress })
            .Select(g => new LedgerGroupRow(
                g.Key.Type, g.Key.Token, g.Key.ActualTokenAddress, g.Sum(x => x.Amount)))
            .ToListAsync(cancellationToken);

        // T172f — a wrong-token refund after the sweep moves the token that
        // arrived (USDC), not the expected one in Token (06 §3.8).
        var expectedByToken = ComputeSignedExpected(
            ToChainTokens(network, ledgerRows),
            inflowTypes: HotWalletInflowTypes,
            outflowTypes: HotWalletOutboundTypes);

        // Subtract every hot→cold transfer recorded in the ColdWalletTransfer
        // ledger. The cold scope below adds these back as inflow so the two
        // checks remain consistent.
        var coldTransfers = await _db.Set<ColdWalletTransfer>()
            .AsNoTracking()
            .Where(ct => ct.FromAddress == hotWallet)
            .GroupBy(ct => ct.Token)
            .Select(g => new { Token = g.Key, Total = g.Sum(x => x.Amount) })
            .ToListAsync(cancellationToken);
        foreach (var row in coldTransfers)
        {
            expectedByToken.TryGetValue(row.Token, out var current);
            expectedByToken[row.Token] = current - row.Total;
        }

        return Compare(
            ReconciliationScope.HotWallet, hotWallet, expectedByToken, onChainTokens, blockNumber, detectedAt);
    }

    private async Task<IReadOnlyList<DetectedMismatch>> CompareColdWalletAsync(
        string coldWallet,
        IReadOnlyDictionary<string, string> onChainTokens,
        long? blockNumber,
        DateTime detectedAt,
        CancellationToken cancellationToken)
    {
        var inflow = await _db.Set<ColdWalletTransfer>()
            .AsNoTracking()
            .Where(ct => ct.ToAddress == coldWallet)
            .GroupBy(ct => ct.Token)
            .Select(g => new { Token = g.Key, Total = g.Sum(x => x.Amount) })
            .ToListAsync(cancellationToken);

        var expectedByToken = new Dictionary<StablecoinType, decimal>();
        foreach (var row in inflow)
        {
            expectedByToken[row.Token] = row.Total;
        }

        return Compare(
            ReconciliationScope.ColdWallet, coldWallet, expectedByToken, onChainTokens, blockNumber, detectedAt);
    }

    /// <summary>Tolerance zero (05 §3.3). Pure: records nothing.</summary>
    private static IReadOnlyList<DetectedMismatch> Compare(
        ReconciliationScope scope,
        string address,
        Dictionary<StablecoinType, decimal> expectedByToken,
        IReadOnlyDictionary<string, string> onChainTokens,
        long? blockNumber,
        DateTime detectedAt)
    {
        var found = new List<DetectedMismatch>();
        foreach (var token in SupportedTokens)
        {
            expectedByToken.TryGetValue(token, out var expected);
            var actual = ReadOnChainAmount(onChainTokens, token);
            if (expected == actual) continue;
            found.Add(new DetectedMismatch(scope, address, token, expected, actual, blockNumber, detectedAt));
        }
        return found;
    }

    private async Task RecordMismatchAsync(DetectedMismatch mismatch, CancellationToken cancellationToken)
    {
        var (scope, address, token, expected, actual, blockNumber, detectedAt) = mismatch;
        var scopeLabel = scope.ToString();
        var tokenLabel = token.ToString();
        var delta = actual - expected;

        var payloadJson = JsonSerializer.Serialize(new
        {
            token = tokenLabel,
            expected = expected.ToString(CultureInfo.InvariantCulture),
            actual = actual.ToString(CultureInfo.InvariantCulture),
            delta = delta.ToString(CultureInfo.InvariantCulture),
            blockNumber,
        });

        var audit = new AuditLog
        {
            UserId = null,
            ActorId = SeedConstants.SystemUserId,
            ActorType = ActorType.SYSTEM,
            Action = AuditAction.RECONCILIATION_MISMATCH,
            EntityType = scopeLabel,
            EntityId = address,
            OldValue = expected.ToString(CultureInfo.InvariantCulture),
            NewValue = payloadJson,
            CreatedAt = detectedAt,
        };
        _db.Set<AuditLog>().Add(audit);
        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogWarning(
            "Reconciliation mismatch scope={Scope} address={Address} token={Token} expected={Expected} actual={Actual} delta={Delta} block={Block}",
            scopeLabel, address, tokenLabel, expected, actual, delta, blockNumber);

        await _realtime.PublishAdminReconciliationMismatchAsync(
            new NotificationRealtimePayloads.AdminReconciliationMismatch(
                Scope: scopeLabel,
                Address: address,
                Token: tokenLabel,
                Expected: expected,
                Actual: actual,
                Delta: delta,
                BlockNumber: blockNumber,
                DetectedAt: detectedAt),
            cancellationToken);
    }

    /// <summary>One address of the round; <paramref name="DepositId"/> null = hot / cold wallet.</summary>
    private sealed record ReadTarget(string Address, Guid? DepositId);

    /// <summary>A difference found while reading, held until the network's round is complete.</summary>
    private sealed record DetectedMismatch(
        ReconciliationScope Scope,
        string Address,
        StablecoinType Token,
        decimal Expected,
        decimal Actual,
        long? BlockNumber,
        DateTime DetectedAt);

    private static decimal ReadOnChainAmount(
        IReadOnlyDictionary<string, string> tokens, StablecoinType token)
    {
        if (!tokens.TryGetValue(token.ToString(), out var raw)
            || string.IsNullOrWhiteSpace(raw))
        {
            return 0m;
        }
        if (!decimal.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rawValue))
        {
            return 0m;
        }
        // 6-decimal tokens (USDT/USDC) — truncate at scale 6 (09 §14.3).
        return Math.Round(rawValue / TokenScale, TokenDecimals, MidpointRounding.ToZero);
    }

    private static Dictionary<StablecoinType, decimal> ComputeSignedExpected(
        IEnumerable<LedgerSummaryRow> ledgerRows,
        IReadOnlyList<BlockchainTransactionType> inflowTypes,
        IReadOnlyList<BlockchainTransactionType> outflowTypes)
    {
        var expected = new Dictionary<StablecoinType, decimal>();
        foreach (var row in ledgerRows)
        {
            var sign = inflowTypes.Contains(row.Type)
                ? 1m
                : outflowTypes.Contains(row.Type)
                    ? -1m
                    : 0m;
            if (sign == 0m) continue;

            expected.TryGetValue(row.Token, out var current);
            expected[row.Token] = current + (row.Total * sign);
        }
        return expected;
    }

    /// <summary>
    /// T172f (⚠ PARA) — the token each ledger group moved on chain. A row with
    /// no contract (<c>ActualTokenAddress</c> NULL: payments, refunds, sweeps,
    /// payouts) moved its <c>Token</c>. A row with a contract (wrong token,
    /// spam, and their refunds) moved the allowlisted token of that contract on
    /// <paramref name="network"/>; a contract that is not allowlisted — a spam
    /// token, or the Ethereum native-ETH transfer log of emitter
    /// <c>0xff…fe</c> — moved neither USDT nor USDC and is left out (its
    /// <c>Token</c> is only the EXPECTED stablecoin, 06 §3.8).
    /// </summary>
    private IEnumerable<LedgerSummaryRow> ToChainTokens(
        BlockchainNetwork network, IEnumerable<LedgerGroupRow> groups)
    {
        foreach (var group in groups)
        {
            var chainToken = group.ActualTokenAddress is null
                ? group.Token
                : _contracts.ResolveByContract(network, group.ActualTokenAddress);
            if (chainToken is null) continue;
            yield return new LedgerSummaryRow(group.Type, chainToken.Value, group.Total);
        }
    }

    /// <summary>
    /// EF-projected ledger group — (Type, Token, ActualTokenAddress, Total)
    /// per CONFIRMED BlockchainTransaction group, before the chain token is
    /// resolved (<see cref="ToChainTokens"/>).
    /// </summary>
    private sealed record LedgerGroupRow(
        BlockchainTransactionType Type,
        StablecoinType Token,
        string? ActualTokenAddress,
        decimal Total);

    /// <summary>
    /// Ledger summary in chain terms — (Type, chain token, Total).
    /// </summary>
    private sealed record LedgerSummaryRow(
        BlockchainTransactionType Type,
        StablecoinType Token,
        decimal Total);
}
