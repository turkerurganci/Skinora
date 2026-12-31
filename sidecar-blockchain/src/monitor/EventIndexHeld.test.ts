import { beforeEach, describe, expect, it } from 'vitest';
import { transfersHeldTotal } from '../metrics.js';
import { FakeTronGridLedger, type LedgerRecord } from '../testing/FakeTronGridLedger.js';
import { WebhookDeliveryError } from '../webhook/WebhookClient.js';
import { LOG_WAIT_MS } from './EventIndexResolver.js';
import { MonitorRegistry, type MonitorRegistryDeps } from './MonitorRegistry.js';
import { PostCancelMonitorRegistry } from './PostCancelMonitor.js';

/**
 * T220 (⚠ PARA, 08 §3.4) — a transfer that cannot be told apart from one
 * already reported is held, never dropped: it is read again until its real
 * index is known, and nothing else on the address waits for it.
 */
const DEPOSIT = 'TD5gsCwxykWsLN9aPrq2TAfNjByuZKYp4E';
const BUYER = 'TEdvoHEatmDKvTh3o9vBRB9Vdtbhn4QFhy';
const USDT = 'TR7NHqjeKQxGTCi8q8ZY4pL8otSzgjLj6t';
const USDC = 'TEkxiTehnzSmSe2XqrBj4w32RUN966rdz8';
const JUNK = 'TSpam111111111111111111111111111111';
const TX = 'tx-held-0001';
const NEWER = 'tx-held-0002';
const START = Date.parse('2026-12-31T09:00:00.000Z');
const POLL_MS = 60_000;

interface Sent {
  event: string;
  txHash: string;
  eventIndex: number;
  amount: string;
  eventIndexGuessed?: true;
  transactionTransfers?: { eventIndex: number; amount: string }[];
}

function transfer(logIndex: number, overrides: Partial<LedgerRecord> = {}): LedgerRecord {
  return {
    transaction_id: TX,
    token_info: { address: USDT, decimals: 6, symbol: 'USDT' },
    block_timestamp: START - 60_000,
    from: BUYER,
    to: DEPOSIT,
    type: 'Transfer',
    value: '51000000',
    logIndex,
    ...overrides,
  };
}

const newer = (): LedgerRecord =>
  transfer(0, { transaction_id: NEWER, block_timestamp: START - 30_000, value: '7000000' });

async function heldCount(): Promise<number> {
  return (await transfersHeldTotal.get()).values[0]?.value ?? 0;
}

describe.each(['active', 'post-cancel'] as const)('T220 — held transfers (%s monitor)', (kind) => {
  let ledger: FakeTronGridLedger;
  let now: number;
  let sent: Sent[];
  /** Reports the backend answers with this status instead of taking them. */
  let refuse: (report: Sent) => number | undefined;
  let registry: { tick: () => Promise<void> };

  // eslint-disable-next-line @typescript-eslint/require-await
  const sender: MonitorRegistryDeps['webhookSender'] = async (_endpoint, envelope) => {
    const report = { event: envelope.event, ...envelope.data } as unknown as Sent;
    const status = refuse(report);
    if (status !== undefined) throw new WebhookDeliveryError(status, 'refused', envelope.event);
    sent.push(report);
  };

  const incoming = () =>
    sent
      .filter((r) => r.amount !== undefined)
      .map((r) => [r.txHash, r.eventIndex, r.eventIndexGuessed ?? false]);

  /** Lets the poll interval pass, so the address is due whatever its cadence. */
  async function poll(): Promise<void> {
    now += POLL_MS;
    await registry.tick();
  }

  async function pollUntilGuessed(): Promise<void> {
    await registry.tick();
    now += LOG_WAIT_MS;
    await registry.tick();
  }

  beforeEach(() => {
    ledger = new FakeTronGridLedger();
    now = START;
    sent = [];
    refuse = () => undefined;
    const address = {
      address: DEPOSIT,
      paymentAddressId: 'aaaaaaaa-1111-2222-3333-444444444444',
      transactionId: 'bbbbbbbb-1111-2222-3333-444444444444',
      expectedContract: USDT,
      expectedSymbol: 'USDT' as const,
    };
    const shared = {
      client: ledger.client as never,
      allowlist: { USDT, USDC },
      pageLimit: 20,
      clock: () => new Date(now),
      webhookSender: sender,
    };
    if (kind === 'active') {
      const active = new MonitorRegistry({
        ...shared,
        intervalMs: POLL_MS,
        minConfirmations: 20,
        webhookEndpoints: {
          paymentDetected: '/detected',
          paymentConfirmed: '/confirmed',
          wrongTokenIncoming: '/wrong',
          spamTokenIncoming: '/spam',
        },
      });
      active.start(address);
      registry = active;
    } else {
      const postCancel = new PostCancelMonitorRegistry({
        ...shared,
        webhookEndpoints: {
          latePaymentDetected: '/late',
          wrongTokenIncoming: '/wrong',
          spamTokenIncoming: '/spam',
          postCancelMonitorStateChanged: '/state',
        },
      });
      postCancel.start({ ...address, cancelledAt: new Date(now) });
      registry = postCancel;
    }
  });

  it('names a guess as a guess and lists the equal transfers beside a real index', async () => {
    ledger.add(transfer(1), transfer(4, { value: '9000000' }), transfer(6));
    await registry.tick();

    const both = [
      { eventIndex: 1, amount: '51.000000' },
      { eventIndex: 6, amount: '51.000000' },
    ];
    expect(sent.map((r) => [r.eventIndex, r.transactionTransfers, r.eventIndexGuessed])).toEqual([
      [1, both, undefined],
      [4, [{ eventIndex: 4, amount: '9.000000' }], undefined],
      [6, both, undefined],
    ]);
  });

  it('holds the second transfer of a guessed transaction and reports it once its index is known', async () => {
    ledger.add(transfer(2), transfer(5));
    ledger.unknownToNode.set(TX, Infinity);
    await pollUntilGuessed();
    expect(incoming()).toEqual([[TX, 0, true]]);

    const before = await heldCount();
    await poll();
    await poll();
    expect(incoming()).toEqual([[TX, 0, true]]);
    expect(await heldCount()).toBeGreaterThan(before);

    ledger.unknownToNode.delete(TX);
    await poll();
    await poll();
    expect(incoming()).toEqual([
      [TX, 0, true],
      [TX, 5, false],
    ]);
  });

  it('a held transfer does not hold back newer ones, and is itself not passed over by them', async () => {
    ledger.add(transfer(2), transfer(5));
    ledger.unknownToNode.set(TX, Infinity);
    await pollUntilGuessed();
    ledger.add(newer());
    await poll();
    await poll();
    expect(incoming()).toEqual([
      [TX, 0, true],
      [NEWER, 0, false],
    ]);

    ledger.unknownToNode.delete(TX);
    await poll();
    expect(incoming().slice(2)).toEqual([[TX, 5, false]]);
  });

  it('reports a transfer whose real index is 0 although another transfer was guessed there', async () => {
    ledger.add(transfer(3), transfer(0, { value: '9000000' }));
    ledger.unknownToNode.set(TX, Infinity);
    await pollUntilGuessed();
    expect(incoming()).toEqual([[TX, 0, true]]);

    ledger.unknownToNode.delete(TX);
    await poll();
    await poll();
    expect(sent.filter((r) => r.amount !== undefined).map((r) => [r.eventIndex, r.amount])).toEqual(
      [
        [0, '51.000000'],
        [0, '9.000000'],
      ],
    );
  });

  it('a report the backend answers 425 is held and sent again under its real index', async () => {
    ledger.add(transfer(2), newer());
    ledger.unknownToNode.set(TX, Infinity);
    refuse = (report) => (report.eventIndexGuessed ? 425 : undefined);
    await pollUntilGuessed();
    await poll();
    expect(incoming()).toEqual([[NEWER, 0, false]]);

    ledger.unknownToNode.delete(TX);
    await poll();
    await poll();
    expect(incoming()).toEqual([
      [NEWER, 0, false],
      [TX, 2, false],
    ]);
  });

  // Without these fields the backend records the transfer by its index alone,
  // and a guess forgotten on a restart would be refunded twice.
  it.each([
    ['a wrong token', 'payment.wrong_token', USDC],
    ['a junk token', 'payment.spam_token', JUNK],
  ])('%s carries the same evidence: a guess, or the equal transfers', async (_, event, address) => {
    const token_info = { address, decimals: 6 };
    ledger.add(
      transfer(1, { token_info }),
      transfer(4, { token_info, value: '9000000' }),
      transfer(6, { token_info }),
      transfer(3, { token_info, transaction_id: NEWER, block_timestamp: START - 30_000 }),
    );
    ledger.unknownToNode.set(NEWER, Infinity);
    await pollUntilGuessed();

    const both = [
      { eventIndex: 1, amount: '51.000000' },
      { eventIndex: 6, amount: '51.000000' },
    ];
    expect(
      sent
        .filter((r) => r.amount !== undefined)
        .map((r) => [r.event, r.txHash, r.eventIndex, r.transactionTransfers, r.eventIndexGuessed]),
    ).toEqual([
      [event, TX, 1, both, undefined],
      [event, TX, 4, [{ eventIndex: 4, amount: '9.000000' }], undefined],
      [event, TX, 6, both, undefined],
      [event, NEWER, 0, undefined, true],
    ]);
  });

  it('does not list the equal transfers of a transaction that has more than a hundred', async () => {
    ledger.add(...Array.from({ length: 101 }, (_, i) => transfer(i)));
    await registry.tick();
    expect(sent[0].eventIndex).toBe(0);
    expect(sent[0]).not.toHaveProperty('transactionTransfers');
    expect(sent[0]).not.toHaveProperty('eventIndexGuessed');
  });
});

describe('T220 — polling cadence while a transfer is held', () => {
  it('a waiting record is read on the next tick, a held one at the normal cadence', async () => {
    const ledger = new FakeTronGridLedger();
    let now = START;
    const registry = new PostCancelMonitorRegistry({
      client: ledger.client as never,
      allowlist: { USDT, USDC },
      pageLimit: 20,
      webhookEndpoints: {
        latePaymentDetected: '/late',
        wrongTokenIncoming: '/wrong',
        spamTokenIncoming: '/spam',
        postCancelMonitorStateChanged: '/state',
      },
      clock: () => new Date(now),
      webhookSender: () => Promise.resolve(),
    });
    registry.start({
      address: DEPOSIT,
      paymentAddressId: 'aaaaaaaa-1111-2222-3333-444444444444',
      transactionId: 'bbbbbbbb-1111-2222-3333-444444444444',
      expectedContract: USDT,
      expectedSymbol: 'USDT',
      cancelledAt: new Date(now),
    });
    ledger.add(transfer(2), transfer(5));
    ledger.unknownToNode.set(TX, Infinity);

    await registry.tick();
    let calls = ledger.listCalls.length;
    now += 1;
    await registry.tick(); // waiting: read again at once
    expect(ledger.listCalls.length).toBeGreaterThan(calls);

    now += LOG_WAIT_MS;
    await registry.tick(); // guessed, the second one held
    calls = ledger.listCalls.length;
    now += 1;
    await registry.tick();
    expect(ledger.listCalls.length).toBe(calls);
    now += POLL_MS;
    await registry.tick();
    expect(ledger.listCalls.length).toBeGreaterThan(calls);

    // A newer record that has just started to wait is not slowed down by the held one before it.
    ledger.add(newer());
    ledger.unknownToNode.set(NEWER, Infinity);
    now += POLL_MS;
    await registry.tick();
    calls = ledger.listCalls.length;
    now += 1;
    await registry.tick();
    expect(ledger.listCalls.length).toBeGreaterThan(calls);
  });
});
