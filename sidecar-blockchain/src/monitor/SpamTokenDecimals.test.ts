import { describe, expect, it } from 'vitest';
import { FakeTronGridLedger, type LedgerRecord } from '../testing/FakeTronGridLedger.js';
import type { AnyBlockchainWebhookPayload } from '../webhook/WebhookPayloads.js';
import { MonitorRegistry } from './MonitorRegistry.js';
import { PostCancelMonitorRegistry } from './PostCancelMonitor.js';

/**
 * A junk token's `decimals` are whatever its contract says (08 §3.4 — ⚠ PARA).
 * They decide how the junk amount is written and nothing else: the payment,
 * its confirmation and the wrong token on the same address go on, whatever
 * the number is.
 */

const USDT = 'TR7NHqjeKQxGTCi8q8ZY4pL8otSzgjLj6t';
const USDC = 'TEkxiTehnzSmSe2XqrBj4w32RUN966rdz8';
const JUNK = 'TSpam111111111111111111111111111111';
const HIT = 'TDepositThatReceivedTheJunkTokenXXX';
const OTHER = 'TDepositOfSomebodyElseXXXXXXXXXXXXX';
const T0 = 1_790_000_000_000;
const RAW = '1234567890123456789012';

const ENDPOINTS = {
  paymentDetected: 'detected',
  paymentConfirmed: 'confirmed',
  wrongTokenIncoming: 'wrong',
  spamTokenIncoming: 'spam',
  latePaymentDetected: 'late',
  postCancelMonitorStateChanged: 'state',
};

function transfer(
  txHash: string,
  to: string,
  atMs: number,
  token: LedgerRecord['token_info'],
  value = '51000000',
): LedgerRecord {
  return {
    transaction_id: txHash,
    token_info: token,
    block_timestamp: T0 + atMs,
    from: 'TFrom111111111111111111111111111111',
    to,
    type: 'Transfer',
    value,
  };
}

/** The junk comes first; the payment and the wrong token arrive after it. */
function ledgerWithJunk(decimals: unknown): FakeTronGridLedger {
  const ledger = new FakeTronGridLedger();
  ledger.add(
    transfer('junk', HIT, 0, { address: JUNK, decimals: decimals as number }, RAW),
    transfer('pay-hit', HIT, 3_000, { address: USDT, decimals: 6 }),
    transfer('usdc-hit', HIT, 6_000, { address: USDC, decimals: 6 }),
    transfer('pay-other', OTHER, 9_000, { address: USDT, decimals: 6 }),
  );
  for (const tx of ['pay-hit', 'pay-other']) ledger.txInfo.set(tx, { blockNumber: 100 });
  ledger.solidBlock = 200;
  return ledger;
}

function recorder() {
  const sent: string[] = [];
  const amounts = new Map<string, string>();
  const sender = async (endpoint: string, envelope: AnyBlockchainWebhookPayload): Promise<void> => {
    const data = envelope.data as unknown as { txHash: string; amount?: string };
    sent.push(`${endpoint}:${data.txHash}`);
    if (data.amount !== undefined) amounts.set(data.txHash, data.amount);
    await Promise.resolve();
  };
  return { sent, amounts, sender };
}

const common = (address: string) => ({
  address,
  paymentAddressId: `pa-${address}`,
  transactionId: `tx-${address}`,
  expectedContract: USDT,
  expectedSymbol: 'USDT' as const,
});

/** Active monitoring of both deposits, several ticks. */
async function watchActive(decimals: unknown) {
  const ledger = ledgerWithJunk(decimals);
  const out = recorder();
  const registry = new MonitorRegistry({
    client: ledger.client as never,
    allowlist: { USDT, USDC },
    intervalMs: 60_000,
    minConfirmations: 20,
    pageLimit: 20,
    webhookEndpoints: ENDPOINTS,
    clock: () => new Date(T0 + 60_000),
    webhookSender: out.sender,
  });
  registry.start(common(HIT));
  registry.start(common(OTHER));
  for (let i = 0; i < 4; i++) await registry.tick();
  await registry.shutdown();
  return out;
}

/** Post-cancel monitoring of both deposits: eight ticks inside one hourly cadence step. */
async function watchPostCancel(decimals: unknown) {
  const ledger = ledgerWithJunk(decimals);
  const out = recorder();
  const cancelledAt = new Date(T0 - 8 * 24 * 3_600_000); // the hourly window
  const registry = new PostCancelMonitorRegistry({
    client: ledger.client as never,
    allowlist: { USDT, USDC },
    tickIntervalMs: 30_000,
    pageLimit: 20,
    webhookEndpoints: ENDPOINTS,
    clock: () => new Date(T0),
    webhookSender: out.sender,
  });
  registry.start({ ...common(HIT), cancelledAt });
  registry.start({ ...common(OTHER), cancelledAt });
  for (let i = 0; i < 8; i++) await registry.tick();
  await registry.shutdown();
  return { ...out, listCalls: ledger.listCalls.length };
}

const REST_ACTIVE = [
  'confirmed:pay-hit',
  'confirmed:pay-other',
  'detected:pay-hit',
  'detected:pay-other',
  'wrong:usdc-hit',
];
const REST_POST_CANCEL = ['late:pay-hit', 'late:pay-other', 'wrong:usdc-hit'];

describe('a junk token with more than 18 decimals', () => {
  it('active: the payment is confirmed and the later wrong token is seen; the junk is reported once', async () => {
    const out = await watchActive(24);
    expect([...out.sent].sort()).toEqual([...REST_ACTIVE, 'spam:junk'].sort());
  });

  it('post-cancel: the later wrong token is seen and the address keeps its hourly cadence', async () => {
    const out = await watchPostCancel(24);
    expect([...out.sent].sort()).toEqual([...REST_POST_CANCEL, 'spam:junk'].sort());
    expect(out.listCalls).toBe(4); // two phases for each of two addresses, once
  });
});
