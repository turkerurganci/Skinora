import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { loadConfig, DEFAULT_SECRET_PATHS } from '../config/index.js';
import type { FinalityStatus } from '../finality/FinalityTracker.js';
import { logger } from '../logger.js';
import {
  nativeEthReceivedTotal,
  reconciliationIntervalSeconds,
  reconciliationLastSuccess,
  reconciliationMismatchTotal,
} from '../metrics.js';
import { DepositRegistry } from '../monitor/DepositRegistry.js';
import { EthereumRpcClient } from '../rpc/RpcClient.js';
import { FakeEthereumChain } from '../testing/FakeEthereumChain.js';
import { BUYER, USDC, USDT, deposit } from '../testing/monitorHarness.js';
import { buildServices } from '../wiring.js';
import { FuelLedger } from './FuelLedger.js';
import { Reconciler } from './Reconciler.js';

/**
 * T180 doğrulaması, B-1 (⚠ PARA görünürlüğü) — deposits a full round left out,
 * because their past blocks were still being read, are read by an interim round
 * one hour later instead of a whole interval later.
 */

const MINUTE = 60_000;
const HOUR = 60 * MINUTE;
const SEED = `${'abandon '.repeat(11)}about`;

const RULES = readFileSync(
  resolve(__dirname, '../../../infra/grafana/provisioning/alerting/rules.yml'),
  'utf8',
).replace(/\r\n/g, '\n');

function rule(uid: string): { expr: string; threshold: number } {
  const start = RULES.indexOf(`- uid: ${uid}\n`);
  const block = RULES.slice(start, RULES.indexOf('\n      - uid: ', start + 1));
  return {
    expr: /^\s+expr: (.+)$/m.exec(block)![1],
    threshold: Number(/type: gt\s+params: \[([0-9.]+)\]/.exec(block)![1]),
  };
}

beforeEach(() => {
  vi.useFakeTimers();
  vi.setSystemTime(new Date('2026-12-29T00:00:00Z'));
});
afterEach(() => {
  vi.restoreAllMocks();
  vi.useRealTimers();
});

/** A real Reconciler and registry; the test decides which deposits are read back. */
function harness(intervalMs = 6 * HOUR) {
  const started = Date.now();
  const minute = () => (Date.now() - started) / MINUTE;
  const registry = new DepositRegistry();
  const age = { seconds: 900 };
  const broken = { value: false };
  /** [minute, deposits read] of every round that got as far as reading. */
  const reads: Array<[number, string]> = [];
  const rounds: number[] = [];
  const gate: { wait: Promise<void> | null } = { wait: null };
  const reconciler = new Reconciler({
    registry,
    finality: (): FinalityStatus => {
      rounds.push(minute());
      return {
        state: 'ok',
        snapshot: { number: 100n, timestamp: 0, readAt: Date.now(), provider: 'p' },
        ageSeconds: age.seconds,
        lastError: null,
      };
    },
    scannedBlock: () => 100n,
    reader: {
      read: async (address) => {
        reads.push([minute(), address]);
        if (gate.wait) await gate.wait;
        if (broken.value) throw new Error('provider down');
        return { ETH: 0n, tokens: { USDT: 0n } };
      },
      configuredSymbols: () => ['USDT'],
    },
    fuel: new FuelLedger(),
    intervalMs,
    maxFinalizedAgeSeconds: 1500,
  });
  const arm = (i: number, ready: boolean) => {
    registry.startActive({
      address: deposit(i),
      paymentAddressId: `pa-${i}`,
      transactionId: `tx-${i}`,
      expectedContract: USDT,
      expectedSymbol: 'USDT',
    });
    const scan = registry.entries().find((e) => e.address === deposit(i))!.scan;
    scan.scannedThrough = 100n;
    scan.history = ready ? null : { next: 10n, through: 100n };
    return scan;
  };
  return { reconciler, registry, arm, reads, rounds, age, broken, gate };
}

describe('T180 B-1 — an interim round reads only the deposits left out', () => {
  it('one hour later, only the left-out one; the full round keeps its time and then reads all', async () => {
    const { reconciler, arm, reads, rounds } = harness();
    arm(1, true);
    arm(2, true);
    const late = arm(3, false);
    reconciler.start();
    await vi.advanceTimersByTimeAsync(2 * MINUTE);
    late.history = null; // its history is read in the meantime
    await vi.advanceTimersByTimeAsync(6 * HOUR);
    expect(reads).toEqual([
      [2, deposit(1)],
      [2, deposit(2)],
      [62, deposit(3)],
      [362, deposit(1)],
      [362, deposit(2)],
      [362, deposit(3)],
    ]);
    expect(rounds).toEqual([2, 62, 362]); // nothing left out any more: no further interim round
    reconciler.stop();
  });

  it('never ready: interim rounds repeat hourly, the full round keeps its own time', async () => {
    const { reconciler, arm, reads, rounds } = harness();
    arm(1, true);
    arm(2, false);
    reconciler.start();
    await vi.advanceTimersByTimeAsync(2 * MINUTE + 12 * HOUR);
    expect(rounds).toEqual([2, 62, 122, 182, 242, 302, 362, 422, 482, 542, 602, 662, 722]);
    // The interim rounds had nothing to read; the full ones came every 6 hours.
    expect(reads).toEqual([
      [2, deposit(1)],
      [362, deposit(1)],
      [722, deposit(1)],
    ]);
    reconciler.stop();
  });

  it('interim rounds do not silence the stale alarm: only a full round counts as a success', async () => {
    const { reconciler, arm, age, rounds } = harness();
    arm(1, true);
    arm(2, false);
    reconciler.start();
    await vi.advanceTimersByTimeAsync(2 * MINUTE);
    const success = async () => (await reconciliationLastSuccess.get()).values[0].value;
    const fullAt = Date.now() / 1000;
    expect(await success()).toBe(fullAt);

    await vi.advanceTimersByTimeAsync(5 * HOUR); // five interim rounds completed
    expect(rounds).toHaveLength(6);
    expect(await success()).toBe(fullAt);

    age.seconds = 1501; // every full round is skipped from here on
    await vi.advanceTimersByTimeAsync(11 * HOUR);
    const interval = (await reconciliationIntervalSeconds.get()).values[0].value;
    expect((Date.now() / 1000 - (await success())) / interval).toBeGreaterThan(
      rule('ethereum-reconciliation-stale').threshold,
    );
    reconciler.stop();
  });

  it('a failed interim round is tried again after one hour, still only over the left-out deposits', async () => {
    const { reconciler, arm, reads, rounds, broken } = harness();
    arm(1, true);
    const late = arm(2, false);
    reconciler.start();
    await vi.advanceTimersByTimeAsync(2 * MINUTE);
    late.history = null;
    broken.value = true;
    await vi.advanceTimersByTimeAsync(HOUR);
    broken.value = false;
    await vi.advanceTimersByTimeAsync(5 * HOUR);
    expect(reads.slice(1, 3)).toEqual([
      [62, deposit(2)],
      [122, deposit(2)],
    ]);
    expect(rounds).toEqual([2, 62, 122, 362]);
    reconciler.stop();
  });

  it('a skipped full round is still tried again in full after one hour', async () => {
    const { reconciler, arm, reads, age } = harness();
    arm(1, true);
    arm(2, false);
    reconciler.start();
    await vi.advanceTimersByTimeAsync(2 * MINUTE + 5 * HOUR);
    age.seconds = 1501;
    await vi.advanceTimersByTimeAsync(HOUR); // the full round at 362 is skipped
    age.seconds = 900;
    await vi.advanceTimersByTimeAsync(HOUR);
    expect(reads).toEqual([
      [2, deposit(1)],
      [422, deposit(1)],
    ]);
    reconciler.stop();
  });

  it('a deposit no longer watched leaves the list', async () => {
    const { reconciler, registry, arm, reads, rounds } = harness();
    arm(1, true);
    arm(2, false);
    reconciler.start();
    await vi.advanceTimersByTimeAsync(2 * MINUTE);
    registry.stopActive(deposit(2));
    await vi.advanceTimersByTimeAsync(5 * HOUR);
    expect(rounds).toEqual([2, 62]); // the interim round at 62 found the list empty
    expect(reads).toEqual([[2, deposit(1)]]);
    reconciler.stop();
  });

  it('an interval of one hour or less has no interim round', async () => {
    for (const interval of [10 * MINUTE, HOUR]) {
      const { reconciler, arm, reads } = harness(interval);
      arm(1, true);
      arm(2, false);
      reconciler.start();
      await vi.advanceTimersByTimeAsync(2 * MINUTE + 2 * interval);
      expect(reads.map(([, address]) => address)).toEqual([deposit(1), deposit(1), deposit(1)]);
      reconciler.stop();
    }
  });

  it('every round logs its scope and how many deposits it left out', async () => {
    const info = vi.spyOn(logger, 'info');
    const { reconciler, arm } = harness();
    arm(1, true);
    const late = arm(2, false);
    arm(3, false);
    reconciler.start();
    await vi.advanceTimersByTimeAsync(2 * MINUTE);
    late.history = null;
    await vi.advanceTimersByTimeAsync(HOUR);
    const lines = info.mock.calls
      .filter((c) => (c as unknown[])[1] === 'Ethereum reconciliation round completed')
      .map((c) => c[0]);
    expect(lines).toEqual([
      expect.objectContaining({ scope: 'full', deposits: 1, leftOut: 2 }),
      expect.objectContaining({ scope: 'left_out', deposits: 1, leftOut: 1 }),
    ]);
    reconciler.stop();
  });

  it('B-6 — stop() while a round is running schedules nothing after it', async () => {
    const { reconciler, arm, rounds, gate } = harness();
    arm(1, true);
    let release = () => {};
    gate.wait = new Promise<void>((r) => (release = r));
    reconciler.start();
    await vi.advanceTimersByTimeAsync(2 * MINUTE);
    reconciler.stop();
    release();
    await vi.advanceTimersByTimeAsync(24 * HOUR);
    expect(rounds).toEqual([2]);
    expect(vi.getTimerCount()).toBe(0);
  });
});

describe('T180 B-1, B-2 — the real service after a restart', () => {
  const total = async (metric: { get(): Promise<{ values: Array<{ value: number }> }> }) => {
    const { values } = await metric.get();
    // No series yet is not the same as 0: Prometheus has no sample to count from.
    return values.length === 0 ? null : values.reduce((s, v) => s + v.value, 0);
  };

  /**
   * Restarts the service with one deposit allocated `ageHours` ago that got a
   * token transfer the logs do not show and native ETH; returns the minute each
   * alarm would see its first event.
   */
  async function foundAt(ageHours: number) {
    reconciliationMismatchTotal.reset();
    nativeEthReceivedTotal.reset();
    const config = loadConfig(
      {
        NODE_ENV: 'test',
        INTERNAL_KEY: 'test-internal-key-'.padEnd(64, 'k'),
        WEBHOOK_SECRET: 'test-webhook-secret-'.padEnd(64, 'w'),
        ETHEREUM_RPC_PRIMARY_URL: 'https://primary.example/key',
        ETHEREUM_USDT_CONTRACT: USDT,
        ETHEREUM_USDC_CONTRACT: USDC,
      },
      (path: string) => (path === DEFAULT_SECRET_PATHS.hdMnemonic ? SEED : null),
    );
    const chain = new FakeEthereumChain({ chainId: config.chainId });
    const finalizedFor = (n: bigint) => ((n - 64n) / 32n) * 32n;
    let latest = 8_000n;
    const watchFromBlock = finalizedFor(latest) - BigInt(ageHours * 300);
    chain.mineTo(watchFromBlock + 5n);
    chain.mine(
      [{ contract: USDT, from: BUYER, to: deposit(1), value: 7_000_000n, hiddenFromLogs: true }],
      [{ to: deposit(1), wei: 10n ** 16n }],
    );
    chain.mineTo(latest);
    chain.finalize(finalizedFor(latest));
    vi.setSystemTime(chain.timestampOf(latest) * 1000);

    const rpc = new EthereumRpcClient({
      providers: config.rpc.providers,
      chainId: config.chainId,
      timeoutMs: config.rpc.timeoutMs,
      failoverCooldownMs: config.rpc.failoverCooldownMs,
      fetchFn: chain.fetchFn,
    });
    const services = buildServices(config, rpc, { send: async () => undefined });
    const atStart = { token: await total(reconciliationMismatchTotal) };
    services.start();
    const startedAt = Date.now();
    // The backend re-arms its open addresses once a minute (EnsurePaymentMonitorJob).
    await vi.advanceTimersByTimeAsync(MINUTE);
    services.registry.startActive({
      address: deposit(1),
      paymentAddressId: 'pa-1',
      transactionId: 'tx-1',
      expectedContract: USDT,
      expectedSymbol: 'USDT',
      cadence: 'HOLDING',
      watchFromBlock,
    });
    const found: { token: number | null; eth: number | null } = { token: null, eth: null };
    while (Date.now() - startedAt < 70 * MINUTE) {
      await vi.advanceTimersByTimeAsync(12_000);
      chain.mineTo(++latest);
      if (finalizedFor(latest) > chain.finalized) chain.finalize(finalizedFor(latest));
      const minute = Math.floor((Date.now() - startedAt) / MINUTE);
      if (found.token === null && (await total(reconciliationMismatchTotal))) found.token = minute;
      if (found.eth === null && (await total(nativeEthReceivedTotal))) found.eth = minute;
    }
    services.stop();
    return { found, atStart, atEnd: await total(reconciliationMismatchTotal) };
  }

  it.each([
    [1, 2],
    [5, 62],
    [10, 62],
    [23, 62],
  ])(
    'a deposit %i h old: a missed transfer and native ETH are found after ~%i minutes',
    async (ageHours, minute) => {
      const { found } = await foundAt(ageHours);
      expect(found).toEqual({ token: minute, eth: minute });
    },
    60_000,
  );

  it('the first mismatch after a start raises ethereum-deposit-balance-mismatch', async () => {
    const { atStart, atEnd } = await foundAt(1);
    const { expr, threshold } = rule('ethereum-deposit-balance-mismatch');
    expect(expr).toContain(`sum(increase(${(await reconciliationMismatchTotal.get()).name}[`);
    expect(atStart.token).toBe(0); // a sample exists before the first event
    expect(atEnd! - atStart.token!).toBeGreaterThan(threshold);
    const assets = (await reconciliationMismatchTotal.get()).values.map((v) => v.labels.asset);
    expect(assets.sort()).toEqual(['USDC', 'USDT']);
  }, 60_000);
});
