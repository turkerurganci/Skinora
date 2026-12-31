import { readdirSync, readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { beforeEach, describe, expect, it } from 'vitest';
import { FakeTronGridLedger, type LedgerRecord } from '../testing/FakeTronGridLedger.js';
import { WebhookDeliveryError } from '../webhook/WebhookClient.js';
import { LOG_WAIT_MS } from './EventIndexResolver.js';
import { MonitorRegistry, type MonitorRegistryDeps } from './MonitorRegistry.js';
import { PostCancelMonitorRegistry } from './PostCancelMonitor.js';

/**
 * T220 (⚠ PARA, 08 §3.4) — what this service reports when its memory of an
 * index-0 guess is gone. `contracts/webhook-sequences/*.json` holds the
 * reports of each path in order: this test produces them with the real
 * monitors, and the backend's `EventIndexGuessTests` replays the same files
 * against a real SQL Server and counts the rows.
 */
const SEQUENCES = resolve(__dirname, '../../contracts/webhook-sequences');
const DEPOSIT = 'TD5gsCwxykWsLN9aPrq2TAfNjByuZKYp4E';
const BUYER = 'TEdvoHEatmDKvTh3o9vBRB9Vdtbhn4QFhy';
const USDT = 'TR7NHqjeKQxGTCi8q8ZY4pL8otSzgjLj6t';
const USDC = 'TEkxiTehnzSmSe2XqrBj4w32RUN966rdz8';
const PAYMENT_ADDRESS_ID = 'aaaaaaaa-1111-2222-3333-444444444444';
const TRANSACTION_ID = 'bbbbbbbb-1111-2222-3333-444444444444';
const TX = 'tx-event-index-0001';
const START = Date.parse('2026-12-31T09:00:00.000Z');
const BASE = '/api/v1/webhooks/blockchain';

interface Report {
  path: string;
  data: Record<string, unknown>;
}

interface Sequence {
  description: string;
  expectedRows: number;
  reports: Report[];
}

function sequence(name: string): Sequence {
  return JSON.parse(readFileSync(resolve(SEQUENCES, `${name}.json`), 'utf8')) as Sequence;
}

describe('T220 — reports after the service lost its memory (contracts/webhook-sequences)', () => {
  let ledger: FakeTronGridLedger;
  let now: number;
  /** What reached the backend, whether or not its answer came back. */
  let reports: Report[];
  let loseNextAnswer: boolean;

  beforeEach(() => {
    ledger = new FakeTronGridLedger();
    now = START;
    reports = [];
    loseNextAnswer = false;
  });

  // eslint-disable-next-line @typescript-eslint/require-await
  const sender: MonitorRegistryDeps['webhookSender'] = async (endpoint, envelope) => {
    reports.push({
      path: endpoint.slice(BASE.length + 1),
      data: JSON.parse(JSON.stringify(envelope.data)) as Record<string, unknown>,
    });
    if (loseNextAnswer) {
      loseNextAnswer = false;
      throw new WebhookDeliveryError(504, 'Gateway Timeout', envelope.event);
    }
  };

  const address = {
    address: DEPOSIT,
    paymentAddressId: PAYMENT_ADDRESS_ID,
    transactionId: TRANSACTION_ID,
    expectedContract: USDT,
    expectedSymbol: 'USDT' as const,
  };

  /** A monitor with an empty memory — what the backend's re-arm gives a restarted service. */
  function activeMonitor(): MonitorRegistry {
    const registry = new MonitorRegistry({
      client: ledger.client as never,
      allowlist: { USDT, USDC },
      intervalMs: 60_000,
      minConfirmations: 20,
      pageLimit: 20,
      webhookEndpoints: {
        paymentDetected: `${BASE}/payment-detected`,
        paymentConfirmed: `${BASE}/payment-confirmed`,
        wrongTokenIncoming: `${BASE}/wrong-token`,
        spamTokenIncoming: `${BASE}/spam-token`,
      },
      clock: () => new Date(now),
      webhookSender: sender,
    });
    registry.start(address);
    return registry;
  }

  function postCancelMonitor(): PostCancelMonitorRegistry {
    const registry = new PostCancelMonitorRegistry({
      client: ledger.client as never,
      allowlist: { USDT, USDC },
      pageLimit: 20,
      webhookEndpoints: {
        latePaymentDetected: `${BASE}/late-payment-detected`,
        wrongTokenIncoming: `${BASE}/wrong-token`,
        spamTokenIncoming: `${BASE}/spam-token`,
        postCancelMonitorStateChanged: `${BASE}/post-cancel-monitor-state-changed`,
      },
      clock: () => new Date(now),
      webhookSender: sender,
    });
    registry.start({ ...address, cancelledAt: new Date(now) });
    return registry;
  }

  function transfer(logIndex: number): LedgerRecord {
    return {
      transaction_id: TX,
      token_info: { address: USDT, decimals: 6, symbol: 'USDT' },
      block_timestamp: START - 60_000,
      from: BUYER,
      to: DEPOSIT,
      type: 'Transfer',
      value: '51000000',
      logIndex,
    };
  }

  /** The node does not know the transaction until the wait runs out: the transfer is guessed. */
  async function pollUntilGuessed(registry: MonitorRegistry): Promise<void> {
    ledger.unknownToNode.set(TX, Infinity);
    await registry.tick();
    expect(reports).toEqual([]);
    now += LOG_WAIT_MS;
    await registry.tick();
  }

  it('service restart: the guess, then the real index', async () => {
    ledger.add(transfer(2));
    await pollUntilGuessed(activeMonitor());

    ledger.unknownToNode.delete(TX);
    const restarted = activeMonitor();
    await restarted.tick();
    await restarted.tick();

    expect(reports).toEqual(sequence('service-restart').reports);
  });

  it('cancel handover: the guess, then a late payment under the real index', async () => {
    ledger.add(transfer(2));
    await pollUntilGuessed(activeMonitor());

    ledger.unknownToNode.delete(TX);
    await postCancelMonitor().tick();

    expect(reports).toEqual(sequence('cancel-handover').reports);
  });

  it('lost answer: the guess the backend wrote, then the real index', async () => {
    ledger.add(transfer(2));
    loseNextAnswer = true;
    const registry = activeMonitor();
    await pollUntilGuessed(registry);

    ledger.unknownToNode.delete(TX);
    await registry.tick();
    await registry.tick();

    expect(reports).toEqual(sequence('lost-answer').reports);
  });

  it('two equal transfers in one transaction are reported under their own indexes', async () => {
    ledger.add(transfer(2), transfer(5));
    const registry = activeMonitor();
    await registry.tick();
    await registry.tick();

    expect(reports).toEqual(sequence('two-equal-transfers').reports);
  });

  it('two equal transfers, the first one guessed: the second waits for its index, then a restart reports both', async () => {
    ledger.add(transfer(2), transfer(5));
    const registry = activeMonitor();
    await pollUntilGuessed(registry);

    ledger.unknownToNode.delete(TX);
    await registry.tick();
    await registry.tick();
    await activeMonitor().tick();

    expect(reports).toEqual(sequence('two-equal-transfers-guessed').reports);
  });

  it('every sequence file is produced by a test above', () => {
    expect(readdirSync(SEQUENCES).sort()).toEqual([
      'cancel-handover.json',
      'lost-answer.json',
      'service-restart.json',
      'two-equal-transfers-guessed.json',
      'two-equal-transfers.json',
    ]);
  });
});
