import client from 'prom-client';
import type { Request, Response } from 'express';
import type { StablecoinSymbol } from './monitor/tokenRules.js';
import type { TransferPurpose } from './transfer/TxJournal.js';

// prom-client keeps its default registry in module state; vitest's
// `singleFork` pool shares the process across test files, so every metric is
// get-or-create (same guard as the TRON service).
const REGISTRY_FLAG = Symbol.for('skinora_ethereum_metrics_registered');
type GlobalFlag = { [REGISTRY_FLAG]?: true };

function getOrCreateHistogram(
  config: client.HistogramConfiguration<string>,
): client.Histogram<string> {
  const existing = client.register.getSingleMetric(config.name) as
    | client.Histogram<string>
    | undefined;
  return existing ?? new client.Histogram<string>(config);
}

function getOrCreateCounter(config: client.CounterConfiguration<string>): client.Counter<string> {
  const existing = client.register.getSingleMetric(config.name) as
    | client.Counter<string>
    | undefined;
  return existing ?? new client.Counter<string>(config);
}

function getOrCreateGauge(config: client.GaugeConfiguration<string>): client.Gauge<string> {
  const existing = client.register.getSingleMetric(config.name) as client.Gauge<string> | undefined;
  return existing ?? new client.Gauge<string>(config);
}

/** Not known = no series; remove(), not reset(): an unlabelled gauge's reset() publishes 0, which an alert reads as healthy. */
function setOrRemove(gauge: client.Gauge<string>, value: number | null): void {
  if (value === null) gauge.remove();
  else gauge.set(value);
}

if (!(globalThis as unknown as GlobalFlag)[REGISTRY_FLAG]) {
  client.collectDefaultMetrics({ prefix: 'skinora_ethereum_' });
  (globalThis as unknown as GlobalFlag)[REGISTRY_FLAG] = true;
}

/**
 * Every JSON-RPC call, per provider and method (08 §3.7.1 — the quota both
 * free plans are sized against is a request budget: Alchemy compute units,
 * Chainstack requests). `outcome`: ok | transport | rpc | limit | chain_mismatch.
 */
export const rpcRequestDuration = getOrCreateHistogram({
  name: 'skinora_ethereum_rpc_request_duration_seconds',
  help: 'Duration of Ethereum JSON-RPC requests',
  labelNames: ['provider', 'method', 'outcome'] as const,
  buckets: [0.05, 0.1, 0.25, 0.5, 1, 2, 5, 10],
});

/**
 * T180 (08 §11.7) — compute units of every JSON-RPC request sent, per provider
 * and method, at the provider's published price (`rpc/computeUnits.ts`).
 * Failed requests and retries are included. It is this service's own count: it
 * does not read the provider's bill. The ethereum-quota-projection alert sums it.
 */
export const rpcComputeUnitsTotal = getOrCreateCounter({
  name: 'skinora_ethereum_rpc_compute_units_total',
  help: 'Compute units of the Ethereum JSON-RPC requests sent, at the published price per method (failed and retried requests included)',
  labelNames: ['provider', 'method'] as const,
});

/** T180 — requests a provider refused because a quota or throughput limit was used up (HTTP / JSON-RPC 429, -32005). */
export const rpcQuotaRejectionsTotal = getOrCreateCounter({
  name: 'skinora_ethereum_rpc_quota_rejections_total',
  help: 'Ethereum JSON-RPC requests refused by the provider for its quota or rate limit (429)',
  labelNames: ['provider'] as const,
});

/**
 * T180 — the monthly compute-unit budget (`ETHEREUM_RPC_MONTHLY_CU_BUDGET`),
 * published for the primary provider only: the budget is that plan's, and both
 * quota alerts read only the provider this series names.
 */
export const rpcMonthlyComputeUnitBudget = getOrCreateGauge({
  name: 'skinora_ethereum_rpc_monthly_compute_unit_budget',
  help: 'Configured monthly compute-unit budget of the primary Ethereum RPC provider',
  labelNames: ['provider'] as const,
});

/** A call that failed on one provider and went on to the next (08 §3.7.8). */
export const rpcFailoverTotal = getOrCreateCounter({
  name: 'skinora_ethereum_rpc_failover_total',
  help: 'Ethereum JSON-RPC calls that failed over from one provider to the next',
  labelNames: ['from', 'method'] as const,
});

/** Number of the last finalized block the service read (08 §3.7.4). */
export const finalizedBlockNumber = getOrCreateGauge({
  name: 'skinora_ethereum_finalized_block_number',
  help: 'Number of the last finalized Ethereum block read',
});

// Held on globalThis, not in a module variable: under vitest's shared process
// a later import of this file gets the gauge created by the first one, whose
// collect() would otherwise read the first module instance's variable.
const AGE_SOURCE = Symbol.for('skinora_ethereum_finalized_age_source');
type AgeHolder = { [AGE_SOURCE]?: () => number | null };

/**
 * Seconds since the last finalized block was produced — the finality-lag
 * signal (08 §3.7.8: normal 12.8–18.8 min, alarm past the stall threshold).
 * Computed at scrape time from the block's own timestamp, so a service that
 * can no longer read the head shows a growing age rather than a frozen one.
 * T229 (⚠ PARA) — no series while the age is not known: a 0 after a restart
 * would resolve an open `ethereum-finalized-stalled` alarm.
 */
export const finalizedBlockAgeSeconds = getOrCreateGauge({
  name: 'skinora_ethereum_finalized_block_age_seconds',
  help: 'Seconds since the timestamp of the last finalized Ethereum block read',
  collect() {
    const age = (globalThis as unknown as AgeHolder)[AGE_SOURCE]?.();
    setOrRemove(this, age ?? null);
  },
});

/** Where the age gauge reads from at scrape time (the FinalityTracker). */
export function setFinalizedAgeSource(source: () => number | null): void {
  (globalThis as unknown as AgeHolder)[AGE_SOURCE] = source;
}

/**
 * The stall threshold the service's own /health applies (ETHEREUM_FINALIZED_STALL_SECONDS),
 * published so the ethereum-finalized-stalled alert divides by the same number
 * instead of repeating it.
 */
export const finalizedStallThresholdSeconds = getOrCreateGauge({
  name: 'skinora_ethereum_finalized_stall_threshold_seconds',
  help: 'Finalized-block age above which the Ethereum service reports unhealthy',
});

/** Reads of the finalized head that no provider could answer. */
export const finalizedReadFailuresTotal = getOrCreateCounter({
  name: 'skinora_ethereum_finalized_read_failures_total',
  help: 'Finalized-head reads that failed on every configured provider',
});

// ---- Outbound transfers (T152 — 08 §3.7.6, §3.7.7) -------------------------

/** Send requests by flow and outcome: signed | replayed | deferred | refused | error. */
export const transfersTotal = getOrCreateCounter({
  name: 'skinora_ethereum_transfers_total',
  help: 'Ethereum send requests by flow and outcome',
  labelNames: ['flow', 'outcome'] as const,
});

const TRANSFER_SOURCE = Symbol.for('skinora_ethereum_transfer_wait_source');
export interface TransferWaitSource {
  feeCapWaitSeconds: () => number;
  unminedSeconds: () => number;
  gasWaitSeconds: () => number;
  nonceConflicts: () => number;
  /** Accounts whose chain nonce is ahead of the journal — signing stopped for them. Null while not known. */
  journalBehindChain: () => number | null;
  /** Accounts whose configured acknowledgement is above the chain nonce — ignored. Null while not known. */
  journalAckAheadOfChain: () => number | null;
}
type TransferHolder = { [TRANSFER_SOURCE]?: TransferWaitSource };

/** Where the transfer gauges read from at scrape time (TransferService + FeeWaitTracker). */
export function setTransferWaitSource(source: TransferWaitSource): void {
  (globalThis as unknown as TransferHolder)[TRANSFER_SOURCE] = source;
}

/**
 * Longest current wait, seconds, by kind: `fee_cap` — a sweep / payout / cold
 * transfer not signed because the fee is above the cap or the ETH price is
 * missing (08 §3.7.7, 3-hour alarm) — T159a: or because its gas could not be
 * estimated (`GAS_ESTIMATE_UNAVAILABLE`) or the estimate is implausible
 * (`GAS_ESTIMATE_ABNORMAL`); `unmined` — a signed transfer not yet in a
 * block; `gas` — a sender without ETH for gas (a deposit waiting for its
 * fuel or for a fuel that cannot be sent, T153; the hot wallet out of ETH) —
 * no alarm of its own: `ethereum-wallet-eth-low` and the backend's
 * `outbound-transfer-stuck` see those.
 */
export const transferWaitSeconds = getOrCreateGauge({
  name: 'skinora_ethereum_transfer_wait_seconds',
  help: 'Longest current wait of an Ethereum send, by kind (fee_cap | unmined | gas)',
  labelNames: ['kind'] as const,
  collect() {
    const source = (globalThis as unknown as TransferHolder)[TRANSFER_SOURCE];
    if (!source) return;
    this.set({ kind: 'fee_cap' }, source.feeCapWaitSeconds());
    this.set({ kind: 'unmined' }, source.unminedSeconds());
    this.set({ kind: 'gas' }, source.gasWaitSeconds());
  },
});

/**
 * The wait the ethereum-transfer-wait alert divides by
 * (ETHEREUM_FEE_CAP_WAIT_ALARM_SECONDS, 10,800 — parity with the backend's
 * blockchain.ethereum.fee_cap_wait_alarm_minutes 180, DEPLOY_RUNBOOK §D).
 */
export const transferWaitAlarmSeconds = getOrCreateGauge({
  name: 'skinora_ethereum_transfer_wait_alarm_seconds',
  help: 'Wait above which an Ethereum send raises the fee-cap wait alarm',
});

/** Journalled sends whose nonce another transaction used (key compromise / manual send). */
export const nonceConflicts = getOrCreateGauge({
  name: 'skinora_ethereum_outgoing_nonce_conflicts',
  help: 'Journalled Ethereum sends whose nonce was used by a transaction the service did not sign',
  collect() {
    const source = (globalThis as unknown as TransferHolder)[TRANSFER_SOURCE];
    if (source) this.set(source.nonceConflicts());
  },
});

/**
 * Accounts for which the last pre-signing check found the chain's nonce
 * (pending included) ahead of what the journal knows — the service signs
 * nothing new for them (08 §3.7.6 "Günlük zincirin gerisinde", T152
 * düzeltme turu 2). Alert `ethereum-journal-behind-chain`. T229 — the list is
 * kept in memory only: no "none" until it is complete after a start
 * (TransferService.journalAlarmCount).
 */
export const journalBehindChain = getOrCreateGauge({
  name: 'skinora_ethereum_journal_behind_chain',
  help: 'Ethereum send accounts whose chain nonce is ahead of the transaction journal (signing stopped)',
  collect() {
    const source = (globalThis as unknown as TransferHolder)[TRANSFER_SOURCE];
    setOrRemove(this, source?.journalBehindChain() ?? null);
  },
});

/**
 * Accounts whose `ETHEREUM_JOURNAL_ACKNOWLEDGED_NONCES` value is above the
 * account's nonce on chain (pending included) — a typo or stale value the
 * service ignores (T152 doğrulaması, yönetici kararı (a)). Alert
 * `ethereum-journal-ack-ahead-of-chain`, beside `ethereum-journal-behind-chain`.
 */
export const journalAckAheadOfChain = getOrCreateGauge({
  name: 'skinora_ethereum_journal_ack_ahead_of_chain',
  help: 'Ethereum send accounts whose journal acknowledgement is above the chain nonce (ignored)',
  collect() {
    const source = (globalThis as unknown as TransferHolder)[TRANSFER_SOURCE];
    setOrRemove(this, source?.journalAckAheadOfChain() ?? null);
  },
});

/**
 * T158 (g) — status reads of a mined hash the journal does not hold whose
 * receipt did not carry the Transfer the backend expects (`reason`:
 * `no_expectation` | `no_matching_log` | `unknown_contract`). Answered
 * `UNKNOWN`; the backend never confirms the row. Alert
 * `ethereum-transfer-status-unverified` (critical).
 */
export const transferStatusUnverifiedTotal = getOrCreateCounter({
  name: 'skinora_ethereum_transfer_status_unverified_total',
  help: 'Status reads of an unjournalled Ethereum transfer whose Transfer log did not match the expectation (answered UNKNOWN)',
  labelNames: ['reason'] as const,
});

/**
 * T159a (yönetici kararı, ⚠ PARA) — a gas estimate outside the plausible
 * range (below 21,000 or above 1,000,000 — `MAX_GAS_ESTIMATE`) for a send or
 * its fuel: nothing was signed, the send waits (`GAS_ESTIMATE_ABNORMAL`).
 * Every refused attempt counts (the backend asks again each minute), so the
 * alert `ethereum-gas-estimate-abnormal` (critical, at once) keeps firing while
 * it lasts. `leg`: `token` | `fuel`.
 */
export const gasEstimateAbnormalTotal = getOrCreateCounter({
  name: 'skinora_ethereum_gas_estimate_abnormal_total',
  help: 'Ethereum gas estimates outside the plausible range — nothing signed, the send waits',
  labelNames: ['flow', 'leg'] as const,
});

/**
 * T172b — deposit refunds refused under the signer's 24-hour deposit refund
 * cap (`ETHEREUM_DEPOSIT_REFUND_DAILY_LIMIT_USDT`): nothing signed, no fuel
 * sent, the refund waits. Every refused attempt counts (the backend asks again
 * each minute), so `ethereum-deposit-refund-limit-refused` keeps firing while
 * one waits. `reason`: `DEPOSIT_REFUND_DAILY_LIMIT_EXCEEDED` |
 * `DEPOSIT_REFUND_LIMIT_NOT_CONFIGURED`.
 */
export const depositRefundLimitRefusalsTotal = getOrCreateCounter({
  name: 'skinora_ethereum_deposit_refund_limit_refusals_total',
  help: 'Deposit refunds the signer refused under the 24-hour deposit refund cap, by reason',
  labelNames: ['reason'] as const,
});

/** T172b — deposit refunds the journal holds for the last 24 hours, USDT (USDC 1:1). */
export const depositRefundWindowUsdt = getOrCreateGauge({
  name: 'skinora_ethereum_deposit_refund_window_usdt',
  help: 'Deposit refunds signed in the last 24 hours, USDT (USDC counted 1:1)',
});

/**
 * T172b — one-time operator permits past the deposit refund cap (sahip kararı
 * 2026-10-23): seen (the service first read it), used, restored, expired
 * (unused), revoked; `created` happens in the CLI process, not this registry.
 */
export const depositRefundPermitsTotal = getOrCreateCounter({
  name: 'skinora_ethereum_deposit_refund_permits_total',
  help: 'Deposit refund cap permits by event (seen | used | restored | expired | revoked)',
  labelNames: ['event'] as const,
});

/** T172b — the configured cap; no series while it is unset (every deposit refund then waits). */
export const depositRefundDailyLimitUsdt = getOrCreateGauge({
  name: 'skinora_ethereum_deposit_refund_daily_limit_usdt',
  help: 'Configured 24-hour deposit refund cap, USDT',
});

/**
 * T158 (j) — webhook deliveries the backend refused, by HTTP status. A 401
 * (signature / secret mismatch) is retried — the range is read again until
 * the secrets agree, the event is never dropped; the scan-failure alarm
 * (`ethereum-monitor-scan-failing`) sees it.
 */
export const webhookRejectedTotal = getOrCreateCounter({
  name: 'skinora_ethereum_webhook_rejected_total',
  help: 'Webhook deliveries the backend answered with a non-2xx status, by status',
  labelNames: ['status'] as const,
});

// ---- Platform wallet ETH (T153 — 08 §3.7.5) -------------------------------

/**
 * ETH balance of the fuel and hot wallets (in ETH, gwei precision), read
 * every `ETHEREUM_WALLET_BALANCE_INTERVAL_MS`. Alert `ethereum-wallet-eth-low`
 * divides it by {@link walletEthFloor}. Not set for a wallet whose key is not
 * mounted.
 */
export const walletEthBalance = getOrCreateGauge({
  name: 'skinora_ethereum_wallet_eth_balance',
  help: 'ETH balance of an Ethereum platform wallet (fuel | hot), in ETH',
  labelNames: ['wallet'] as const,
});

/**
 * The floor each wallet is held to (`ETHEREUM_FUEL_WALLET_MIN_ETH` /
 * `ETHEREUM_HOT_WALLET_MIN_ETH`, 0.06 — parity with the backend's
 * `blockchain.ethereum.*_wallet_eth_balance_minimum`, DEPLOY_RUNBOOK §D).
 */
export const walletEthFloor = getOrCreateGauge({
  name: 'skinora_ethereum_wallet_eth_floor',
  help: 'ETH floor below which an Ethereum platform wallet raises an alarm, in ETH',
  labelNames: ['wallet'] as const,
});

/** Balance reads of a platform wallet that failed (the last value is kept). */
export const walletBalanceReadFailuresTotal = getOrCreateCounter({
  name: 'skinora_ethereum_wallet_balance_read_failures_total',
  help: 'Failed ETH balance reads of an Ethereum platform wallet',
  labelNames: ['wallet'] as const,
});

/** Fuel sends signed (T153), by the flow they pay for (sweep | refund). */
export const fuelSendsTotal = getOrCreateCounter({
  name: 'skinora_ethereum_fuel_sends_total',
  help: 'Fuel (gas top-up) sends the Ethereum service signed, by the flow they pay for',
  labelNames: ['flow'] as const,
});

// --- T151 — payment monitor, reconciliation, USDT status (08 §3.7.4, §3.7.1) ---

/** Deposits watched, by registry (`active` | `post_cancel`). */
export const watchedDeposits = getOrCreateGauge({
  name: 'skinora_ethereum_watched_deposits',
  help: 'Ethereum deposit addresses the payment monitor watches',
  labelNames: ['kind'] as const,
});

/** Highest finalized block whose logs the monitor has processed for every caught-up deposit. */
export const monitorScannedBlock = getOrCreateGauge({
  name: 'skinora_ethereum_monitor_scanned_block',
  help: 'Highest finalized Ethereum block the payment monitor has fully processed',
});

/** Deposits still being read back from their start block (restart / late arming). */
export const monitorCatchUpDeposits = getOrCreateGauge({
  name: 'skinora_ethereum_monitor_catch_up_deposits',
  help: 'Ethereum deposits whose past blocks the monitor is still reading',
});

/** T158 düzeltme turu — deposits whose history lane (start block → live lane) is still being read in the background. */
export const monitorHistoryDeposits = getOrCreateGauge({
  name: 'skinora_ethereum_monitor_history_deposits',
  help: 'Ethereum deposits whose history (from their start block to the live lane) is still being read',
});

/** Events delivered to the backend, by webhook event name. */
export const paymentEventsTotal = getOrCreateCounter({
  name: 'skinora_ethereum_payment_events_total',
  help: 'Payment monitor webhook events delivered to the backend',
  labelNames: ['event'] as const,
});

/**
 * Ranges read with the allowlisted tokens only because the provider refused
 * `eth_getLogs` without an address — spam to the deposits is not visible there.
 */
export const spamScanUnavailableTotal = getOrCreateCounter({
  name: 'skinora_ethereum_monitor_spam_scan_unavailable_total',
  help: 'Block ranges whose spam-token sweep the provider refused (address-less eth_getLogs)',
});

/**
 * T198 (08 §11.4, ⚠ PARA) — incoming transfers this process reported and the
 * backend did not accept: a final 4xx, or a 200 whose `result` is not `Applied`
 * / `Idempotent`. They are not sent again, so the gauge only falls with a
 * restart, which reads the deposits again (alarm `ethereum-monitor-refused-events`;
 * junk tokens are counted here but do not raise it).
 */
export const monitorRefusedEvents = getOrCreateGauge({
  name: 'skinora_ethereum_monitor_refused_events',
  help: 'Incoming transfers reported since start that the backend did not accept, by token class',
  labelNames: ['token_class'] as const,
});
for (const token_class of ['expected', 'wrong_token', 'spam_token']) {
  monitorRefusedEvents.set({ token_class }, 0);
}

/** Block ranges whose scan failed (RPC or retryable webhook failure) and is retried. */
export const monitorScanFailuresTotal = getOrCreateCounter({
  name: 'skinora_ethereum_monitor_scan_failures_total',
  help: 'Payment monitor block ranges that failed and will be read again',
});

/**
 * A deposit's token balance moved differently from the transfers the monitor
 * saw (a log the provider left out, 08 §3.7.8) — admin alarm
 * (`ethereum-deposit-balance-mismatch`).
 */
export const reconciliationMismatchTotal = getOrCreateCounter({
  name: 'skinora_ethereum_reconciliation_mismatch_total',
  help: 'Ethereum deposits whose token balance does not match the observed transfers',
  labelNames: ['asset'] as const,
});

/** Native ETH that reached a deposit and is not recorded fuel — admin alarm (`ethereum-deposit-native-eth`). */
export const nativeEthReceivedTotal = getOrCreateCounter({
  name: 'skinora_ethereum_native_eth_received_total',
  help: 'Ethereum deposits that received native ETH not sent by the fuel wallet',
});

/** Reconciliation rounds skipped, by reason (`finalized_stale`, `read_failed`, `no_finalized`). */
export const reconciliationSkippedTotal = getOrCreateCounter({
  name: 'skinora_ethereum_reconciliation_skipped_total',
  help: 'Ethereum balance reconciliation rounds that did not run to completion',
  labelNames: ['reason'] as const,
});

/**
 * Unix seconds of the last completed full reconciliation round (interim rounds
 * do not count). T229 — no series until the first: the process start in its
 * place resolved an open `ethereum-reconciliation-stale` at every restart; the
 * rule counts from `skinora_ethereum_process_start_time_seconds` itself.
 */
export const reconciliationLastSuccess = getOrCreateGauge({
  name: 'skinora_ethereum_reconciliation_last_success_timestamp_seconds',
  help: 'Unix time of the last completed Ethereum balance reconciliation',
});

/** The configured reconciliation interval — the stale alarm divides by it. */
export const reconciliationIntervalSeconds = getOrCreateGauge({
  name: 'skinora_ethereum_reconciliation_interval_seconds',
  help: 'Configured interval of the Ethereum balance reconciliation',
});

/** Seconds the last full reconciliation round took (spread by the rate pacer). */
export const reconciliationDurationSeconds = getOrCreateGauge({
  name: 'skinora_ethereum_reconciliation_duration_seconds',
  help: 'Duration of the last Ethereum balance reconciliation round',
});

/**
 * 1 when the USDT contract is usable (fee switch off, not paused, not
 * deprecated), 0 otherwise — admin alarm (`ethereum-usdt-status`). Not set
 * while no USDT contract is configured (a testnet before T159).
 */
export const usdtStatusOk = getOrCreateGauge({
  name: 'skinora_ethereum_usdt_status_ok',
  help: 'Whether the configured USDT contract is usable for payments (1) or not (0)',
});

// Every purpose, checked by the compiler: a new one cannot be forgotten here.
const TRANSFER_PURPOSES: Record<TransferPurpose, true> = {
  PAYOUT: true,
  SWEEP: true,
  REFUND: true,
  COLD: true,
  FUEL: true,
};

/**
 * T180 doğrulaması, B-2 (⚠ PARA görünürlüğü) — publishes the labelled counters
 * the alerts read at 0. `increase()` sees only the change between two samples:
 * a series born at 1 has no change, so the first event after a start would not
 * raise its alarm. Counters without labels start at 0 by themselves.
 */
export function publishAlarmCountersAtZero(assets: readonly StablecoinSymbol[]): void {
  for (const asset of assets) reconciliationMismatchTotal.inc({ asset }, 0);
  webhookRejectedTotal.inc({ status: '401' }, 0);
  for (const reason of ['no_expectation', 'no_matching_log', 'unknown_contract']) {
    transferStatusUnverifiedTotal.inc({ reason }, 0);
  }
  for (const purpose of Object.keys(TRANSFER_PURPOSES)) {
    for (const leg of ['token', 'fuel']) {
      gasEstimateAbnormalTotal.inc({ flow: purpose.toLowerCase(), leg }, 0);
    }
  }
  for (const reason of [
    'DEPOSIT_REFUND_LIMIT_NOT_CONFIGURED',
    'DEPOSIT_REFUND_DAILY_LIMIT_EXCEEDED',
  ]) {
    depositRefundLimitRefusalsTotal.inc({ reason }, 0);
  }
}

export function metricsHandler(_req: Request, res: Response): void {
  client.register
    .metrics()
    .then((metrics) => {
      res.set('Content-Type', client.register.contentType);
      res.end(metrics);
    })
    .catch((err) => {
      res.status(500).end(String(err));
    });
}
