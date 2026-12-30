import { afterEach, describe, expect, it, vi } from 'vitest';
import client from 'prom-client';
import { logger } from '../logger.js';
import { WebhookDeliveryError, type SendWebhook } from '../webhook/WebhookClient.js';
import {
  BUYER,
  SPAM,
  USDC,
  USDT,
  deposit,
  monitorHarness,
  type Sent,
} from '../testing/monitorHarness.js';
import { PaymentScanner } from './PaymentScanner.js';

/**
 * What the backend's answer to a junk transfer it cannot record does to every
 * other deposit (08 §3.4, §11.4 — ⚠ PARA). One cursor serves all deposits: a
 * 5xx is read again and holds it, a 200 — `Invalid` included — lets it pass.
 */

/** One more than `decimal(18,6)` holds: in an 18-decimal token, and in the 6-decimal USDT. */
const TOO_LARGE = 10n ** 12n * 10n ** 18n;
const TOO_LARGE_USDT = 10n ** 12n * 10n ** 6n;

/** A junk transfer to one deposit, then a real payment to another; the backend answers junk with `junkStatus`. */
async function junkThenPayment(junkStatus: 500 | 200) {
  const h = monitorHarness();
  const sent: Sent[] = [];
  let junkAttempts = 0;
  const send: SendWebhook = async (event, data) => {
    if (event === 'payment.spam_token') {
      junkAttempts++;
      if (junkStatus !== 200) throw new WebhookDeliveryError(junkStatus, event);
    }
    sent.push({ event, data: data as Record<string, unknown> });
  };
  const scanner = new PaymentScanner({
    rpc: h.rpc,
    registry: h.registry,
    finality: h.finality,
    allowlist: h.allowlist,
    send,
    balances: h.reader,
    pacer: h.pacer,
    tickIntervalMs: 15_000,
    restartLookbackBlocks: 200,
    rearmWindowMs: 300_000,
    catchUpBlocksPerTick: 10_000,
    minProviderBlockRange: 10,
    now: () => h.clock.now,
  });
  h.chain.mineTo(100n);
  h.chain.finalize(100n);
  await scanner.tick();
  h.clock.now += 300_001; // past the re-arm window: both deposits count as fresh
  h.arm(deposit(1));
  h.arm(deposit(2));
  await scanner.tick();

  h.chain.mine([{ contract: SPAM, from: BUYER, to: deposit(1), value: TOO_LARGE }]);
  const paid = h.chain.mine([{ contract: USDT, from: BUYER, to: deposit(2), value: 20_400_000n }]);
  h.chain.mineTo(paid.block + 40n);
  h.chain.finalize(paid.block);
  for (let i = 0; i < 30; i++) await scanner.tick();
  return { scanner, sent, paid, junkAttempts: () => junkAttempts };
}

afterEach(() => {
  vi.restoreAllMocks();
});

describe('a junk transfer the backend cannot record', () => {
  it('answered 500: the cursor stays and the payment to ANOTHER deposit is never reported', async () => {
    const run = await junkThenPayment(500);
    expect(run.scanner.scannedBlock()).toBe(100n);
    expect(run.junkAttempts()).toBe(30);
    expect(run.sent).toEqual([]);
  });

  it('answered 200 (Invalid): sent once, the payment is reported and the cursor reaches the head', async () => {
    const run = await junkThenPayment(200);
    expect(run.junkAttempts()).toBe(1);
    expect(run.sent.map((s) => [s.event, s.data.paymentAddressId])).toEqual([
      ['payment.spam_token', 'pa-0001'],
      ['payment.detected', 'pa-0002'],
      ['payment.confirmed', 'pa-0002'],
    ]);
    expect(run.sent[0].data.amount).toBe('1000000000000.000000000000000000');
    expect(run.scanner.scannedBlock()).toBe(run.paid.block);
  });
});

/**
 * The same transfers seen from `progress()`, with a backend that answers as the
 * real one does (measured over HTTP: `UnrecordableTransferTests.cs`): a transfer
 * its row cannot hold is `Invalid`, and the confirmation of a payment it did
 * not record is `Unknown`.
 */
async function watchedWithRealAnswers() {
  const h = monitorHarness();
  const recorded = new Set<unknown>();
  h.answers.result = ({ event, data }) => {
    if (event === 'payment.confirmed') return recorded.has(data.txHash) ? 'Applied' : 'Unknown';
    if (Number(data.amount) >= 1e12) return 'Invalid';
    recorded.add(data.txHash);
    return 'Applied';
  };
  h.chain.mineTo(100n);
  h.chain.finalize(100n);
  await h.scanner.tick();
  for (const i of [1, 2]) h.arm(deposit(i), { watchFromBlock: 90n });
  await h.scanner.tick();
  const finalizeAndTick = async (block: bigint) => {
    h.chain.mineTo(block);
    h.chain.finalize(block);
    await h.scanner.tick();
  };
  const okAt = (block: bigint) => ({
    state: 'OK',
    deliveredThroughBlock: block,
    deliveredThroughTime: h.chain.timestampOf(block),
  });
  expect(h.scanner.progress(deposit(1))).toEqual(okAt(100n));
  return { ...h, finalizeAndTick, okAt };
}

async function refused(tokenClass: string): Promise<number> {
  const metric = await client.register
    .getSingleMetric('skinora_ethereum_monitor_refused_events')!
    .get();
  return metric.values.find((v) => v.labels.token_class === tokenClass)!.value;
}

describe('the progress value after a transfer the backend cannot record', () => {
  it('junk: refused and counted, the deposit stays OK and its time goes on; a later payment is accepted', async () => {
    const h = await watchedWithRealAnswers();
    const before = await refused('spam_token');
    h.chain.mine([{ contract: SPAM, from: BUYER, to: deposit(1), value: TOO_LARGE }]);
    await h.finalizeAndTick(130n);
    expect(h.scanner.progress(deposit(1))).toEqual(h.okAt(130n));
    expect(h.scanner.progress(deposit(2))).toEqual(h.okAt(130n));
    expect(await refused('spam_token')).toBe(before + 1);

    h.chain.mine([{ contract: USDT, from: BUYER, to: deposit(1), value: 20_400_000n }]);
    await h.finalizeAndTick(160n);
    expect(h.sent.map((s) => s.event)).toEqual([
      'payment.spam_token',
      'payment.detected',
      'payment.confirmed',
    ]);
    expect(h.scanner.progress(deposit(1))).toEqual(h.okAt(160n));
  });

  it('the expected token: that deposit is REFUSED_EVENT for good, the other one goes on', async () => {
    const h = await watchedWithRealAnswers();
    const before = await refused('expected');
    h.chain.mine([{ contract: USDT, from: BUYER, to: deposit(1), value: TOO_LARGE_USDT }]);
    await h.finalizeAndTick(130n);
    const locked = {
      state: 'REFUSED_EVENT',
      deliveredThroughBlock: null,
      deliveredThroughTime: null,
    };
    expect(h.scanner.progress(deposit(1))).toEqual(locked);
    expect(h.scanner.progress(deposit(2))).toEqual(h.okAt(130n));
    expect(await refused('expected')).toBeGreaterThan(before);

    await h.finalizeAndTick(160n);
    expect(h.scanner.progress(deposit(1))).toEqual(locked);
    expect(h.scanner.progress(deposit(2))).toEqual(h.okAt(160n));
  });

  it.each([
    { token: SPAM, value: TOO_LARGE, tokenClass: 'spam_token', level: 'warn' },
    { token: USDC, value: TOO_LARGE_USDT, tokenClass: 'wrong_token', level: 'error' },
    { token: USDT, value: TOO_LARGE_USDT, tokenClass: 'expected', level: 'error' },
  ])(
    '$tokenClass: one $level line about the refusal',
    async ({ token, value, tokenClass, level }) => {
      const h = await watchedWithRealAnswers();
      const lines: Array<[string, unknown, unknown]> = [];
      for (const name of ['warn', 'error'] as const) {
        vi.spyOn(logger, name).mockImplementation(((data: unknown, text: unknown) => {
          lines.push([name, data, text]);
        }) as never);
      }
      const sent = h.chain.mine([{ contract: token, from: BUYER, to: deposit(1), value }]);
      await h.finalizeAndTick(sent.block + 30n);

      const about = lines.filter(([, , text]) => String(text).startsWith('Backend did not'));
      expect(about).toEqual([
        [
          level,
          expect.objectContaining({ address: deposit(1), tokenClass }),
          level === 'warn'
            ? expect.stringContaining('nothing to fix, no restart needed')
            : expect.stringContaining('restart this service once the cause is fixed'),
        ],
      ]);
    },
  );

  it('junk that keeps getting a 5xx is not a refusal: no deposit’s time passes it', async () => {
    const h = await watchedWithRealAnswers();
    const junk = h.chain.mine([{ contract: SPAM, from: BUYER, to: deposit(1), value: TOO_LARGE }]);
    for (let attempt = 1; attempt <= 10; attempt++) h.failAt.set(attempt, 500);
    for (let i = 0; i < 10; i++) await h.finalizeAndTick(130n);
    expect(h.sent).toEqual([]);
    for (const i of [1, 2]) {
      expect(h.scanner.progress(deposit(i)).deliveredThroughTime ?? 0).toBeLessThan(
        h.chain.timestampOf(junk.block),
      );
    }
  });
});
