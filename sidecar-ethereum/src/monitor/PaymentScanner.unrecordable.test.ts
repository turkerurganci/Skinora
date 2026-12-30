import { describe, expect, it } from 'vitest';
import { WebhookDeliveryError, type SendWebhook } from '../webhook/WebhookClient.js';
import {
  BUYER,
  SPAM,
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

/** One more than `decimal(18,6)` holds, in an 18-decimal token. */
const TOO_LARGE = 10n ** 12n * 10n ** 18n;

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
