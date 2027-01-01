using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Skinora.Platform.Application.Wallets;
using Skinora.Shared.Blockchain;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Notifications;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.PaymentAddresses;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Transactions.Application.Transfers;

/// <summary>
/// Per-minute Hangfire job that drains the outbound-transfer queue
/// (T73, 08 §3.3, 05 §3.3). Picks up PENDING <c>BlockchainTransaction</c>
/// rows of outbound type (SELLER_PAYOUT / *_REFUND) and asks the blockchain
/// sidecar to broadcast them.
///
/// <para>
/// Retry strategy: a transient sidecar failure increments
/// <c>RetryCount</c> and stamps <c>NextAttemptAt</c> with the configured
/// backoff. When the policy is exhausted the row is flipped to
/// <c>FAILED</c> and <see cref="TransferDispatchFailedEvent"/> is published
/// for admin alerting.
/// </para>
///
/// <para>
/// T172t (⚠ PARA) — on a network whose service does not remember row ids
/// (TRON) a payout or refund is retried only when the answer proves nothing was
/// signed; after any other failure, or a crash during the send, the row is
/// <c>FAILED</c> at once and a person looks at the chain
/// (<see cref="SingleAttemptSends"/>).
/// </para>
///
/// <para>
/// State validation (09 §13.3 job-handler pattern): each row is re-read
/// inside the loop so a concurrent admin action (force-cancel, manual
/// retry) cannot be overwritten by a stale dispatcher tick.
/// </para>
///
/// <para>
/// One tick at a time (<see cref="DisableConcurrentExecutionAttribute"/>). A
/// deposit-sourced broadcast now takes several blocks on the sidecar (08 §3.3
/// — every resource step waits for its block), so a batch outlives the
/// one-minute cadence. The re-read above cannot close the overlap: two ticks
/// can both read a row as PENDING before either writes, and both would run the
/// sidecar flow — activation, delegation and transfer — for the same deposit.
/// </para>
/// </summary>
public sealed class OutgoingTransferDispatchJob
{
    public const string RecurringJobId = "outgoing-transfer-dispatch";

    /// <summary>Cron — every minute. Mirrors <c>EnsurePaymentAddressJob.Cron</c>.</summary>
    public const string Cron = "* * * * *";

    /// <summary>
    /// Distributed-lock acquisition timeout for
    /// <see cref="DisableConcurrentExecutionAttribute"/>. Shorter than the
    /// one-minute cadence so a tick that cannot get the lock gives up before
    /// the next one fires (same rationale as <c>SweepQueueJob</c>).
    /// </summary>
    public const int ConcurrencyLockTimeoutSeconds = 50;

    /// <summary>
    /// Maximum rows processed per tick. The 1-minute cadence keeps a 100-row
    /// burst at well under the sidecar's 10 RPS budget (08 §3.1).
    /// </summary>
    public const int BatchSize = 20;

    /// <summary>
    /// T152 — how soon a row the service deferred (fee above the cap, no ETH
    /// price, no gas — 08 §3.7.7) is asked again. Matches the job cadence: the
    /// send goes out on the first tick after the fee falls under the cap.
    /// </summary>
    public static readonly TimeSpan DeferredRetryDelay = TimeSpan.FromMinutes(1);

    /// <summary>
    /// T220 (⚠ PARA) — how long a refund may wait for its deposit's sweep before
    /// the money alarm, on a network without an oldest-pending-row alarm (TRON,
    /// where a sweep is final in about a minute). A sweep whose transaction the
    /// chain dropped never becomes final, and the refund would wait unseen.
    /// </summary>
    public static readonly TimeSpan SweepWaitAlarmAfter = TimeSpan.FromHours(1);

    /// <summary>T220 — money alarm kind (<see cref="IAdminMoneyAlarmObserver"/>).</summary>
    public const string SweepWaitAlarmKind = "refund-waits-for-sweep";

    /// <summary>
    /// T226 (⚠ PARA) — money alarm kind: the TRON service signs with another hot
    /// wallet than the one this backend wrote on the row. Nothing leaves until a
    /// person acts, and TRON has no oldest-pending-row alarm to say so
    /// (Ethereum: <c>outbound-transfer-stuck</c>).
    /// </summary>
    public const string TronWalletMismatchAlarmKind = "tron-hot-wallet-mismatch";

    /// <summary>The chain service's refusal behind <see cref="TronWalletMismatchAlarmKind"/> (08 §3.7.7).</summary>
    private const string WalletMismatchCode = "HOT_WALLET_MISMATCH";

    private static readonly BlockchainTransactionType[] OutboundTypes =
    [
        BlockchainTransactionType.SELLER_PAYOUT,
        BlockchainTransactionType.BUYER_REFUND,
        BlockchainTransactionType.EXCESS_REFUND,
        BlockchainTransactionType.WRONG_TOKEN_REFUND,
        BlockchainTransactionType.INCORRECT_AMOUNT_REFUND,
        BlockchainTransactionType.LATE_PAYMENT_REFUND,
        // WP3 — deposit → hot wallet sweep. Reuses the non-SELLER_PAYOUT
        // source-resolution branch below (deposit index/address from the
        // sibling BUYER_PAYMENT row); BuildRequest routes it to the sidecar's
        // /api/transfer/sweep endpoint (HttpBlockchainTransferClient).
        BlockchainTransactionType.SWEEP,
        // T160c — collection of withheld refund fees: the same deposit →
        // hot wallet send as a SWEEP, through the same endpoint.
        BlockchainTransactionType.REFUND_FEE_SWEEP,
    ];

    private readonly AppDbContext _db;
    private readonly IActiveDisputeReader _disputes;
    private readonly IBlockchainServiceRegistry _services;
    private readonly IBlockchainNetworkHealth _health;
    private readonly ITransferRetryPolicy _retryPolicy;
    private readonly IOutboxService _outbox;
    private readonly IStablecoinContractRegistry _contracts;
    private readonly IBlockchainNetworkSettingsProvider _networkSettings;
    private readonly IOutboundQueueObserver _queueObserver;
    private readonly IPlatformWalletAddressProvider _walletAddresses;
    private readonly IDepositRefundLimitObserver _depositRefundLimitObserver;
    private readonly IOutboundDispatchPauseObserver _pauseObserver;
    private readonly TimeProvider _clock;
    private readonly ILogger<OutgoingTransferDispatchJob> _logger;
    private readonly IAdminMoneyAlarmObserver _moneyAlarms;

    public OutgoingTransferDispatchJob(
        AppDbContext db,
        IActiveDisputeReader disputes,
        IBlockchainServiceRegistry services,
        IBlockchainNetworkHealth health,
        ITransferRetryPolicy retryPolicy,
        IOutboxService outbox,
        IStablecoinContractRegistry contracts,
        IBlockchainNetworkSettingsProvider networkSettings,
        IOutboundQueueObserver queueObserver,
        IPlatformWalletAddressProvider walletAddresses,
        IDepositRefundLimitObserver depositRefundLimitObserver,
        IOutboundDispatchPauseObserver pauseObserver,
        TimeProvider clock,
        ILogger<OutgoingTransferDispatchJob> logger,
        IAdminMoneyAlarmObserver? moneyAlarms = null)
    {
        _db = db;
        _disputes = disputes;
        _services = services;
        _health = health;
        _retryPolicy = retryPolicy;
        _outbox = outbox;
        _contracts = contracts;
        _networkSettings = networkSettings;
        _queueObserver = queueObserver;
        _walletAddresses = walletAddresses;
        _depositRefundLimitObserver = depositRefundLimitObserver;
        _pauseObserver = pauseObserver;
        _clock = clock;
        _logger = logger;
        _moneyAlarms = moneyAlarms ?? NullAdminMoneyAlarmObserver.Instance;
    }

    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        var now = _clock.GetUtcNow().UtcDateTime;

        // T148 düzeltme turu 1 (F1) — only rows of a network whose service is
        // configured are candidates. A row on an unconfigured network is parked
        // (never sent, NextAttemptAt stays null), so selecting it would put it
        // back at the head of the oldest-first batch on every run: BatchSize
        // parked rows would starve every other network's payouts, refunds and
        // sweeps. Filtering in the query keeps the batch for rows that can move.
        var configured = _services.ConfiguredNetworks.ToList();
        await LogParkedRowsAsync(configured, cancellationToken);

        // T169 — the payout/refund launch gate (OutboundApprovalGate, ⚠ PARA).
        // Closed (the seeded state): a SELLER_PAYOUT / *_REFUND row is a
        // candidate only once an admin approved it; SWEEP never waits. An
        // unapproved row is not sent, spends no retry and is not FAILED — it
        // simply is not picked, so it never takes a batch slot either.
        var autoSend = await OutboundApprovalGate.IsAutoSendEnabledAsync(_db, cancellationToken);
        // T172t — payouts and refunds their transaction's state holds back.
        // T177 — and every payout or refund whose recipient is on the sanctions list.
        var blocked = await PayoutRefundExclusivity.ReadBlockedRowsAsync(_db, _disputes, cancellationToken);
        ReportSanctionedDestinations(blocked);
        await ReportAwaitingApprovalAsync(now, autoSend, blocked, cancellationToken);
        await ReportQueueAsync(now, autoSend, blocked, cancellationToken);

        // T172a — the operator's stop switch (OutboundDispatchPause, ⚠ PARA):
        // after a database restore the blockchain services run for the closure
        // tool's chain reads while nothing may be sent. Every type waits, no
        // retry is spent, nothing is failed. The state is published every run
        // (outbound-dispatch-paused alarm: a pause left on is a stalled payout
        // queue) and the deposit refund limit gauges stay fresh while paused.
        var pause = await OutboundDispatchPause.ReadAsync(_db, cancellationToken);
        _pauseObserver.Report(pause.Paused);
        if (pause.Paused)
        {
            if (pause.RowMissing)
            {
                _logger.LogWarning(
                    "Outgoing transfers are paused: the {Key} row is missing (a database without the T172a migration?) — a missing row reads as paused; apply the migrations, then set it (DEPLOY_RUNBOOK §N.8 step 2). Nothing sent this run, no retry spent.",
                    OutboundDispatchPause.PausedKey);
            }
            else
            {
                _logger.LogWarning(
                    "Outgoing transfers are paused ({Key} = {Value}) — nothing sent this run, no retry spent (DEPLOY_RUNBOOK §N.8).",
                    OutboundDispatchPause.PausedKey, pause.RawValue);
            }
            await ReportDepositRefundLimitAsync(_clock.GetUtcNow().UtcDateTime, cancellationToken);
            return;
        }

        // T172t (⚠ PARA) — a send cut off by a crash is never asked again on TRON.
        await SettleInterruptedSendsAsync(cancellationToken);

        // T172t — after the pause check on purpose: right after a restore an
        // unsent-looking payout may be on chain already, so nothing is closed.
        await SettleBlockedRowsAsync(now, blocked, cancellationToken);

        await DispatchReachableAsync(now, autoSend, configured, blocked, cancellationToken);

        // T169a — after the sends, so a hold made in this run alarms in this run.
        await ReportDepositRefundLimitAsync(_clock.GetUtcNow().UtcDateTime, cancellationToken);
    }

    private async Task DispatchReachableAsync(
        DateTime now,
        bool autoSend,
        List<BlockchainNetwork> configured,
        IReadOnlyList<PayoutRefundExclusivity.BlockedRow> blocked,
        CancellationToken cancellationToken)
    {
        // T172t — a blocked row takes no batch slot.
        var blockedIds = blocked.Select(b => b.Id).ToList();

        // T150 — a configured network in a detected outage is skipped the same
        // way (its rows keep their retry budget), every reachable network gets
        // its own oldest-first batch, and the batches are worked round-robin
        // (NetworkWorkQueue).
        var reachable = _services.ReachableNetworks(_health);
        foreach (var network in configured.Except(reachable))
        {
            _logger.LogWarning(
                "Outbound rows on {Network} wait: its blockchain service is in a detected outage — nothing sent, retry budget kept, other networks unaffected.",
                network);
        }
        if (reachable.Count == 0) return;

        var perNetwork = new List<IReadOnlyList<(BlockchainNetwork Network, Guid Id)>>();
        foreach (var network in reachable)
        {
            var ids = await _db.Set<BlockchainTransaction>()
                .AsNoTracking()
                .IgnoreQueryFilters()
                .Where(b => b.Status == BlockchainTransactionStatus.PENDING
                    && OutboundTypes.Contains(b.Type)
                    && b.Network == network
                    && (b.NextAttemptAt == null || b.NextAttemptAt <= now)
                    && (autoSend
                        || !OutboundApprovalGate.ApprovalTypes.Contains(b.Type)
                        || b.ApprovedAt != null)
                    && !blockedIds.Contains(b.Id))
                .OrderBy(b => b.CreatedAt)
                .Take(BatchSize)
                .Select(b => b.Id)
                .ToListAsync(cancellationToken);
            perNetwork.Add(ids.Select(id => (network, id)).ToList());
        }

        var candidates = NetworkWorkQueue.Interleave(perNetwork);
        if (candidates.Count == 0) return;

        _logger.LogInformation(
            "OutgoingTransferDispatchJob picked up {Count} eligible rows", candidates.Count);

        var breaker = new NetworkRunBreaker();
        foreach (var (network, id) in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (breaker.IsTripped(network)) continue;

            var serviceUnreachable = await DispatchOneAsync(id, autoSend, cancellationToken);
            if (serviceUnreachable && breaker.Trip(network))
            {
                _logger.LogWarning(
                    "{Network} blockchain service is unreachable — its remaining outbound rows wait for the next run (nothing sent, retry budget kept); other networks continue.",
                    network);
            }
        }
    }

    /// <summary>
    /// One error line per run and unconfigured network that still holds
    /// PENDING outbound rows — the visibility the per-row log gave before the
    /// candidate query learned to skip them.
    /// </summary>
    private async Task LogParkedRowsAsync(
        List<BlockchainNetwork> configured,
        CancellationToken cancellationToken)
    {
        var unconfigured = Enum.GetValues<BlockchainNetwork>()
            .Where(n => !configured.Contains(n))
            .ToList();
        if (unconfigured.Count == 0) return;

        var parked = await _db.Set<BlockchainTransaction>()
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Where(b => b.Status == BlockchainTransactionStatus.PENDING
                && OutboundTypes.Contains(b.Type)
                && unconfigured.Contains(b.Network))
            .GroupBy(b => b.Network)
            .Select(g => new { Network = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        foreach (var group in parked)
        {
            _logger.LogError(
                "{Count} outbound row(s) on {Network} are waiting PENDING: that network has no blockchain service configured — nothing sent, other networks unaffected.",
                group.Count, group.Network);
        }
    }

    /// <summary>
    /// T169 — one line per run and network while the gate is closed and rows
    /// wait for an admin approval (AD40 lists them). Not an error: holding the
    /// row is the gate doing its job. T165 — the same numbers go to
    /// <see cref="IOutboundQueueObserver.ReportAwaitingApproval"/> for every
    /// network on every run (zeros when the gate is open or nothing waits), so
    /// the <c>outbound-awaiting-approval</c> money alarm reaches the operator's
    /// Telegram chat / e-mail and resolves once the rows are approved.
    /// T172t — a refund held back because the seller's payout may have left is
    /// counted there too, approved or not and with the gate open or closed: it
    /// never moves without a person, and TRON has no queue-age alarm.
    /// </summary>
    private async Task ReportAwaitingApprovalAsync(
        DateTime now,
        bool autoSend,
        IReadOnlyList<PayoutRefundExclusivity.BlockedRow> blocked,
        CancellationToken cancellationToken)
    {
        // T172t — a blocked row cannot be approved; there is nothing to approve.
        var blockedIds = blocked.Select(b => b.Id).ToList();
        var waiting = new List<AwaitingApproval>();
        if (!autoSend)
        {
            var groups = await _db.Set<BlockchainTransaction>()
                .AsNoTracking()
                .IgnoreQueryFilters()
                .Where(b => b.Status == BlockchainTransactionStatus.PENDING
                    && OutboundApprovalGate.ApprovalTypes.Contains(b.Type)
                    && b.ApprovedAt == null
                    && !blockedIds.Contains(b.Id))
                .GroupBy(b => b.Network)
                .Select(g => new { Network = g.Key, Count = g.Count(), Oldest = g.Min(b => b.CreatedAt) })
                .ToListAsync(cancellationToken);
            waiting.AddRange(groups.Select(g => new AwaitingApproval(g.Network, g.Count, g.Oldest)));
        }

        foreach (var group in waiting)
        {
            _logger.LogWarning(
                "{Count} outbound payout/refund row(s) on {Network} wait for an admin approval ({Key} = false) — nothing sent until approved (admin wallets screen).",
                group.Count, group.Network, OutboundApprovalGate.AutoSendKey);
        }

        foreach (var network in Enum.GetValues<BlockchainNetwork>())
        {
            var since = blocked
                .Where(b => b.Network == network && b.Reason == OutboundBlockReason.PAYOUT_MAY_HAVE_LEFT)
                .Select(b => b.CreatedAt)
                .ToList();
            var rows = since.Count;
            if (waiting.FirstOrDefault(w => w.Network == network) is { } group)
            {
                rows += group.Count;
                since.Add(group.Oldest);
            }
            _queueObserver.ReportAwaitingApproval(
                network, rows, since.Count == 0 ? 0d : Math.Max(0d, (now - since.Min()).TotalSeconds));
        }
    }

    /// <summary>
    /// T177 (⚠ PARA) — the rows that wait because their recipient is on the
    /// sanctions list, every run and before the pause check: the alarm must not
    /// go quiet because sending is switched off.
    /// </summary>
    private void ReportSanctionedDestinations(IReadOnlyList<PayoutRefundExclusivity.BlockedRow> blocked)
    {
        var rows = blocked
            .Where(b => b.DestinationSanctioned)
            .Select(b => new SanctionedDestinationRow(b.Id, b.Network, b.Type))
            .ToList();
        _queueObserver.ReportSanctionedDestinations(rows);
        if (rows.Count > 0)
        {
            _logger.LogWarning(
                "{Count} outbound payout/refund row(s) are held: their recipient is on the sanctions list — nothing sent, no retry spent; they leave by themselves once the address is taken off the list (AD24).",
                rows.Count);
        }
    }

    private sealed record AwaitingApproval(BlockchainNetwork Network, int Count, DateTime Oldest);

    /// <summary>
    /// T152 — per-network queue visibility every run, for every network, before
    /// any network is skipped (an outage is exactly when the numbers matter).
    /// T169 — a row held by the approval gate is not in the queue the stall
    /// alarm watches (it waits for a person, not for the fee); an approved row
    /// counts from its approval, so a late approval does not fire the alarm.
    /// </summary>
    private async Task ReportQueueAsync(
        DateTime now,
        bool autoSend,
        IReadOnlyList<PayoutRefundExclusivity.BlockedRow> blocked,
        CancellationToken cancellationToken)
    {
        // T172t — a blocked row waits for a person, not for the network. The one
        // an operator has to settle alarms in ReportAwaitingApprovalAsync.
        var waitingForPeople = blocked.Select(b => b.Id).ToList();
        var pending = await _db.Set<BlockchainTransaction>()
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Where(b => b.Status == BlockchainTransactionStatus.PENDING
                && OutboundTypes.Contains(b.Type)
                && (autoSend
                    || !OutboundApprovalGate.ApprovalTypes.Contains(b.Type)
                    || b.ApprovedAt != null)
                // T169a — a refund the deposit refund daily limit holds waits
                // for the window or an admin, not for the network: it has its
                // own alarm (deposit-refund-daily-limit-held).
                && !(b.DepositRefundLimitHeldAt != null && b.DepositRefundCountedAt == null)
                && !waitingForPeople.Contains(b.Id))
            .GroupBy(b => b.Network)
            .Select(g => new
            {
                Network = g.Key,
                Count = g.Count(),
                Oldest = g.Min(b => b.ApprovedAt ?? b.CreatedAt),
            })
            .ToListAsync(cancellationToken);

        foreach (var network in Enum.GetValues<BlockchainNetwork>())
        {
            var group = pending.FirstOrDefault(p => p.Network == network);
            var settings = await _networkSettings.GetAsync(network, cancellationToken);
            double? alarmSeconds = settings.FeeCapWaitAlarmMinutes is { } minutes ? minutes * 60d : null;
            var oldestSeconds = group is null ? 0d : Math.Max(0d, (now - group.Oldest).TotalSeconds);
            _queueObserver.Report(network, group?.Count ?? 0, oldestSeconds, alarmSeconds);
        }
    }

    /// <summary>
    /// T169a — per-network state of the deposit refund daily limit every run
    /// (held rows, the 24-hour total, the limit) for the
    /// <c>deposit-refund-daily-limit-held</c> alarm, and one warning line per
    /// network while refunds are held.
    /// </summary>
    private async Task ReportDepositRefundLimitAsync(DateTime now, CancellationToken cancellationToken)
    {
        var held = await _db.Set<BlockchainTransaction>()
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Where(DepositRefundDailyLimit.IsHeld)
            .GroupBy(b => b.Network)
            .Select(g => new { Network = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        foreach (var network in Enum.GetValues<BlockchainNetwork>())
        {
            var heldRows = held.FirstOrDefault(h => h.Network == network)?.Count ?? 0;
            var used = await DepositRefundDailyLimit.UsedAsync(_db, network, now, excludingId: null, cancellationToken);
            var limit = (await _networkSettings.GetAsync(network, cancellationToken)).DepositRefundDailyLimitUsdt;
            _depositRefundLimitObserver.Report(network, heldRows, used, limit);
            if (heldRows > 0)
            {
                _logger.LogWarning(
                    "{Count} refund(s) on {Network} are held by the deposit refund daily limit ({Used} of {Limit} USDT sent from deposits in the last 24 h) — they go out when the window has room or an admin releases them (AD42).",
                    heldRows, network, used, limit);
            }
        }
    }

    /// <summary>
    /// T169a (proje sahibi kararı 2026-10-21 — ⚠ PARA) — weighs a refund that
    /// is about to leave a DEPOSIT against its network's rolling 24-hour limit
    /// (<see cref="DepositRefundDailyLimit"/>) and either stamps it as counted
    /// (true: send it) or holds it (false: PENDING, no retry spent, never
    /// FAILED; the admin alarm the first time). Check and stamp run under the
    /// network's lock in one transaction, committed before the broadcast.
    /// </summary>
    private async Task<bool> PassDepositRefundLimitAsync(
        BlockchainTransaction row,
        CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var limit = (await _networkSettings.GetAsync(row.Network, cancellationToken)).DepositRefundDailyLimitUsdt;

        await using var dbTx = await _db.Database.BeginTransactionAsync(cancellationToken);
        await DepositRefundDailyLimit.LockAsync(_db, row.Network, now, cancellationToken);

        // A row already admitted inside the window (an earlier attempt that
        // failed transiently) stays admitted — it may have left already, so it
        // is never un-counted to make room.
        if (row.DepositRefundCountedAt is { } counted && counted > now - DepositRefundDailyLimit.Window)
        {
            await dbTx.CommitAsync(cancellationToken);
            return true;
        }

        var used = await DepositRefundDailyLimit.UsedAsync(_db, row.Network, now, row.Id, cancellationToken);
        var released = row.DepositRefundLimitReleasedAt is not null;
        if (released || used + row.Amount <= limit)
        {
            row.DepositRefundCountedAt = now;
            await _db.SaveChangesAsync(cancellationToken);
            await dbTx.CommitAsync(cancellationToken);
            if (released && used + row.Amount > limit)
            {
                _logger.LogWarning(
                    "Refund row {Id} ({Type}) on {Network} goes past the deposit refund daily limit by an admin release: {Amount} + {Used} > {Limit} USDT.",
                    row.Id, row.Type, row.Network, row.Amount, used, limit);
            }
            return true;
        }

        var firstHold = row.DepositRefundLimitHeldAt is null;
        row.DepositRefundCountedAt = null;
        row.DepositRefundLimitHeldAt ??= now;
        row.NextAttemptAt = now.Add(DepositRefundDailyLimit.HeldRetryDelay);
        row.ErrorMessage = TrimError(
            DepositRefundDailyLimit.HeldErrorCode,
            $"{row.Amount} USDT would bring {row.Network}'s deposit refunds of the last 24 h to {used + row.Amount}, above the {limit} USDT limit — waiting for the window or an admin release (AD42).");
        if (firstHold)
        {
            await _outbox.PublishAsync(
                new DepositRefundLimitHeldEvent(
                    EventId: Guid.NewGuid(),
                    BlockchainTransactionId: row.Id,
                    TransactionId: row.TransactionId,
                    Network: row.Network,
                    Type: row.Type,
                    Amount: row.Amount,
                    UsedLast24hUsdt: used,
                    LimitUsdt: limit,
                    OccurredAt: now),
                cancellationToken);
        }
        await _db.SaveChangesAsync(cancellationToken);
        await dbTx.CommitAsync(cancellationToken);

        _logger.LogWarning(
            "Refund row {Id} ({Type}) on {Network} is HELD by the deposit refund daily limit: {Amount} + {Used} sent in the last 24 h > {Limit} USDT — left PENDING (no retry spent), asked again after {Delay}.",
            row.Id, row.Type, row.Network, row.Amount, used, limit, DepositRefundDailyLimit.HeldRetryDelay);
        return false;
    }

    /// <summary>
    /// T172t (⚠ PARA) — closes the unsent payout of a transaction that went the
    /// refund way, and reports the pairs only an operator can settle: a refund
    /// queued next to a payout that left or may have left.
    /// </summary>
    private async Task SettleBlockedRowsAsync(
        DateTime now,
        IReadOnlyList<PayoutRefundExclusivity.BlockedRow> blocked,
        CancellationToken cancellationToken)
    {
        foreach (var row in blocked)
        {
            if (row.Reason == OutboundBlockReason.REFUND_STARTED)
            {
                if (await PayoutRefundExclusivity.CloseSupersededPayoutAsync(
                        _db, _disputes, row.TransactionId, now, cancellationToken))
                {
                    _logger.LogWarning(
                        "Seller payout row {Id} of transaction {TransactionId} was closed unsent: the transaction went the refund way.",
                        row.Id, row.TransactionId);
                }
                else
                {
                    _logger.LogError(
                        "Seller payout row {Id} of refunded transaction {TransactionId} may already have left; it is not sent again and not closed. Find it on chain by recipient and amount (DEPLOY_RUNBOOK M.5).",
                        row.Id, row.TransactionId);
                }
            }
            else if (row.Reason == OutboundBlockReason.PAYOUT_MAY_HAVE_LEFT)
            {
                _logger.LogError(
                    "Buyer refund row {Id} of transaction {TransactionId} is NOT sent: the seller payout left or may have left. Find the payout on chain by recipient and amount before anything else (DEPLOY_RUNBOOK M.5).",
                    row.Id, row.TransactionId);
            }
        }
    }

    /// <summary>
    /// T172t (⚠ PARA) — rows whose send was cut off before an answer was recorded
    /// (<see cref="SingleAttemptSends.IsInterrupted"/>). They are settled without
    /// asking the service and whatever else holds the row (approval, a block, an
    /// outage): the money may already be on chain. Runs do not normally overlap
    /// (the job lock), so such a row belongs to a send that is over. If the lock
    /// is lost, the row may belong to another run's send that is still going on.
    /// That is safe: this run sends nothing, a later success still records its
    /// hash on the row, and the cost is one needless alarm. A run that loaded the
    /// row before the other one stamped it is stopped by the
    /// <c>singleAttempt &amp;&amp; !firstAttempt</c> check in
    /// <see cref="DispatchOneAsync"/>; do not remove that check as redundant.
    /// </summary>
    private async Task SettleInterruptedSendsAsync(CancellationToken cancellationToken)
    {
        var interrupted = await _db.Set<BlockchainTransaction>()
            .AsNoTracking()
            .Where(SingleAttemptSends.IsInterrupted)
            .OrderBy(b => b.CreatedAt)
            .ToListAsync(cancellationToken);
        foreach (var row in interrupted)
        {
            await HandleUnknownOutcomeAsync(
                row,
                new TransferBroadcastResult(
                    TransferBroadcastStatus.TransientFailure, null, SingleAttemptSends.InterruptedCode,
                    row.ErrorMessage is { } last
                        ? $"The send was cut off before its answer was recorded. Last recorded error: {last}"
                        : "The send was cut off before its answer was recorded."),
                cancellationToken);
        }
    }

    private async Task<bool> DispatchOneAsync(Guid id, bool autoSend, CancellationToken cancellationToken)
    {
        var row = await _db.Set<BlockchainTransaction>()
            .FirstOrDefaultAsync(b => b.Id == id, cancellationToken);
        if (row is null || row.Status != BlockchainTransactionStatus.PENDING) return false;

        // T169 — second layer of the approval gate (the candidate query is the
        // first): an unapproved payout/refund is never sent while the gate is
        // closed. Left untouched — no retry spent, not FAILED.
        // Doğrulama S4-1 (⚠ PARA): the tick read the gate once, and a batch can
        // run for minutes (deposit sends wait for blocks), so an admin closing
        // the gate mid-tick must stop the very next unapproved row. The setting
        // is therefore read again — straight from the database, no cache — for
        // every unapproved payout/refund the tick would otherwise send. Only
        // the open → closed change takes effect mid-tick; a gate opened mid-tick
        // opens on the next tick (the candidate query already left those rows out).
        if (OutboundApprovalGate.RequiresApproval(row.Type) && row.ApprovedAt is null
            && !(autoSend && await OutboundApprovalGate.IsAutoSendEnabledAsync(_db, cancellationToken)))
        {
            _logger.LogWarning(
                "Outbound row {Id} ({Type}) on {Network} has no admin approval and {Key} is false — left PENDING, nothing sent.",
                row.Id, row.Type, row.Network, OutboundApprovalGate.AutoSendKey);
            return false;
        }

        // T172a — the stop switch, read again before every send: turning it on
        // mid-run stops the very next row (a batch can run for minutes).
        if (await OutboundDispatchPause.IsPausedAsync(_db, cancellationToken))
        {
            _logger.LogWarning(
                "Outbound row {Id} ({Type}) on {Network} not sent: {Key} was turned on during this run — left PENDING.",
                row.Id, row.Type, row.Network, OutboundDispatchPause.PausedKey);
            return false;
        }

        // T148 — fail closed per network (05 §3.3a). A row whose network has no
        // service configured is left PENDING untouched: no broadcast, no retry
        // budget spent, no FAILED flip. The candidate query already skips such
        // rows, so they never take another network's batch slots; this
        // re-check is the defensive second layer. The row goes out as soon as
        // its service is configured. (Before T147 every row is TRON.)
        if (!_services.IsConfigured(row.Network))
        {
            _logger.LogError(
                "Outbound row {Id} ({Type}) is on {Network}, which has no blockchain service configured — left PENDING, nothing sent.",
                row.Id, row.Type, row.Network);
            return false;
        }

        // T158 (f), T220 — a buyer refund leaves the hot wallet once the
        // deposit was swept, and waits while the sweep is in flight
        // (RefundSourceResolver; 08 §3.3, §3.7.6 "Kaynaklar"). Every other row keeps its deposit / hot-wallet sender.
        var refundSource = RefundSource.Deposit;
        if (row.Type is not (BlockchainTransactionType.SELLER_PAYOUT
            or BlockchainTransactionType.SWEEP
            or BlockchainTransactionType.REFUND_FEE_SWEEP))
        {
            refundSource = await RefundSourceResolver.ResolveAsync(
                _db, row.Network, row.Type, row.TransactionId, cancellationToken);
        }
        if (refundSource == RefundSource.WaitForSweep)
        {
            await AlarmIfSweepNeverSettlesAsync(row, cancellationToken);
            // Nothing signed: the money may be leaving the deposit right now.
            await HandleDeferredAsync(
                row,
                new TransferBroadcastResult(
                    TransferBroadcastStatus.Deferred, null, "SWEEP_IN_FLIGHT",
                    "The deposit's sweep is not final yet — the refund waits for it (confirmed → hot wallet, failed → deposit)."),
                cancellationToken);
            return false;
        }

        // For refund/sweep flows the deposit address is the PaymentAddress
        // that owns the original BUYER_PAYMENT row. Resolve it via the
        // sibling row so we never derive the wrong index.
        int? depositIndex = null;
        string? depositAddress = null;
        if (refundSource == RefundSource.HotWallet)
        {
            var hotWallet = _walletAddresses.For(row.Network).HotWalletAddress;
            if (string.IsNullOrWhiteSpace(hotWallet))
            {
                // Deployment configuration, not a payment outcome: the row
                // waits (no retry spent, never FAILED) until the hot wallet
                // address is configured again.
                _logger.LogError(
                    "Refund row {Id} ({Type}) on {Network} leaves the hot wallet (its deposit was swept) but the {Network} hot wallet address is unconfigured — the row waits.",
                    row.Id, row.Type, row.Network, row.Network);
                await HandleDeferredAsync(
                    row,
                    new TransferBroadcastResult(
                        TransferBroadcastStatus.Deferred, null, "HOT_WALLET_NOT_CONFIGURED",
                        "The refund leaves the hot wallet after the sweep, and the hot wallet address is unconfigured."),
                    cancellationToken);
                return false;
            }
            // The reconciliation counts the row as hot-wallet outflow (FromAddress).
            row.FromAddress = BlockchainAddress.Canonicalize(hotWallet);
        }
        else if (row.Type == BlockchainTransactionType.SELLER_PAYOUT)
        {
            // T172c (⚠ PARA) — a payout always leaves the network's hot wallet
            // (the service signs it with the hot key). Record that sender, on
            // every attempt, before the send: the hot-wallet reconciliation
            // counts outflow by FromAddress, and an empty one left every
            // confirmed payout out of the expected balance (a false mismatch
            // after the first payout, on both networks). Nothing else about
            // the send changes: an unconfigured hot wallet address never held
            // a payout back and does not now — the row then carries an empty
            // FromAddress (T179: also when an earlier attempt named one, this
            // attempt's sender is not known), which the reconciliation still
            // counts as this network's hot-wallet outflow
            // (ReconciliationService, T172c).
            var hotWallet = _walletAddresses.For(row.Network).HotWalletAddress;
            if (string.IsNullOrWhiteSpace(hotWallet))
            {
                _logger.LogWarning(
                    "Payout row {Id} on {Network}: the {Network} hot wallet address is unconfigured — the payout is sent without recording its sender.",
                    row.Id, row.Network, row.Network);
                row.FromAddress = string.Empty;
            }
            else
            {
                row.FromAddress = BlockchainAddress.Canonicalize(hotWallet);
            }
        }
        else
        {
            var sourcePayment = await _db.Set<BlockchainTransaction>()
                .AsNoTracking()
                .Where(b => b.TransactionId == row.TransactionId
                    && (b.Type == BlockchainTransactionType.BUYER_PAYMENT
                        || b.Type == BlockchainTransactionType.WRONG_TOKEN_INCOMING)
                    && b.PaymentAddressId != null)
                .OrderBy(b => b.CreatedAt)
                .Select(b => new { b.PaymentAddressId })
                .FirstOrDefaultAsync(cancellationToken);
            if (sourcePayment is null || sourcePayment.PaymentAddressId is null)
            {
                _logger.LogWarning(
                    "Dispatcher could not resolve deposit address for outbound row {Id} ({Type}, transaction {TransactionId}) — skipping",
                    row.Id, row.Type, row.TransactionId);
                return false;
            }
            var addressRow = await _db.Set<PaymentAddress>()
                .AsNoTracking()
                .Where(p => p.Id == sourcePayment.PaymentAddressId.Value)
                .Select(p => new { p.Address, p.HdWalletIndex })
                .FirstOrDefaultAsync(cancellationToken);
            if (addressRow is null)
            {
                _logger.LogWarning(
                    "Dispatcher could not resolve PaymentAddress row {PaymentAddressId} for outbound {Id} ({Type})",
                    sourcePayment.PaymentAddressId, row.Id, row.Type);
                return false;
            }
            depositIndex = addressRow.HdWalletIndex;
            depositAddress = addressRow.Address;
            row.FromAddress = addressRow.Address;
        }

        // 06 §3.8 stores the EXPECTED stablecoin in Token for the wrong-token
        // family and the contract that actually landed on the deposit address
        // in ActualTokenAddress. The sidecar resolves the symbol we send here
        // to a contract (RefundService.resolveContract), so forwarding
        // row.Token would ask the deposit address to move a token it does not
        // hold — the refund could never broadcast. Translate the stored
        // contract back to its symbol instead; the sidecar's allowlist means
        // it is always USDT or USDC (AmountValidationService §wrong-token).
        // T157 düzeltme turu — one rule (OutboundTransferExpectation) shared
        // with the confirmation job and the closure tool.
        var chainToken = OutboundTransferExpectation.ChainToken(row, _contracts);
        if (chainToken is null)
        {
            // Only a wrong-token refund can fail here. Unresolvable contract
            // cannot be broadcast under any symbol. Fail terminally rather
            // than send the expected token and let the chain reject it: same
            // admin alert, no wasted attempts.
            await HandleFailureAsync(
                row,
                new TransferBroadcastResult(
                    TransferBroadcastStatus.InvalidRequest,
                    null,
                    "WRONG_TOKEN_CONTRACT_UNRESOLVED",
                    $"ActualTokenAddress '{row.ActualTokenAddress}' does not match a configured stablecoin contract."),
                terminal: true,
                cancellationToken);
            return false;
        }
        var broadcastToken = chainToken.Value;

        // T169a — a refund leaving a deposit is weighed against the network's
        // rolling 24-hour limit, after the approval gate (an unapproved row
        // never gets here) and right before the broadcast. Held = PENDING, no
        // retry spent; nothing is signed.
        if (refundSource == RefundSource.Deposit
            && DepositRefundDailyLimit.Applies(row.Type)
            && !await PassDepositRefundLimitAsync(row, cancellationToken))
        {
            return false;
        }

        // T152 — on a network with a fee cap (Ethereum, 08 §3.7.7) every
        // outbound send carries the admin setting and the signer refuses above
        // it: sweep and payout, and — yönetici kararı 2026-10-18 — refunds too,
        // so the platform never pays an unforeseeably high fee on a refund (it
        // waits instead). TRON has no cap (null), so its bodies are unchanged.
        var feeCapUsd = (await _networkSettings.GetAsync(row.Network, cancellationToken))
            .FeeCapUsdPerTransfer;
        // T160c (öneriyle kaydedildi — ⚠ PARA) — collecting withheld refund
        // fees is never worth more than it brings: the signer gets the smaller
        // of the cap and the amount collected, and waits above it.
        if (row.Type == BlockchainTransactionType.REFUND_FEE_SWEEP && feeCapUsd is { } cap)
        {
            feeCapUsd = Math.Min(cap, row.Amount);
        }

        // T179 (⚠ PARA) — committed with the stamp below, before the send. The
        // service is told which hot wallet that was and signs with no other one.
        var sender = row.FromAddress;
        var leavesHotWallet = refundSource == RefundSource.HotWallet
            || row.Type == BlockchainTransactionType.SELLER_PAYOUT;
        var request = new TransferBroadcastRequest(
            BlockchainTransactionId: row.Id,
            Type: row.Type,
            Token: broadcastToken,
            Amount: row.Amount,
            ToAddress: row.ToAddress,
            DepositIndex: depositIndex,
            DepositAddress: depositAddress,
            FeeCapUsd: feeCapUsd,
            FromHotWallet: refundSource == RefundSource.HotWallet,
            ReplacesRevertedTxHash: await RetriedRows.ReplacedHashAsync(_db, row, cancellationToken),
            ExpectedFromAddress: leavesHotWallet && sender.Length > 0 ? sender : null);

        // T172t (⚠ PARA) — the last word before money leaves, under the
        // transaction's lock: not while it is frozen or disputed, never both to
        // the seller and to the buyer. T177 — and never to an address on the
        // sanctions list, whatever the payout or refund type. An admin approval
        // does not override it.
        var singleAttempt = SingleAttemptSends.Applies(row.Network, row.Type);
        var claimedAt = _clock.GetUtcNow().UtcDateTime;
        var firstAttempt = false;
        if (SanctionedDestinations.Types.Contains(row.Type))
        {
            var claim = PayoutRefundExclusivity.Applies(row.Type)
                ? await PayoutRefundExclusivity.ClaimAsync(
                    _db, _disputes, row.Id, row.TransactionId, row.Type, claimedAt, cancellationToken, sender)
                : await PayoutRefundExclusivity.ClaimOtherRefundAsync(
                    _db, row.Id, row.TransactionId, singleAttempt, claimedAt, cancellationToken, sender);
            if (!claim.Granted)
            {
                // Drop the unsaved sender so no later save writes it.
                _db.Entry(row).State = EntityState.Detached;
                _logger.LogWarning(
                    "Outbound row {Id} ({Type}) of transaction {TransactionId} not sent: {Reason}{Closed}; no retry spent.",
                    row.Id, row.Type, row.TransactionId,
                    claim.Block?.ToString() ?? "the row is no longer open",
                    claim.PayoutClosed ? " — the payout was closed for good" : string.Empty);
                return false;
            }
            firstAttempt = claim.FirstAttempt;
            if (!firstAttempt && claim.Sender is { } first && first != sender)
            {
                // Handed over before, and the hot wallet is another one now. What
                // may have been signed left the first one: the row keeps it, and
                // the service signs nothing new for this row until that is ruled out.
                row.FromAddress = first;
                if (leavesHotWallet && first.Length > 0) request = request with { ExpectedFromAddress = first };
            }
        }
        if (singleAttempt && !firstAttempt)
        {
            // Handed over before without a recorded answer: SettleInterruptedSendsAsync's.
            _db.Entry(row).State = EntityState.Detached;
            _logger.LogError(
                "Outbound row {Id} ({Type}) on {Network} not sent: it was handed to the service before and the outcome is unknown.",
                row.Id, row.Type, row.Network);
            return false;
        }
        if (firstAttempt)
        {
            // Already committed: tracked as the stored value.
            var startedAt = _db.Entry(row).Property(b => b.DispatchStartedAt);
            startedAt.OriginalValue = claimedAt;
            startedAt.CurrentValue = claimedAt;
            startedAt.IsModified = false;
            var from = _db.Entry(row).Property(b => b.FromAddress);
            from.OriginalValue = sender;
            from.IsModified = false;
        }

        // Same-network rule (11 §F8 K3): the row's own network's service.
        var result = await _services.Transfers(row.Network).BroadcastAsync(request, cancellationToken);
        var nothingWasSigned = singleAttempt
            ? SingleAttemptSends.ProvesNothingWasSigned(result)
            : NothingWasSigned(result, row.Network, firstAttempt);
        if (nothingWasSigned)
        {
            row.DispatchStartedAt = null;
        }
        else if (singleAttempt && result.Status != TransferBroadcastStatus.Success)
        {
            await HandleUnknownOutcomeAsync(row, result, cancellationToken);
            return result.ErrorCode == HttpBlockchainTransferClient.TransportFailureCode;
        }
        switch (result.Status)
        {
            case TransferBroadcastStatus.Success:
                // An earlier attempt left no sender (stamped before T179): now
                // that it is sent, the books name the wallet of today.
                if (row.FromAddress.Length == 0) row.FromAddress = sender;
                await HandleSuccessAsync(row, result, cancellationToken);
                return false;

            case TransferBroadcastStatus.Deferred:
                // Nothing was signed; the row waits for the fee / price / gas —
                // no retry spent, not FAILED, other rows unaffected.
                await HandleDeferredAsync(row, result, cancellationToken);
                return false;

            case TransferBroadcastStatus.InvalidRequest:
                // Sidecar refused the payload outright — no further attempts
                // help. Flip to FAILED and alert immediately.
                await HandleFailureAsync(row, result, terminal: true, cancellationToken);
                return false;

            case TransferBroadcastStatus.TransientFailure:
            default:
                await HandleTransientAsync(row, result, cancellationToken);
                return result.ErrorCode == HttpBlockchainTransferClient.TransportFailureCode;
        }
    }

    /// <summary>
    /// T172t — whether the answer proves that no transfer exists for this row,
    /// so <see cref="BlockchainTransaction.DispatchStartedAt"/> may be cleared.
    /// Everything else (timeout, 5xx, an empty body, a crash) leaves it set.
    /// Payouts and refunds on TRON follow <see cref="SingleAttemptSends"/> instead.
    /// </summary>
    /// <remarks>
    /// A refusal speaks only for its own attempt, so it clears the stamp only
    /// when this attempt set it — except on a network whose service answers from
    /// its journal by row id (Ethereum): there "deferred" means the id was never
    /// signed at all. Some Ethereum refusals say the opposite, that something WAS
    /// signed under the id (<see cref="SignedUnderThisIdCodes"/>).
    /// </remarks>
    private static bool NothingWasSigned(
        TransferBroadcastResult result, BlockchainNetwork network, bool firstAttempt) => result.Status switch
        {
            TransferBroadcastStatus.Deferred =>
                firstAttempt || BlockchainNetworkPolicy.For(network).OutboundSendsAreIdempotent,
            TransferBroadcastStatus.InvalidRequest =>
                firstAttempt && !SignedUnderThisIdCodes.Contains(result.ErrorCode ?? string.Empty),
            _ => false,
        };

    /// <summary>Refusals of the Ethereum service that mean the row id already has a signed transaction.</summary>
    private static readonly IReadOnlySet<string> SignedUnderThisIdCodes =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "IDEMPOTENCY_CONFLICT", "TRANSFER_NONCE_CONFLICT", "REVERTED_HASH_MISMATCH",
        };

    private async Task HandleSuccessAsync(
        BlockchainTransaction row,
        TransferBroadcastResult result,
        CancellationToken cancellationToken)
    {
        row.TxHash = result.TxHash;
        row.Status = BlockchainTransactionStatus.DETECTED;
        row.NextAttemptAt = null;
        row.ErrorMessage = null;
        // T160c düzeltme turu (F1) — TRON deposit sends report, with the
        // broadcast, the TRX this call cost the hot wallet (activation + top-up
        // + their fees). Recorded now: the TRX has already left. Ethereum's
        // spend arrives with the final status (OutgoingTransferConfirmationJob).
        if (result.PlatformSpendSun is { } spendSun)
        {
            row.PlatformNetworkCost = spendSun;
        }
        // `RetryCount` and `ConfirmationCount` are preserved — confirmation
        // job flips DETECTED → CONFIRMED once the solidity node catches up.

        await _db.SaveChangesAsync(cancellationToken);
        _logger.LogInformation(
            "Outbound transfer broadcast OK — row {Id} ({Type}) → txHash {TxHash}; platform spend {PlatformSpendSun} SUN",
            row.Id, row.Type, result.TxHash, result.PlatformSpendSun);
    }

    private async Task AlarmIfSweepNeverSettlesAsync(BlockchainTransaction row, CancellationToken cancellationToken)
    {
        if ((await _networkSettings.GetAsync(row.Network, cancellationToken)).FeeCapWaitAlarmMinutes is not null) return;
        var waited = _clock.GetUtcNow().UtcDateTime - row.CreatedAt;
        if (waited < SweepWaitAlarmAfter) return;

        _logger.LogError(
            "Refund row {Id} of transaction {TransactionId} on {Network} has waited {Waited} for the deposit's sweep to become final; look the sweep up on the chain (DEPLOY_RUNBOOK §M.5).",
            row.Id, row.TransactionId, row.Network, waited);
        _moneyAlarms.Raised(SweepWaitAlarmKind);
    }

    private async Task HandleDeferredAsync(
        BlockchainTransaction row,
        TransferBroadcastResult result,
        CancellationToken cancellationToken)
    {
        row.NextAttemptAt = _clock.GetUtcNow().UtcDateTime.Add(DeferredRetryDelay);
        row.ErrorMessage = TrimError(result.ErrorCode, result.ErrorMessage);
        // RetryCount is NOT incremented: waiting for the fee is not a failure.

        await _db.SaveChangesAsync(cancellationToken);
        if (row.Network == BlockchainNetwork.TRON && result.ErrorCode == WalletMismatchCode)
        {
            // Every attempt says so again; one alarm per kind, up while rows wait.
            _logger.LogError(
                "Outbound row {Id} ({Type}) waits: the TRON service signs with another hot wallet than this backend expects (DEPLOY_RUNBOOK §C.3).",
                row.Id, row.Type);
            _moneyAlarms.Raised(TronWalletMismatchAlarmKind);
        }
        _logger.LogInformation(
            "Outbound transfer waits — row {Id} ({Type}) on {Network}: {Code} — {Message}; asked again after {Delay}",
            row.Id, row.Type, row.Network, result.ErrorCode, result.ErrorMessage, DeferredRetryDelay);
    }

    private async Task HandleTransientAsync(
        BlockchainTransaction row,
        TransferBroadcastResult result,
        CancellationToken cancellationToken)
    {
        var nextRetryCount = row.RetryCount + 1;
        var delay = await _retryPolicy.GetRetryDelayAsync(nextRetryCount - 1, cancellationToken);
        if (delay is null)
        {
            if (BlockchainNetworkPolicy.For(row.Network).OutboundSendsAreIdempotent)
            {
                // T152 (proje sahibi kararı 2026-10-18) — the service may already
                // have signed this id (a timeout says nothing about that); a re-send
                // with the SAME id returns the same transaction, so retrying cannot
                // pay twice, while FAILED would invite a manual re-send under a new
                // id that could. Keep retrying at the policy's last interval; the
                // network's oldest-pending-row alarm covers a long stall.
                delay = await LastRetryIntervalAsync(cancellationToken);
                _logger.LogWarning(
                    "Outbound transfer on {Network} still failing transiently after the retry budget — row {Id} ({Type}) is NOT failed (idempotent signer); retrying every {Delay} with the same id",
                    row.Network, row.Id, row.Type, delay.Value);
            }
            else
            {
                // Policy exhausted — terminal failure.
                await HandleFailureAsync(row, result, terminal: true, cancellationToken);
                return;
            }
        }

        row.RetryCount = nextRetryCount;
        row.NextAttemptAt = _clock.GetUtcNow().UtcDateTime.Add(delay.Value);
        row.ErrorMessage = TrimError(result.ErrorCode, result.ErrorMessage);

        await _db.SaveChangesAsync(cancellationToken);
        _logger.LogWarning(
            "Outbound transfer transient failure — row {Id} ({Type}) attempt {Retry}, retrying after {Delay}: {Code} — {Message}",
            row.Id, row.Type, nextRetryCount, delay.Value, result.ErrorCode, result.ErrorMessage);
    }

    /// <summary>The policy's last (longest) interval; 15 min when it cannot be read.</summary>
    private async Task<TimeSpan?> LastRetryIntervalAsync(CancellationToken cancellationToken)
    {
        var maxAttempts = await _retryPolicy.GetMaxAttemptsAsync(cancellationToken);
        var last = maxAttempts >= 2
            ? await _retryPolicy.GetRetryDelayAsync(maxAttempts - 2, cancellationToken)
            : null;
        return last ?? TimeSpan.FromMinutes(15);
    }

    /// <summary>
    /// T172t (⚠ PARA) — the transfer may or may not be on chain and the service
    /// cannot tell: the row ends <c>FAILED</c> without a hash, its stamp stays,
    /// and the failed-send alarm asks a person to look at the chain. Conditional
    /// on the row still being open: the closure tool may have bound a hash
    /// meanwhile, and that must not be overwritten.
    /// </summary>
    private async Task HandleUnknownOutcomeAsync(
        BlockchainTransaction row,
        TransferBroadcastResult result,
        CancellationToken cancellationToken)
    {
        var unknown = result with
        {
            ErrorMessage = "Outcome unknown, the transfer may be on chain; look there first (DEPLOY_RUNBOOK M.5). "
                + result.ErrorMessage,
        };
        var note = TrimError(unknown.ErrorCode, unknown.ErrorMessage);
        // The write below is the only one: nothing tracked may follow it.
        _db.Entry(row).State = EntityState.Detached;

        await using var dbTx = await _db.Database.BeginTransactionAsync(cancellationToken);
        var updated = await _db.Set<BlockchainTransaction>()
            .Where(b => b.Id == row.Id
                && b.Status == BlockchainTransactionStatus.PENDING
                && b.TxHash == null)
            .ExecuteUpdateAsync(u => u
                .SetProperty(b => b.Status, BlockchainTransactionStatus.FAILED)
                .SetProperty(b => b.NextAttemptAt, (DateTime?)null)
                .SetProperty(b => b.ErrorMessage, note)
                .SetProperty(b => b.FromAddress, row.FromAddress), cancellationToken);
        if (updated != 1)
        {
            await dbTx.RollbackAsync(cancellationToken);
            _logger.LogWarning(
                "Outbound row {Id} ({Type}): the outcome of the send is unknown, but the row was settled meanwhile — left as it is.",
                row.Id, row.Type);
            return;
        }
        await _outbox.PublishAsync(FailedEvent(row, unknown), cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
        await dbTx.CommitAsync(cancellationToken);

        _logger.LogError(
            "Outbound transfer outcome UNKNOWN — row {Id} ({Type}) on {Network} is not sent again; find it on chain by recipient and amount (DEPLOY_RUNBOOK M.5): {Code} — {Message}",
            row.Id, row.Type, row.Network, result.ErrorCode, result.ErrorMessage);
    }

    private async Task HandleFailureAsync(
        BlockchainTransaction row,
        TransferBroadcastResult result,
        bool terminal,
        CancellationToken cancellationToken)
    {
        row.Status = BlockchainTransactionStatus.FAILED;
        row.NextAttemptAt = null;
        row.ErrorMessage = TrimError(result.ErrorCode, result.ErrorMessage);

        await _outbox.PublishAsync(FailedEvent(row, result), cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogError(
            "Outbound transfer FAILED (terminal={Terminal}) — row {Id} ({Type}) after {Retry} attempts: {Code} — {Message}",
            terminal, row.Id, row.Type, row.RetryCount, result.ErrorCode, result.ErrorMessage);
    }

    private TransferDispatchFailedEvent FailedEvent(BlockchainTransaction row, TransferBroadcastResult result) =>
        new(
            EventId: Guid.NewGuid(),
            BlockchainTransactionId: row.Id,
            TransactionId: row.TransactionId,
            Type: row.Type,
            Token: row.Token,
            Amount: row.Amount,
            ToAddress: row.ToAddress,
            LastErrorCode: result.ErrorCode,
            LastErrorMessage: result.ErrorMessage,
            RetryCount: row.RetryCount,
            OccurredAt: _clock.GetUtcNow().UtcDateTime,
            // The stamp outlives the attempt only when nothing proves that no
            // transfer was signed (same rule as PayoutRefundExclusivity.MayHaveLeft).
            OutcomeUnknown: row.DispatchStartedAt is not null);

    private static string? TrimError(string? code, string? message)
    {
        var combined = string.IsNullOrEmpty(message) ? code : $"{code}: {message}";
        if (string.IsNullOrEmpty(combined)) return null;
        return combined.Length > 500 ? combined[..500] : combined;
    }

    // Hangfire serializes Expression<Action<T>>, so the entry point exposes a
    // synchronous wrapper that delegates to the async body on the worker.
    // [DisableConcurrentExecution] keeps a long tick from overlapping the next
    // one (see the class remarks).
    [DisableConcurrentExecution(ConcurrencyLockTimeoutSeconds)]
    public void Execute() => ExecuteAsync().GetAwaiter().GetResult();
}
