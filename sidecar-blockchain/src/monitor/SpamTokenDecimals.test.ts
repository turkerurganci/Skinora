import { afterEach, describe, expect, it, vi } from 'vitest';
import { logger } from '../logger.js';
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

/**
 * The first record carries the given `decimals` (junk unless `token` says
 * otherwise); the payment and the wrong token arrive after it.
 */
function ledgerWithJunk(decimals: unknown, token = JUNK, raw: unknown = RAW): FakeTronGridLedger {
  const ledger = new FakeTronGridLedger();
  ledger.add(
    transfer('junk', HIT, 0, { address: token, decimals: decimals as number }, raw as string),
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
async function watchActive(decimals: unknown, token = JUNK, raw: unknown = RAW) {
  const ledger = ledgerWithJunk(decimals, token, raw);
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
async function watchPostCancel(decimals: unknown, token = JUNK, raw: unknown = RAW) {
  const ledger = ledgerWithJunk(decimals, token, raw);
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

/** RAW as each number of decimals writes it: exact, nothing cut. */
const READABLE: Array<[number, string]> = [
  [0, RAW],
  [18, '1234.567890123456789012'],
  [19, '123.4567890123456789012'],
  [24, '0.001234567890123456789012'],
  [77, `0.${'0'.repeat(55)}${RAW}`],
  [255, `0.${'0'.repeat(233)}${RAW}`],
];
/** What no contract can answer; the list API is still not trusted with it. */
const UNREADABLE: unknown[] = [256, 1e9, 6.5, -1, Number.NaN, 'six'];

const NOT_REPORTED = 'Junk transfer NOT REPORTED: its token gives no readable amount';

function warnings() {
  return vi.spyOn(logger, 'warn').mockImplementation(() => undefined as never);
}

afterEach(() => {
  vi.restoreAllMocks();
});

describe.each([
  { name: 'active', watch: watchActive, rest: REST_ACTIVE },
  { name: 'post-cancel', watch: watchPostCancel, rest: REST_POST_CANCEL },
])('$name monitoring of a junk token', ({ watch, rest }) => {
  it.each(READABLE)(
    'decimals=%s: reported once with the exact amount, the rest goes on',
    async (decimals, amount) => {
      const out = await watch(decimals);
      expect([...out.sent].sort()).toEqual([...rest, 'spam:junk'].sort());
      expect(out.amounts.get('junk')).toBe(amount);
    },
  );

  it('decimals missing: 6 is assumed, as before', async () => {
    const out = await watch(undefined);
    expect(out.amounts.get('junk')).toBe('1234567890123456.789012');
  });

  it.each(UNREADABLE)(
    'decimals=%s: not reported, one warning, the rest goes on',
    async (decimals) => {
      const warn = warnings();
      const out = await watch(decimals);
      expect([...out.sent].sort()).toEqual([...rest].sort());
      const lines = warn.mock.calls.filter((call) => (call as unknown[])[1] === NOT_REPORTED);
      expect(lines).toHaveLength(1);
      expect((lines[0] as unknown[])[0]).toMatchObject({
        address: HIT,
        txHash: 'junk',
        contract: JUNK,
        rawValue: RAW,
        decimals,
      });
    },
  );

  it('a raw value that is a JSON number: not reported, one warning, the rest goes on', async () => {
    const warn = warnings();
    const out = await watch(6, JUNK, 5);
    expect([...out.sent].sort()).toEqual([...rest].sort());
    const lines = warn.mock.calls.filter((call) => (call as unknown[])[1] === NOT_REPORTED);
    expect(lines).toHaveLength(1);
    expect((lines[0] as unknown[])[0]).toMatchObject({ txHash: 'junk', rawValue: 5 });
  });
});

describe('post-cancel cadence', () => {
  it.each([24, 256])('decimals=%s: the address is still read once an hour', async (decimals) => {
    const out = await watchPostCancel(decimals);
    expect(out.listCalls).toBe(4); // two phases for each of two addresses, once
  });
});

/** The money path keeps its own rule: an amount it cannot trust is not reported. */
describe('a platform token with decimals it cannot have', () => {
  it('the expected token is not reported, and nothing behind it on that address is', async () => {
    const out = await watchActive(24, USDT);
    expect([...out.sent].sort()).toEqual(['confirmed:pay-other', 'detected:pay-other']);
  });

  it('the wrong token is not reported as junk', async () => {
    const out = await watchActive(24, USDC);
    expect(out.sent.filter((line) => line.endsWith(':junk'))).toEqual([]);
  });
});
