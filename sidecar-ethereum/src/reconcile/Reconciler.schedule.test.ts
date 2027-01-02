import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { loadConfig, DEFAULT_SECRET_PATHS } from '../config/index.js';
import type { FinalityStatus } from '../finality/FinalityTracker.js';
import {
  reconciliationIntervalSeconds,
  reconciliationLastSuccess,
  reconciliationSkippedTotal,
} from '../metrics.js';
import { DepositRegistry } from '../monitor/DepositRegistry.js';
import { EthereumRpcClient } from '../rpc/RpcClient.js';
import { FakeEthereumChain } from '../testing/FakeEthereumChain.js';
import { BUYER, USDC, USDT, deposit } from '../testing/monitorHarness.js';
import { buildServices } from '../wiring.js';
import { FuelLedger } from './FuelLedger.js';
import { Reconciler, SKIPPED_ROUND_RETRY_MS } from './Reconciler.js';

/**
 * T180 (08 §11.6) — the reconciliation runs every 6 hours, a skipped round is
 * tried again after one hour, the stale alarm follows the interval by itself,
 * and finding a payment does not depend on any of it.
 */

const MINUTE = 60_000;
const HOUR = 60 * MINUTE;
const SEED = `${'abandon '.repeat(11)}about`;

function defaults() {
  return loadConfig(
    {
      NODE_ENV: 'test',
      INTERNAL_KEY: 'test-internal-key-'.padEnd(64, 'k'),
      WEBHOOK_SECRET: 'test-webhook-secret-'.padEnd(64, 'w'),
      ETHEREUM_RPC_PRIMARY_URL: 'https://primary.example/key',
    },
    (path: string) => (path === DEFAULT_SECRET_PATHS.hdMnemonic ? SEED : null),
  );
}

async function gauge(metric: { get(): Promise<{ values: Array<{ value: number }> }> }) {
  return (await metric.get()).values[0].value;
}

async function skipped(reason: string): Promise<number> {
  return (
    (await reconciliationSkippedTotal.get()).values.find((v) => v.labels.reason === reason)
      ?.value ?? 0
  );
}

beforeEach(() => {
  vi.useFakeTimers();
  vi.setSystemTime(new Date('2026-12-28T00:00:00Z'));
});
afterEach(() => vi.useRealTimers());

/** A real Reconciler with no deposits; rounds are counted by the finality question each one starts with. */
function scheduled(intervalMs: number) {
  const age = { seconds: 900 };
  const broken = { value: false };
  const roundsAt: number[] = [];
  const started = Date.now();
  const reconciler = new Reconciler({
    registry: new DepositRegistry(),
    finality: (): FinalityStatus => {
      roundsAt.push((Date.now() - started) / MINUTE);
      if (broken.value) throw new Error('unexpected');
      return {
        state: 'ok',
        snapshot: { number: 100n, timestamp: 0, readAt: Date.now(), provider: 'p' },
        ageSeconds: age.seconds,
        lastError: null,
      };
    },
    scannedBlock: () => 100n,
    reader: {
      read: async () => ({ ETH: 0n, tokens: {} }),
      configuredSymbols: () => [],
    },
    fuel: new FuelLedger(),
    intervalMs,
    maxFinalizedAgeSeconds: 1500,
  });
  return { reconciler, age, broken, roundsAt };
}

describe('T180 — a round every 6 hours; a skipped one again after 1 hour', () => {
  it('the default interval is 6 hours', () => {
    expect(defaults().reconciliation.intervalMs).toBe(6 * HOUR);
    expect(SKIPPED_ROUND_RETRY_MS).toBe(HOUR);
  });

  it('completed rounds are 6 hours apart', async () => {
    const { reconciler, roundsAt } = scheduled(defaults().reconciliation.intervalMs);
    reconciler.start();
    await vi.advanceTimersByTimeAsync(2 * MINUTE + 12 * HOUR);
    expect(roundsAt).toEqual([2, 362, 722]);
    reconciler.stop();
  });

  it('a skipped round is tried again after 1 hour, not 6; the rhythm returns once one completes', async () => {
    const { reconciler, roundsAt, age } = scheduled(defaults().reconciliation.intervalMs);
    const before = await skipped('finalized_stale');
    age.seconds = 1501;
    reconciler.start();
    await vi.advanceTimersByTimeAsync(2 * MINUTE + HOUR - 1);
    expect(roundsAt).toEqual([2]);
    await vi.advanceTimersByTimeAsync(1);
    expect(roundsAt).toEqual([2, 62]);
    age.seconds = 900;
    await vi.advanceTimersByTimeAsync(HOUR);
    expect(roundsAt).toEqual([2, 62, 122]); // completed
    await vi.advanceTimersByTimeAsync(6 * HOUR - 1);
    expect(roundsAt).toHaveLength(3);
    await vi.advanceTimersByTimeAsync(1);
    expect(roundsAt).toEqual([2, 62, 122, 482]);
    expect(await skipped('finalized_stale')).toBe(before + 2);
    reconciler.stop();
  });

  it('a round that breaks off unexpectedly is counted and tried again after 1 hour', async () => {
    const { reconciler, roundsAt, broken } = scheduled(6 * HOUR);
    const before = await skipped('read_failed');
    broken.value = true;
    reconciler.start();
    await vi.advanceTimersByTimeAsync(2 * MINUTE);
    broken.value = false;
    expect(await skipped('read_failed')).toBe(before + 1);
    await vi.advanceTimersByTimeAsync(HOUR);
    expect(roundsAt).toEqual([2, 62]);
    reconciler.stop();
  });

  it('an interval shorter than the retry stays the interval, and stop() ends the rounds', async () => {
    const { reconciler, roundsAt, age } = scheduled(10 * MINUTE);
    age.seconds = 1501;
    reconciler.start();
    await vi.advanceTimersByTimeAsync(12 * MINUTE);
    expect(roundsAt).toEqual([2, 12]);
    reconciler.stop();
    await vi.advanceTimersByTimeAsync(24 * HOUR);
    expect(roundsAt).toHaveLength(2);
  });
});

describe('T180 — alarms that watch the reconciliation', () => {
  const rules = readFileSync(
    resolve(__dirname, '../../../infra/grafana/provisioning/alerting/rules.yml'),
    'utf8',
  ).replace(/\r\n/g, '\n');
  const block = (uid: string) => {
    const start = rules.indexOf(`- uid: ${uid}\n`);
    return rules.slice(start, rules.indexOf('\n      - uid: ', start + 1));
  };

  it('T229: a restart does not pass for a completed round', async () => {
    const { reconciler, age } = scheduled(6 * HOUR);
    age.seconds = 1501; // every round is skipped
    expect((await reconciliationLastSuccess.get()).values).toEqual([]);
    reconciler.start();
    await vi.advanceTimersByTimeAsync(2 * HOUR);
    expect((await reconciliationLastSuccess.get()).values).toEqual([]);
    age.seconds = 900;
    await vi.advanceTimersByTimeAsync(HOUR);
    expect(await gauge(reconciliationLastSuccess)).toBeGreaterThan(0);
    reconciler.stop();
  });

  it('ethereum-reconciliation-stale: quiet at 14 hours, over its threshold at 16', async () => {
    const { reconciler, age } = scheduled(defaults().reconciliation.intervalMs);
    reconciler.start();
    await vi.advanceTimersByTimeAsync(2 * MINUTE);
    const completedAt = Date.now() / 1000;
    expect(await gauge(reconciliationLastSuccess)).toBe(completedAt);
    age.seconds = 1501; // from now on every round is skipped

    const rule = block('ethereum-reconciliation-stale');
    expect(rule).toContain(
      'expr: ((time() - max(skinora_ethereum_reconciliation_last_success_timestamp_seconds)) / max(skinora_ethereum_reconciliation_interval_seconds)) or ',
    );
    const limit = Number(/type: gt\s+params: \[([0-9.]+)\]/.exec(rule)![1]);
    const ratio = async () =>
      (Date.now() / 1000 - (await gauge(reconciliationLastSuccess))) /
      (await gauge(reconciliationIntervalSeconds));

    await vi.advanceTimersByTimeAsync(14 * HOUR);
    expect(await ratio()).toBeLessThan(limit);
    await vi.advanceTimersByTimeAsync(2 * HOUR);
    expect(await ratio()).toBeGreaterThan(limit);
    expect((limit * (await gauge(reconciliationIntervalSeconds))) / 3600).toBe(15);
    reconciler.stop();
  });

  it.each(['ethereum-deposit-balance-mismatch', 'ethereum-deposit-native-eth'])(
    '%s looks further back than one interval, so it does not close before the next round',
    (uid) => {
      const rule = block(uid);
      const hours = Number(/increase\([a-z_]+\[(\d+)h\]\)/.exec(rule)![1]);
      expect(hours).toBe(7);
      expect(hours * HOUR).toBeGreaterThan(defaults().reconciliation.intervalMs);
      expect([...rule.matchAll(/from: (\d+)/g)].map((m) => Number(m[1]))).toEqual([
        hours * 3600,
        hours * 3600,
      ]);
      expect(rule).toContain('6 saatlik mutabakat');
      expect(rule).not.toMatch(/Saatlik mutabakat/);
    },
  );
});

describe('T180 — an incoming payment is found as fast as before', () => {
  /** The real service over a fake chain: seconds from the block's finality to the webhook. */
  async function detectionSeconds(env: Record<string, string>): Promise<number> {
    const config = loadConfig(
      {
        NODE_ENV: 'test',
        INTERNAL_KEY: 'test-internal-key-'.padEnd(64, 'k'),
        WEBHOOK_SECRET: 'test-webhook-secret-'.padEnd(64, 'w'),
        ETHEREUM_RPC_PRIMARY_URL: 'https://primary.example/key',
        ETHEREUM_USDT_CONTRACT: USDT,
        ETHEREUM_USDC_CONTRACT: USDC,
        ...env,
      },
      (path: string) => (path === DEFAULT_SECRET_PATHS.hdMnemonic ? SEED : null),
    );
    const chain = new FakeEthereumChain({ chainId: config.chainId });
    chain.mineTo(300n);
    chain.finalize(224n);
    vi.setSystemTime(chain.timestampOf(300n) * 1000);
    const rpc = new EthereumRpcClient({
      providers: config.rpc.providers,
      chainId: config.chainId,
      timeoutMs: config.rpc.timeoutMs,
      failoverCooldownMs: config.rpc.failoverCooldownMs,
      fetchFn: chain.fetchFn,
    });
    const detectedAt: number[] = [];
    const services = buildServices(config, rpc, {
      send: async (event) => {
        if (event === 'payment.detected') detectedAt.push(Date.now());
      },
    });
    services.start();
    services.registry.startActive({
      address: deposit(1),
      paymentAddressId: 'pa-1',
      transactionId: 'tx-1',
      expectedContract: USDT,
      expectedSymbol: 'USDT',
    });
    // Past the first reconciliation round, so the next one is a full interval away.
    await vi.advanceTimersByTimeAsync(6 * MINUTE + 7_000);
    chain.mine([{ contract: USDT, from: BUYER, to: deposit(1), value: 20_000_000n }]);
    chain.mineTo(320n);
    chain.finalize(320n);
    const finalizedAt = Date.now();
    await vi.advanceTimersByTimeAsync(2 * MINUTE);
    services.stop();
    expect(detectedAt).toHaveLength(1);
    return (detectedAt[0] - finalizedAt) / 1000;
  }

  it('takes the same time with the 6-hour default and with the old hourly interval', async () => {
    const now = await detectionSeconds({});
    const before = await detectionSeconds({ ETHEREUM_RECONCILIATION_INTERVAL_MS: '3600000' });
    expect(now).toBe(before);
    // Bounded by the head reading (30 s) plus one scanner pass (15 s).
    expect(now).toBeGreaterThan(0);
    expect(now).toBeLessThanOrEqual(45);
    expect(defaults().finality.pollIntervalMs).toBe(30_000);
    expect(defaults().monitor.tickIntervalMs).toBe(15_000);
  });
});
