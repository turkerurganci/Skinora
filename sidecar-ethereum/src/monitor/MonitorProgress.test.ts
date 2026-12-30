import { describe, expect, it } from 'vitest';
import client from 'prom-client';
import { FuelLedger } from '../reconcile/FuelLedger.js';
import { Reconciler } from '../reconcile/Reconciler.js';
import {
  BUYER,
  HOT,
  SPAM,
  T0,
  USDC,
  USDT,
  deposit,
  monitorHarness,
  type Sent,
} from '../testing/monitorHarness.js';
import { DepositRegistry } from './DepositRegistry.js';
import type { PaymentScanner } from './PaymentScanner.js';

/**
 * T198 (08 §11.4 and Ö7, ⚠ PARA) — `progress(address)`: up to when every
 * transfer of the expected token is read AND accepted by the backend. The
 * backend cancels an unpaid order on it, so the failure that matters is an
 * early or a too-late-in-time `OK`.
 */

type Harness = ReturnType<typeof monitorHarness>;

const D = deposit(1);
const NOT_KNOWN = { deliveredThroughBlock: null, deliveredThroughTime: null };
const CATCHING_UP = { state: 'CATCHING_UP', ...NOT_KNOWN };
const REFUSED = { state: 'REFUSED_EVENT', ...NOT_KNOWN };
const NOT_WATCHED = { state: 'NOT_WATCHED', ...NOT_KNOWN };

const ok = (h: Harness, block: bigint) => ({
  state: 'OK',
  deliveredThroughBlock: block,
  deliveredThroughTime: h.chain.timestampOf(block),
});

/** A scanner past its boot with D armed from the block it was derived at, read up to block 100. */
async function watched(options: Parameters<typeof monitorHarness>[0] = {}) {
  const h = monitorHarness(options);
  h.chain.mineTo(100n);
  h.chain.finalize(100n);
  await h.scanner.tick();
  h.arm(D, { watchFromBlock: 90n });
  await h.scanner.tick();
  expect(h.scanner.progress(D)).toEqual(ok(h, 100n));
  return h;
}

function pay(h: Harness, contract = USDT, value = 5_000_000n) {
  return h.chain.mine([{ contract, from: BUYER, to: D, value }]);
}

async function finalizeAndTick(h: Harness, block: bigint, scanner: PaymentScanner = h.scanner) {
  h.chain.mineTo(block);
  h.chain.finalize(block);
  await scanner.tick();
}

async function refusedGauge(): Promise<Record<string, number>> {
  const metric = await client.register
    .getSingleMetric('skinora_ethereum_monitor_refused_events')!
    .get();
  return Object.fromEntries(metric.values.map((v) => [v.labels.token_class, v.value]));
}

describe('which block the time comes from', () => {
  it('is the finalized head the scan has passed — not the latest block, not the clock', async () => {
    const h = await watched();
    h.chain.mineTo(180n);
    h.chain.finalize(150n);
    // The new head exists, but nothing has read up to it yet.
    expect(h.scanner.progress(D)).toEqual(ok(h, 100n));
    await h.scanner.tick();
    expect(h.scanner.progress(D)).toEqual(ok(h, 150n));
    expect(h.scanner.progress(D).deliveredThroughTime! * 1000).toBeLessThan(h.clock.now);
  });

  it('does not move while the chain does not finalize, however much time passes', async () => {
    const h = await watched();
    h.clock.now += 3_600_000;
    h.chain.mineTo(400n);
    await h.scanner.tick();
    expect(h.scanner.progress(D)).toEqual(ok(h, 100n));
  });

  it('a payment only in latest does not hold it back, and the reported time is before that payment', async () => {
    const h = await watched();
    const p = pay(h);
    await h.scanner.tick();
    const t = h.scanner.progress(D).deliveredThroughTime!;
    expect(t).toBeLessThan(h.chain.timestampOf(p.block));
  });

  it('a head time ahead of the clock, zero or negative is not used', async () => {
    for (const bad of [T0 / 1000 + 1, 0, -5, Number.NaN]) {
      const h = await watched();
      h.head.timestamp = bad;
      await finalizeAndTick(h, 120n);
      expect(h.scanner.scannedBlock()).toBe(120n); // reading goes on — P2P unchanged
      const p = h.scanner.progress(D);
      if (p.state === 'OK') expect(p.deliveredThroughTime).toBe(h.chain.timestampOf(100n));
      else expect(p).toEqual(CATCHING_UP);
    }
  });

  it('a backward head (lagging provider) keeps the last value', async () => {
    const h = await watched();
    h.head.override = 80n;
    await h.scanner.tick();
    expect(h.scanner.progress(D)).toEqual(ok(h, 100n));
  });
});

describe('a report that is not accepted yet', () => {
  it.each([0, 500, 503, 401, 429])(
    'delayed: status %i keeps the last value until the payment is accepted',
    async (status) => {
      const h = await watched();
      const p = pay(h);
      h.failAt.set(1, status);
      h.failAt.set(2, status);
      await finalizeAndTick(h, 130n);
      for (let i = 0; i < 2; i++) {
        const seen = h.scanner.progress(D);
        // Either it still reports the old time or it waits; never past the payment.
        expect(seen.deliveredThroughTime ?? 0).toBeLessThan(h.chain.timestampOf(p.block));
        await h.scanner.tick();
      }
      expect(h.sent.map((s) => s.event)).toEqual(['payment.detected', 'payment.confirmed']);
      expect(h.scanner.progress(D)).toEqual(ok(h, 130n));
    },
  );

  it('split: detected accepted, confirmed not — still waits; both accepted — goes on', async () => {
    const h = await watched();
    const p = pay(h);
    h.failAt.set(2, 503); // the confirmation
    await finalizeAndTick(h, 130n);
    expect(h.sent.map((s) => s.event)).toEqual(['payment.detected']);
    expect(h.scanner.progress(D).deliveredThroughTime ?? 0).toBeLessThan(
      h.chain.timestampOf(p.block),
    );
    await h.scanner.tick();
    expect(h.scanner.progress(D)).toEqual(ok(h, 130n));
  });

  it('while the report is on its way the value is the old one', async () => {
    const h = await watched();
    const p = pay(h);
    const during: Array<number | null> = [];
    h.answers.result = () => {
      during.push(h.scanner.progress(D).deliveredThroughTime);
      return 'Applied';
    };
    await finalizeAndTick(h, 130n);
    expect(during).toHaveLength(2);
    for (const t of during) expect(t ?? 0).toBeLessThan(h.chain.timestampOf(p.block));
  });

  it('a head read in several requests moves the value only when the whole head is read', async () => {
    const h = await watched({ providerRange: 1_000 });
    pay(h);
    h.chain.mineTo(1_500n);
    pay(h);
    h.failAt.set(3, 503); // the second payment, in a later chunk of 1,000 blocks
    await finalizeAndTick(h, 2_500n);
    expect(h.scanner.scannedBlock()).toBeGreaterThan(100n);
    expect(h.scanner.scannedBlock()).toBeLessThan(2_500n);
    expect(h.scanner.progress(D).deliveredThroughTime ?? 0).toBeLessThanOrEqual(
      h.chain.timestampOf(100n),
    );
    await h.scanner.tick();
    expect(h.scanner.progress(D)).toEqual(ok(h, 2_500n));
  });

  it('one deposit’s stuck report does not let another deposit’s value pass the unread blocks', async () => {
    const h = await watched();
    const other = deposit(2);
    h.arm(other, { watchFromBlock: 90n });
    await h.scanner.tick();
    pay(h);
    h.failAt.set(1, 503);
    await finalizeAndTick(h, 130n);
    expect(h.scanner.progress(other).deliveredThroughTime ?? 0).toBeLessThanOrEqual(
      h.chain.timestampOf(100n),
    );
  });
});

describe('a refused report of the expected token → REFUSED_EVENT', () => {
  const refusals: Array<[string, (h: Harness, attempt: number) => void]> = [
    ['400', (h, n) => h.failAt.set(n, 400)],
    ['409', (h, n) => h.failAt.set(n, 409)],
    ['404', (h, n) => h.failAt.set(n, 404)],
    ['200 Unknown', (h, n) => h.resultAt.set(n, 'Unknown')],
    ['200 Invalid', (h, n) => h.resultAt.set(n, 'Invalid')],
    ['200 with a result nobody knows', (h, n) => h.resultAt.set(n, 'applied')],
    ['200 with an unreadable body', (h, n) => h.resultAt.set(n, null)],
  ];

  it.each(refusals)('%s on payment.detected', async (_name, refuse) => {
    const h = await watched();
    pay(h);
    refuse(h, 1);
    await finalizeAndTick(h, 130n);
    expect(h.scanner.progress(D)).toEqual(REFUSED);
    // Not sent again, and nothing later unlocks it (08 §11.4: only a restart does).
    const attempts = h.attempts();
    await finalizeAndTick(h, 160n);
    expect(h.attempts()).toBe(attempts);
    expect(h.scanner.progress(D)).toEqual(REFUSED);
  });

  it.each(refusals)('%s on payment.confirmed only', async (_name, refuse) => {
    const h = await watched();
    pay(h);
    refuse(h, 2);
    await finalizeAndTick(h, 130n);
    expect(h.scanner.progress(D)).toEqual(REFUSED);
  });

  it.each(['Applied', 'Idempotent'])('control: 200 %s is acceptance', async (result) => {
    const h = await watched();
    pay(h);
    h.answers.result = () => result;
    await finalizeAndTick(h, 130n);
    expect(h.scanner.progress(D)).toEqual(ok(h, 130n));
  });

  it('a second payment that is accepted does not cover the refused one', async () => {
    const h = await watched();
    pay(h);
    h.resultAt.set(1, 'Unknown');
    await finalizeAndTick(h, 130n);
    pay(h);
    await finalizeAndTick(h, 160n);
    expect(h.sent).toHaveLength(4);
    expect(h.scanner.progress(D)).toEqual(REFUSED);
  });

  it('a refused late payment locks the post-cancel watch as well', async () => {
    const h = await watched();
    h.registry.stopActive(D);
    h.registry.startPostCancel({
      address: D,
      paymentAddressId: 'pa',
      transactionId: 'tx',
      expectedContract: USDT,
      expectedSymbol: 'USDT',
      watchFromBlock: 90n,
      cancelledAt: new Date(h.clock.now),
    });
    pay(h);
    h.resultAt.set(1, 'Unknown');
    await finalizeAndTick(h, 130n);
    expect(h.sent.map((s) => s.event)).toEqual(['payment.late_detected']);
    expect(h.scanner.progress(D)).toEqual(REFUSED);
  });

  it('the lock survives the hand-over from the active to the post-cancel watch', async () => {
    const h = await watched();
    pay(h);
    h.failAt.set(1, 400);
    await finalizeAndTick(h, 130n);
    h.registry.stopActive(D);
    h.registry.startPostCancel({
      address: D,
      paymentAddressId: 'pa',
      transactionId: 'tx',
      expectedContract: USDT,
      expectedSymbol: 'USDT',
      watchFromBlock: 90n,
      cancelledAt: new Date(h.clock.now),
    });
    expect(h.scanner.progress(D)).toEqual(REFUSED);
  });

  it('a refusal in a deposit’s history (read back after a restart) locks it too', async () => {
    const h = monitorHarness({ restartLookbackBlocks: 50, catchUpBlocksPerTick: 200 });
    h.chain.mineTo(95n);
    pay(h);
    h.chain.mineTo(2_000n);
    h.chain.finalize(2_000n);
    await h.scanner.tick();
    h.arm(D, { watchFromBlock: 90n });
    h.answers.result = () => 'Unknown';
    for (let i = 0; i < 30; i++) {
      await h.scanner.tick();
      expect(h.scanner.progress(D).state).not.toBe('OK');
    }
    expect(h.scanner.progress(D)).toEqual(REFUSED);
  });
});

describe('a refused report of another token does not lock the deposit', () => {
  it.each([
    ['junk', SPAM, 'spam_token', 'spam_token.incoming'],
    ['wrong', USDC, 'wrong_token', 'wrong_token.incoming'],
  ])('%s token: refused, counted, and the value goes on', async (_n, contract, tokenClass) => {
    for (const refuse of [
      (h: Harness) => h.failAt.set(1, 400),
      (h: Harness) => h.resultAt.set(1, 'Invalid'),
    ]) {
      const h = await watched();
      const before = await refusedGauge();
      pay(h, contract);
      refuse(h);
      await finalizeAndTick(h, 130n);
      expect(h.attempts()).toBe(1);
      expect(h.scanner.progress(D)).toEqual(ok(h, 130n));
      const after = await refusedGauge();
      expect(after[tokenClass]).toBe((before[tokenClass] ?? 0) + 1);
      expect(after.expected).toBe(before.expected);
      await finalizeAndTick(h, 160n);
      expect(h.scanner.progress(D)).toEqual(ok(h, 160n));
    }
  });

  it('a refused junk token beside a refused payment: the payment still locks', async () => {
    const h = await watched();
    h.chain.mine([
      { contract: SPAM, from: BUYER, to: D, value: 1n },
      { contract: USDT, from: BUYER, to: D, value: 5n },
    ]);
    h.answers.result = () => 'Invalid';
    await finalizeAndTick(h, 130n);
    expect(h.scanner.progress(D)).toEqual(REFUSED);
  });
});

describe('restart', () => {
  it('NOT_WATCHED → CATCHING_UP → OK; the old payment is delivered again before the first OK', async () => {
    const before = await watched({ restartLookbackBlocks: 100, catchUpBlocksPerTick: 300 });
    const p = pay(before);
    await finalizeAndTick(before, 2_000n);
    expect(before.scanner.progress(D).state).toBe('OK');
    before.sent.length = 0;

    // A new process: empty registry, empty scanner.
    const registry = new DepositRegistry({ clock: () => new Date(before.clock.now) });
    const scanner = before.makeScanner(registry);
    expect(scanner.progress(D)).toEqual(NOT_WATCHED);
    await scanner.tick();
    expect(scanner.progress(D)).toEqual(NOT_WATCHED);

    registry.startActive({
      address: D,
      paymentAddressId: 'pa',
      transactionId: 'tx',
      expectedContract: USDT,
      expectedSymbol: 'USDT',
      watchFromBlock: 90n,
    });
    expect(scanner.progress(D)).toEqual(CATCHING_UP);
    const states: string[] = [];
    for (let i = 0; i < 40 && states.at(-1) !== 'OK'; i++) {
      await scanner.tick();
      const progress = scanner.progress(D);
      states.push(progress.state);
      if (progress.state === 'OK') {
        expect(before.sent.map((s) => [s.event, s.data.txHash])).toEqual([
          ['payment.detected', p.txHashes[0]],
          ['payment.confirmed', p.txHashes[0]],
        ]);
        expect(progress).toEqual(ok(before, 2_000n));
      }
    }
    expect(states.length).toBeGreaterThan(1);
    expect(new Set(states.slice(0, -1))).toEqual(new Set(['CATCHING_UP']));
    expect(states.at(-1)).toBe('OK');
  });

  it('clears a refusal: the deposit is read from its start again', async () => {
    const h = await watched();
    pay(h);
    h.failAt.set(1, 400);
    await finalizeAndTick(h, 130n);
    expect(h.scanner.progress(D)).toEqual(REFUSED);

    const registry = new DepositRegistry({ clock: () => new Date(h.clock.now) });
    const scanner = h.makeScanner(registry);
    await scanner.tick();
    registry.startActive({
      address: D,
      paymentAddressId: 'pa',
      transactionId: 'tx',
      expectedContract: USDT,
      expectedSymbol: 'USDT',
      watchFromBlock: 90n,
    });
    h.sent.length = 0;
    await scanner.tick();
    expect(h.sent.map((s) => s.event)).toEqual(['payment.detected', 'payment.confirmed']);
    expect(scanner.progress(D)).toEqual(ok(h, 130n));
  });

  it('a deposit without a persisted start block is never OK: its past is not known to be read', async () => {
    const h = monitorHarness();
    h.chain.mineTo(100n);
    h.chain.finalize(100n);
    await h.scanner.tick();
    h.arm(D);
    for (const block of [110n, 120n, 130n]) {
      await finalizeAndTick(h, block);
      expect(h.scanner.progress(D)).toEqual(CATCHING_UP);
    }
  });

  it('armed again with an earlier start block: waits until the blocks before the old start are read', async () => {
    const h = monitorHarness();
    h.chain.mineTo(50n);
    const early = pay(h);
    h.chain.mineTo(100n);
    h.chain.finalize(100n);
    await h.scanner.tick();
    h.arm(D, { watchFromBlock: 90n });
    await h.scanner.tick();
    expect(h.scanner.progress(D)).toEqual(ok(h, 100n));
    expect(h.sent).toEqual([]);

    // Asked before the next tick: the scan has not gone back to block 40 yet.
    h.arm(D, { watchFromBlock: 40n });
    expect(h.scanner.progress(D)).toEqual(CATCHING_UP);

    await finalizeAndTick(h, 110n);
    expect(h.sent.map((s) => [s.event, s.data.txHash])).toEqual([
      ['payment.detected', early.txHashes[0]],
      ['payment.confirmed', early.txHashes[0]],
    ]);
    expect(h.scanner.progress(D)).toEqual(ok(h, 110n));
  });

  it('an address in both lists: the answer is about the post-cancel entry, the one that is scanned', async () => {
    const h = monitorHarness();
    h.chain.mineTo(100n);
    h.chain.finalize(100n);
    await h.scanner.tick();
    h.registry.startPostCancel({
      address: D,
      paymentAddressId: 'pa',
      transactionId: 'tx',
      expectedContract: USDT,
      expectedSymbol: 'USDT',
      watchFromBlock: 90n,
      cancelledAt: new Date(h.clock.now),
    });
    h.arm(D, { watchFromBlock: 90n }); // drift: active started beside it, with a scan state of its own
    await h.scanner.tick();
    const listed = h.registry.entries();
    expect(listed.map((e) => e.kind)).toEqual(['post_cancel']);
    expect(h.registry.find(D)).toBe(listed[0]);
    expect(h.scanner.progress(D)).toEqual(ok(h, 100n));
    // With the post-cancel one gone the active one answers, and it has read nothing yet.
    h.registry.stopPostCancel(D);
    expect(h.registry.find(D)?.kind).toBe('active');
    expect(h.scanner.progress(D)).toEqual(CATCHING_UP);
  });

  it('armed but not picked up by a tick yet → CATCHING_UP', async () => {
    const h = await watched();
    const fresh = deposit(9);
    h.arm(fresh, { watchFromBlock: 100n });
    expect(h.scanner.progress(fresh)).toEqual(CATCHING_UP);
  });

  it('no longer watched → NOT_WATCHED', async () => {
    const h = await watched();
    h.registry.stopActive(D);
    expect(h.scanner.progress(D)).toEqual(NOT_WATCHED);
  });
});

describe('the provider contradicts itself → no progress until a restart', () => {
  it('reorg above the finalized head changes nothing', async () => {
    const h = await watched();
    const orphan = pay(h);
    h.chain.mineTo(orphan.block + 5n);
    await h.scanner.tick();
    h.chain.reorg(orphan.block);
    const kept = pay(h, USDT, 9_000_000n);
    await finalizeAndTick(h, kept.block + 10n);
    expect(h.sent.map((s) => s.data.txHash)).toEqual([kept.txHashes[0], kept.txHashes[0]]);
    expect(h.scanner.progress(D)).toEqual(ok(h, kept.block + 10n));
  });

  it('the same finalized height with another hash', async () => {
    const h = await watched();
    h.head.hash = '0xother';
    await h.scanner.tick();
    expect(h.scanner.progress(D)).toEqual(CATCHING_UP);
    h.head.hash = undefined;
    await finalizeAndTick(h, 150n);
    expect(h.scanner.progress(D)).toEqual(CATCHING_UP);
  });

  it('a higher finalized head that is not later in time', async () => {
    const h = await watched();
    h.head.timestamp = h.chain.timestampOf(100n);
    await finalizeAndTick(h, 101n);
    expect(h.scanner.progress(D)).toEqual(CATCHING_UP);
  });

  type RawLog = Record<string, unknown>;
  it.each<[string, (l: RawLog) => RawLog]>([
    ['a removed log', (l) => ({ ...l, removed: true })],
    ['a log outside the asked range', (l) => ({ ...l, blockNumber: '0x1' })],
    ['an unreadable transfer of an allowlisted token', (l) => ({ ...l, data: '0x' })],
  ])('%s: the transfer is not reported, so the time does not pass it', async (_n, tamper) => {
    const h = await watched();
    pay(h);
    h.chain.tamperLogs = (logs) => logs.map(tamper);
    await finalizeAndTick(h, 130n);
    expect(h.sent).toEqual([]);
    expect(h.scanner.progress(D)).toEqual(CATCHING_UP);
    h.chain.tamperLogs = null;
    await finalizeAndTick(h, 160n);
    expect(h.scanner.progress(D)).toEqual(CATCHING_UP);
  });

  it('an ERC-721 Transfer of an unknown contract is not a contradiction', async () => {
    const h = await watched();
    h.chain.mine([
      { contract: SPAM, from: BUYER, to: D, value: 0n, extraTopic: '0x' + '1'.padStart(64, '0') },
    ]);
    await finalizeAndTick(h, 130n);
    expect(h.scanner.progress(D)).toEqual(ok(h, 130n));
  });

  it('a payment the provider hid from the logs: the balance check withdraws the OK', async () => {
    const h = await watched();
    h.chain.mine([{ contract: USDT, from: BUYER, to: D, value: 5n, hiddenFromLogs: true }]);
    await finalizeAndTick(h, 130n);
    const reconciler = new Reconciler({
      registry: h.registry,
      finality: h.finality,
      scannedBlock: () => h.scanner.scannedBlock(),
      reader: h.reader,
      fuel: new FuelLedger(),
      intervalMs: 3_600_000,
      maxFinalizedAgeSeconds: 1500,
      now: () => h.clock.now,
    });
    expect(await reconciler.runOnce()).toMatchObject({ kind: 'completed', mismatches: 1 });
    expect(h.scanner.progress(D)).toEqual(CATCHING_UP);
    await finalizeAndTick(h, 160n);
    expect(h.scanner.progress(D)).toEqual(CATCHING_UP);
  });
});

describe('answered from memory', () => {
  it('asks the provider nothing, whatever the state', async () => {
    const h = await watched();
    const calls = h.chain.calls.length;
    for (let i = 0; i < 100; i++) h.scanner.progress(deposit(i));
    expect(h.chain.calls.length).toBe(calls);
  });

  it('accepts any letter case of the address', async () => {
    const h = await watched();
    expect(h.scanner.progress('0x' + D.slice(2).toUpperCase())).toEqual(ok(h, 100n));
  });
});

/**
 * Ö7 — the promise itself, checked against the chain after every step of 60
 * random stories: payments and junk, delayed / split / refused reports,
 * provider faults, reorgs above finality, lagging heads and restarts. Whenever
 * the service says OK until T, every expected-token transfer to the deposit in
 * a block no later than T has been accepted by the backend — detection and
 * confirmation both.
 */
describe('Ö7 — never an early OK (random stories)', () => {
  function random(seed: number) {
    let s = seed;
    return () => {
      s = (s * 1_103_515_245 + 12_345) % 2_147_483_648;
      return s / 2_147_483_648;
    };
  }

  it('holds over 60 stories, and the stories do reach OK, REFUSED_EVENT and restarts', async () => {
    const seen = { OK: 0, CATCHING_UP: 0, REFUSED_EVENT: 0, NOT_WATCHED: 0, paidThenOk: 0 };
    for (let seed = 1; seed <= 60; seed++) {
      const rnd = random(seed);
      const h = monitorHarness({
        restartLookbackBlocks: 40,
        catchUpBlocksPerTick: 60,
        providerRange: 10,
        maxBlockRange: 10,
      });
      const addresses = [deposit(1), deposit(2), deposit(3)];
      h.chain.mineTo(100n);
      h.chain.finalize(100n);
      let registry = h.registry;
      let scanner = h.makeScanner(registry);
      const payments: Array<{ to: string; block: bigint; txHash: string }> = [];
      const accepted = new Set<string>();
      h.answers.result = (s: Sent) => {
        const roll = rnd();
        if (seed % 3 === 0 && roll < 0.06) return roll < 0.03 ? 'Unknown' : null;
        accepted.add(`${s.event}:${String(s.data.txHash)}`);
        return roll < 0.5 ? 'Applied' : 'Idempotent';
      };
      const arm = () => {
        for (const address of addresses) {
          registry.startActive({
            address,
            paymentAddressId: `pa-${address.slice(-2)}`,
            transactionId: `tx-${address.slice(-2)}`,
            expectedContract: USDT,
            expectedSymbol: 'USDT',
            watchFromBlock: 100n,
          });
        }
      };
      const check = () => {
        for (const address of addresses) {
          const p = scanner.progress(address);
          seen[p.state]++;
          if (p.state !== 'OK') {
            expect(p).toEqual({ state: p.state, ...NOT_KNOWN });
            continue;
          }
          expect(p.deliveredThroughTime).toBeLessThanOrEqual(
            h.chain.timestampOf(h.chain.finalized),
          );
          for (const x of payments) {
            if (x.to !== address || h.chain.timestampOf(x.block) > p.deliveredThroughTime!)
              continue;
            seen.paidThenOk++;
            const missing = ['payment.detected', 'payment.confirmed'].filter(
              (e) => !accepted.has(`${e}:${x.txHash}`),
            );
            expect(missing, `seed ${seed}: OK past ${x.txHash}`).toEqual([]);
          }
        }
      };
      arm();
      for (let step = 0; step < 40; step++) {
        const roll = rnd();
        const to = addresses[Math.floor(rnd() * 3)];
        if (roll < 0.35) {
          const contract = rnd() < 0.7 ? USDT : rnd() < 0.5 ? SPAM : USDC;
          const m = h.chain.mine([{ contract, from: BUYER, to, value: 1_000_000n }]);
          if (contract === USDT) payments.push({ to, block: m.block, txHash: m.txHashes[0] });
        } else if (roll < 0.45 && h.chain.latest > h.chain.finalized) {
          const from = h.chain.finalized + 1n;
          h.chain.reorg(from);
          for (let i = payments.length - 1; i >= 0; i--) {
            if (payments[i].block >= from) payments.splice(i, 1);
          }
        } else if (roll < 0.5) {
          registry = new DepositRegistry({ clock: () => new Date(h.clock.now) });
          scanner = h.makeScanner(registry);
        } else if (roll < 0.6) {
          arm();
        } else {
          h.chain.mineTo(h.chain.latest + BigInt(Math.floor(rnd() * 25)));
        }
        const lag = BigInt(Math.floor(rnd() * 12));
        const target = h.chain.latest - lag;
        if (target > h.chain.finalized) h.chain.finalize(target);
        h.head.override = rnd() < 0.1 ? h.chain.finalized - 3n : null;
        h.chain.down = rnd() < 0.1;
        if (rnd() < 0.3) h.failAt.set(h.attempts() + 1 + Math.floor(rnd() * 3), 503);
        if (seed % 3 === 1 && rnd() < 0.05) h.failAt.set(h.attempts() + 1, 400);
        check();
        await scanner.tick();
        h.clock.now += 15_000;
        check();
      }
    }
    // The stories are worth something only if they get to the interesting places.
    expect(seen.OK).toBeGreaterThan(500);
    expect(seen.paidThenOk).toBeGreaterThan(500);
    expect(seen.CATCHING_UP).toBeGreaterThan(50);
    expect(seen.REFUSED_EVENT).toBeGreaterThan(50);
    expect(seen.NOT_WATCHED).toBeGreaterThan(50);
  });
});

it('a transfer leaving the deposit is no event and does not hold the value', async () => {
  const h = await watched();
  pay(h);
  h.chain.mine([{ contract: USDT, from: D, to: HOT, value: 5_000_000n }]);
  await finalizeAndTick(h, 130n);
  expect(h.scanner.progress(D)).toEqual(ok(h, 130n));
});
