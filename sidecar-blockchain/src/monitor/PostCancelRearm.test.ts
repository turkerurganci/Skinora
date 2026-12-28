import { beforeEach, describe, expect, it } from 'vitest';
import { FakeTronGridLedger, type LedgerRecord } from '../testing/FakeTronGridLedger.js';
import type { AnyBlockchainWebhookPayload } from '../webhook/WebhookPayloads.js';
import {
  PostCancelMonitorRegistry,
  type PostCancelMonitorRegistryDeps,
} from './PostCancelMonitor.js';

/**
 * T178 — the backend registers every cancelled deposit again every minute
 * (EnsurePostCancelMonitorJob). A registration that is still there costs no
 * TronGrid request and changes nothing; one lost to a restart comes back.
 */

const DEPOSIT = 'TDeposit1234567890DepositAddrFakeXX';
const USDT = 'TR7NHqjeKQxGTCi8q8ZY4pL8otSzgjLj6t';
const HOUR = 3600_000;
const DAY = 24 * HOUR;
const CANCELLED_AT = new Date('2026-12-26T12:00:00Z');

let now: Date;
let ledger: FakeTronGridLedger;
let sent: AnyBlockchainWebhookPayload[];

beforeEach(() => {
  now = new Date(CANCELLED_AT.getTime() + 3 * DAY);
  ledger = new FakeTronGridLedger();
  sent = [];
});

/** A service process: its registry is empty when it starts. */
function startService(): PostCancelMonitorRegistry {
  return new PostCancelMonitorRegistry({
    client: ledger.client as unknown as PostCancelMonitorRegistryDeps['client'],
    allowlist: { USDT, USDC: 'TEkxiTehnzSmSe2XqrBj4w32RUN966rdz8' },
    pageLimit: 20,
    webhookEndpoints: {
      latePaymentDetected: '/late',
      postCancelMonitorStateChanged: '/state',
      wrongTokenIncoming: '/wrong',
      spamTokenIncoming: '/spam',
    },
    clock: () => now,
    webhookSender: async (_endpoint, envelope) => {
      sent.push(envelope);
    },
  });
}

/** What the backend's minute job sends. */
function register(service: PostCancelMonitorRegistry) {
  return service.start({
    address: DEPOSIT,
    paymentAddressId: '11111111-1111-1111-1111-111111111111',
    transactionId: '22222222-2222-2222-2222-222222222222',
    expectedContract: USDT,
    expectedSymbol: 'USDT',
    cancelledAt: CANCELLED_AT,
    initialState: 'POST_CANCEL_7D',
    initialStateExpiresAt: new Date(CANCELLED_AT.getTime() + 7 * DAY),
  });
}

function payment(txHash: string): LedgerRecord {
  return {
    transaction_id: txHash,
    from: 'TFromAddrFakeFakeFakeFakeFakeFakeXX',
    to: DEPOSIT,
    value: '10000000',
    block_timestamp: now.getTime() - 1000,
    type: 'Transfer',
    token_info: { address: USDT, symbol: 'USDT', decimals: 6, name: 'Tether USD' },
  } as LedgerRecord;
}

const late = () => sent.map((e) => (e.data as { txHash?: string }).txHash);

describe('post-cancel re-arm (T178)', () => {
  it('registering a watched address again moves no cursor, reports nothing twice and asks TronGrid nothing', async () => {
    const service = startService();
    expect(register(service).started).toBe(true);
    ledger.add(payment('late-1'));
    await service.tick();
    expect(late()).toEqual(['late-1']);
    const lists = ledger.listCalls.length;
    const lookups = ledger.logLookups.length;

    // Four minutes: the next poll of a 7-day state is due after five.
    for (let minute = 0; minute < 4; minute++) {
      now = new Date(now.getTime() + 60_000);
      expect(register(service)).toEqual({ started: false, state: 'POST_CANCEL_7D' });
      await service.tick();
    }
    expect(ledger.listCalls).toHaveLength(lists);
    expect(ledger.logLookups).toHaveLength(lookups);

    now = new Date(now.getTime() + 60_000);
    register(service);
    await service.tick();
    expect(late()).toEqual(['late-1']);
    // The poll that follows continues from the watermark, not from the beginning.
    expect(ledger.listCalls.at(-2)?.minTimestamp).toBeGreaterThan(0);
  });

  it('a restarted service that is told again sees the late payment of the outage and those after it, once each', async () => {
    const first = startService();
    register(first);
    ledger.add(payment('before'));
    await first.tick();
    sent = [];

    const restarted = startService();
    now = new Date(now.getTime() + 60_000);
    ledger.add(payment('during'));
    await restarted.tick();
    expect(sent).toEqual([]); // an empty registry watches nothing
    ledger.listCalls.length = 0;
    ledger.logLookups.length = 0;

    expect(register(restarted).started).toBe(true);
    await restarted.tick();

    // 'before' comes again under the same key (the backend knows it).
    expect(late()).toEqual(['before', 'during']);
    // Cost of one lost address: one list per phase and one lookup per transfer.
    expect(ledger.listCalls).toHaveLength(2);
    expect(ledger.logLookups).toHaveLength(2);

    now = new Date(now.getTime() + 5 * 60_000);
    ledger.add(payment('after'));
    register(restarted);
    await restarted.tick();
    expect(late()).toEqual(['before', 'during', 'after']);
  });

  it('a state that ended while the service was down is taken as it is and moved on at the next tick', async () => {
    const service = startService();
    service.start({
      address: DEPOSIT,
      paymentAddressId: 'pa',
      transactionId: 'tx',
      expectedContract: USDT,
      expectedSymbol: 'USDT',
      cancelledAt: CANCELLED_AT,
      initialState: 'POST_CANCEL_24H',
      initialStateExpiresAt: new Date(CANCELLED_AT.getTime() + DAY),
    });

    await service.tick();

    expect(sent.map((e) => e.data)).toMatchObject([
      { previousState: 'POST_CANCEL_24H', newState: 'POST_CANCEL_7D' },
    ]);
    expect(service.size()).toBe(1);
  });
});
