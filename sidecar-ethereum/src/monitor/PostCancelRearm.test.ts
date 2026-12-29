import { describe, expect, it } from 'vitest';
import { BUYER, USDT, deposit, keysOf, monitorHarness } from '../testing/monitorHarness.js';
import { DepositRegistry } from './DepositRegistry.js';

/**
 * T178 — the backend registers every cancelled deposit again every minute
 * (EnsurePostCancelMonitorJob). A registration that is still there costs no
 * provider request and changes nothing; one lost to a restart comes back and
 * the history of all lost deposits is read together.
 */

const DAY = 24 * 3600_000;

type Harness = ReturnType<typeof monitorHarness>;

function register(h: Harness, address: string, watchFromBlock: bigint, reg = h.registry) {
  return reg.startPostCancel({
    address,
    paymentAddressId: `pa-${address.slice(-4)}`,
    transactionId: `tx-${address.slice(-4)}`,
    expectedContract: USDT,
    expectedSymbol: 'USDT',
    cancelledAt: new Date(h.clock.now - 3 * DAY),
    initialState: 'POST_CANCEL_7D',
    initialStateExpiresAt: new Date(h.clock.now + 4 * DAY),
    watchFromBlock,
  });
}

/** Ticks until no deposit has unread history. */
async function readHistory(
  h: Harness,
  reg: DepositRegistry,
  scanner: Harness['scanner'],
): Promise<void> {
  for (let i = 0; i < 50; i++) {
    await scanner.tick();
    if (reg.entries().every((e) => e.scan.scannedThrough !== null && e.scan.history === null)) {
      return;
    }
  }
  throw new Error('history not read in 50 ticks');
}

describe('post-cancel re-arm (T178)', () => {
  it('registering a watched deposit again moves no cursor, reports nothing twice and asks the provider nothing', async () => {
    const h = monitorHarness();
    h.chain.mineTo(100n);
    h.chain.finalize(100n);
    await h.scanner.tick();
    const d = deposit(178);
    expect(register(h, d, 100n).started).toBe(true);
    const late = h.chain.mine([{ contract: USDT, from: BUYER, to: d, value: 4_000_000n }]);
    h.chain.mineTo(late.block + 40n);
    h.chain.finalize(late.block + 20n);
    await h.scanner.tick();
    expect(keysOf(h.sent)).toEqual([`payment.late_detected:${late.txHashes[0]}:0`]);
    const scan = h.registry.entries()[0].scan;
    const through = scan.scannedThrough;
    const requests = h.chain.count('eth_getLogs');

    for (let minute = 0; minute < 5; minute++) {
      h.clock.now += 60_000;
      h.registry.stopActive(d); // the job stops the active entry first
      expect(register(h, d, 100n)).toEqual({ started: false, state: 'POST_CANCEL_7D' });
      await h.scanner.tick();
    }

    expect(h.registry.entries()[0].scan).toBe(scan);
    expect(scan.scannedThrough).toBe(through);
    expect(h.chain.count('eth_getLogs')).toBe(requests);
    expect(h.sent).toHaveLength(1);
  });

  it('a restarted service that is told again sees the late payment of the outage and those after it, once each', async () => {
    const h = monitorHarness();
    h.chain.mineTo(100n);
    h.chain.finalize(100n);
    await h.scanner.tick();
    const d = deposit(179);
    register(h, d, 100n);
    const seen = h.chain.mine([{ contract: USDT, from: BUYER, to: d, value: 1_000_000n }]);
    h.chain.mineTo(seen.block + 40n);
    h.chain.finalize(seen.block + 20n);
    await h.scanner.tick();
    const reportedBefore = keysOf(h.sent);

    // The service restarts alone; a payment lands before the next backend minute.
    const registry = new DepositRegistry({ clock: () => new Date(h.clock.now) });
    const restarted = h.makeScanner(registry);
    const during = h.chain.mine([{ contract: USDT, from: BUYER, to: d, value: 2_000_000n }]);
    h.chain.mineTo(during.block + 40n);
    h.chain.finalize(during.block + 20n);
    await restarted.tick();
    h.sent.length = 0;
    expect(register(h, d, 100n, registry).started).toBe(true);
    await readHistory(h, registry, restarted);

    // What was reported before comes again under the same key (the backend knows it).
    expect(keysOf(h.sent).sort()).toEqual(
      [...reportedBefore, `payment.late_detected:${during.txHashes[0]}:0`].sort(),
    );
    const after = h.chain.mine([{ contract: USDT, from: BUYER, to: d, value: 3_000_000n }]);
    h.chain.mineTo(after.block + 40n);
    h.chain.finalize(after.block + 20n);
    h.sent.length = 0;
    await restarted.tick();
    expect(keysOf(h.sent)).toEqual([`payment.late_detected:${after.txHashes[0]}:0`]);
  });

  it('a state that ended while the service was down is taken as it is and moved on at the next run', async () => {
    const h = monitorHarness();
    h.chain.mineTo(100n);
    h.chain.finalize(100n);
    const cancelledAt = new Date(h.clock.now - 2 * DAY);
    h.registry.startPostCancel({
      address: deposit(180),
      paymentAddressId: 'pa',
      transactionId: 'tx',
      expectedContract: USDT,
      expectedSymbol: 'USDT',
      cancelledAt,
      initialState: 'POST_CANCEL_24H',
      initialStateExpiresAt: new Date(cancelledAt.getTime() + DAY),
      watchFromBlock: 100n,
    });

    await h.scanner.tick();

    expect(h.sent.map((s) => [s.data.previousState, s.data.newState])).toEqual([
      ['POST_CANCEL_24H', 'POST_CANCEL_7D'],
    ]);
    expect(h.registry.size()).toBe(1);
  });

  // The number in DEPLOY_RUNBOOK §J.3: 2 requests per 10 blocks of the OLDEST deposit, whatever their count.
  it.each([
    { deposits: 1, blocks: 2_000, requests: 400 },
    { deposits: 200, blocks: 2_000, requests: 400 },
    { deposits: 1, blocks: 4_000, requests: 800 },
  ])(
    'after a restart $deposits deposit(s) with $blocks blocks of history cost $requests eth_getLogs',
    async ({ deposits, blocks, requests }) => {
      const h = monitorHarness({ providerRange: 10 });
      h.chain.mineTo(BigInt(blocks) + 100n);
      h.chain.finalize(BigInt(blocks) + 100n);
      await h.scanner.tick();
      for (let i = 0; i < deposits; i++) {
        // The first is the oldest; the others started later.
        register(h, deposit(1000 + i), 100n + BigInt(i));
      }
      const before = h.chain.count('eth_getLogs');

      await readHistory(h, h.registry, h.scanner);

      expect(h.chain.count('eth_getLogs') - before).toBe(requests);
    },
  );
});
