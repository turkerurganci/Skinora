import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import type { Server } from 'node:http';
import type { AddressInfo } from 'node:net';
import { afterAll, beforeAll, beforeEach, describe, expect, it } from 'vitest';
import { SidecarError } from '../errors/SidecarError.js';
import type { EthFeeEstimationService } from '../fee/FeeEstimationService.js';
import type { FinalityStatus } from '../finality/FinalityTracker.js';
import { DepositRegistry } from '../monitor/DepositRegistry.js';
import type { MonitorProgress } from '../monitor/MonitorProgress.js';
import { RpcError } from '../rpc/RpcClient.js';
import { USDC, USDT, deposit } from '../testing/monitorHarness.js';
import type { TransferService } from '../transfer/TransferService.js';
import { EthereumHdWallet } from '../wallet/HdWalletService.js';
import { createApp } from './routes.js';

/**
 * T198 — `POST /api/monitor/progress` and `GET /api/transfer/outflow-capacity`
 * over HTTP (08 §11.4, §11.5). The bodies under `contracts/` are the same files
 * the backend's client is tested against.
 */

function example(path: string): Record<string, unknown> {
  return JSON.parse(readFileSync(resolve(__dirname, '../../contracts', path), 'utf8')) as Record<
    string,
    unknown
  >;
}

const KEY = 'i'.repeat(64);
const NOT_KNOWN = { deliveredThroughBlock: null, deliveredThroughTime: null };

const progress = new Map<string, MonitorProgress>();
let finality: FinalityStatus;
let capacity: (finalized: bigint) => Promise<unknown>;
let server: Server;
let bare: Server;
let base: string;

function appWith(withProgress: boolean) {
  return createApp({
    internalKey: KEY,
    chainId: 1,
    wallet: new EthereumHdWallet(`${'abandon '.repeat(11)}about`),
    finality: () => finality,
    feeEstimator: {} as EthFeeEstimationService,
    transfers: {
      outflowCapacity: (finalized: bigint) => capacity(finalized),
    } as unknown as TransferService,
    payments: {
      registry: new DepositRegistry(),
      progress: withProgress
        ? (address) => progress.get(address) ?? { state: 'NOT_WATCHED', ...NOT_KNOWN }
        : undefined,
      allowlist: { USDT, USDC },
      reader: {
        configuredSymbols: () => ['USDT'],
        read: () => Promise.reject(new Error('the provider must not be asked')),
      },
      maxFinalizedAgeSeconds: 1500,
      readiness: () => ({ acceptsPayments: true, reasons: [] }) as never,
    },
  });
}

const listen = async (withProgress: boolean): Promise<Server> => {
  const s = appWith(withProgress).listen(0, '127.0.0.1');
  await new Promise((r) => s.once('listening', r));
  return s;
};
const urlOf = (s: Server) => `http://127.0.0.1:${(s.address() as AddressInfo).port}`;

beforeAll(async () => {
  server = await listen(true);
  bare = await listen(false);
  base = urlOf(server);
});

afterAll(async () => {
  await Promise.all([server, bare].map((s) => new Promise((r) => s.close(r))));
});

beforeEach(() => {
  progress.clear();
  finality = {
    state: 'ok',
    snapshot: { number: 21_500_031n, timestamp: 0, readAt: 0, provider: 'alchemy' },
    ageSeconds: 900,
    lastError: null,
  };
  capacity = () =>
    Promise.resolve({
      cap: 9_000_000_000n,
      onChain: 2_450_000_000n,
      inFlight: 120_000_000n,
      maxSingle: 3_000_000_000n,
    });
});

function ask(body: unknown, url = base, headers: Record<string, string> = {}) {
  return fetch(`${url}/api/monitor/progress`, {
    method: 'POST',
    headers: { 'content-type': 'application/json', 'x-internal-key': KEY, ...headers },
    body: JSON.stringify(body),
  });
}

const askCapacity = (key = KEY) =>
  fetch(`${base}/api/transfer/outflow-capacity`, { headers: { 'x-internal-key': key } });

describe('POST /api/monitor/progress', () => {
  it('answers the four states exactly as contracts/monitor-progress/response.json', async () => {
    const request = example('monitor-progress/request.json') as { addresses: string[] };
    const expected = example('monitor-progress/response.json');
    const [okAddress, catchingUp, refused] = request.addresses;
    progress.set(okAddress, {
      state: 'OK',
      deliveredThroughBlock: 21_500_031n,
      deliveredThroughTime: Date.UTC(2026, 11, 27, 18, 5, 11) / 1000,
    });
    progress.set(catchingUp, { state: 'CATCHING_UP', ...NOT_KNOWN });
    progress.set(refused, { state: 'REFUSED_EVENT', ...NOT_KNOWN });

    const before = Date.now();
    const res = await ask(request);
    expect(res.status).toBe(200);
    const body = (await res.json()) as { readAt: string };
    expect(Date.parse(body.readAt)).toBeGreaterThanOrEqual(before);
    expect(Date.parse(body.readAt)).toBeLessThanOrEqual(Date.now());
    expect(body.readAt).toMatch(/^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}Z$/);
    expect({ ...body, readAt: expected.readAt }).toEqual(expected);
  });

  it('takes 100 addresses, refuses 101, none, and anything that is not an address', async () => {
    const hundred = Array.from({ length: 100 }, (_, i) => deposit(i));
    const full = await ask({ network: 'ETHEREUM', addresses: hundred });
    expect(full.status).toBe(200);
    expect(((await full.json()) as { addresses: unknown[] }).addresses).toHaveLength(100);
    for (const addresses of [
      [...hundred, deposit(100)],
      [],
      undefined,
      'x',
      [deposit(1), 'TXYZ'],
      [deposit(1), 7],
      [null],
    ]) {
      const res = await ask({ network: 'ETHEREUM', addresses });
      expect(res.status).toBe(400);
      expect(await res.json()).toMatchObject({ error: 'INVALID_PROGRESS_REQUEST' });
    }
  });

  it('needs the internal key and the right network, like every other endpoint', async () => {
    const body = { network: 'ETHEREUM', addresses: [deposit(1)] };
    expect((await ask(body, base, { 'x-internal-key': 'wrong' })).status).toBe(401);
    const tron = await ask({ ...body, network: 'TRON' });
    expect(tron.status).toBe(400);
    expect(await tron.json()).toMatchObject({ error: 'NETWORK_MISMATCH' });
  });

  it('a service without the monitor’s progress answers 501, never a state', async () => {
    const res = await ask({ network: 'ETHEREUM', addresses: [deposit(1)] }, urlOf(bare));
    expect(res.status).toBe(501);
  });

  it('index.ts gives the endpoint the running scanner’s progress', () => {
    const source = readFileSync(resolve(__dirname, '../index.ts'), 'utf8');
    expect(source).toContain('progress: (address) => services.scanner.progress(address),');
  });
});

describe('GET /api/transfer/outflow-capacity', () => {
  it('answers exactly as contracts/outflow-capacity/response.json, read at the finalized block', async () => {
    const asked: bigint[] = [];
    const answer = capacity;
    capacity = (finalized) => (asked.push(finalized), answer(finalized));
    const before = Date.now();
    const res = await askCapacity();
    expect(res.status).toBe(200);
    const body = (await res.json()) as { readAt: string };
    const expected = example('outflow-capacity/response.json');
    expect(Date.parse(body.readAt)).toBeGreaterThanOrEqual(before);
    expect({ ...body, readAt: expected.readAt }).toEqual(expected);
    expect(asked).toEqual([21_500_031n]);
  });

  it('readAt is the time before the read, not after a slow one', async () => {
    const answer = capacity;
    let started = 0;
    capacity = async (finalized) => {
      started = Date.now();
      await new Promise((r) => setTimeout(r, 120));
      return answer(finalized);
    };
    const { readAt } = (await (await askCapacity()).json()) as { readAt: string };
    expect(Date.parse(readAt)).toBeLessThanOrEqual(started);
  });

  it('nothing left → "0.00", never negative', async () => {
    capacity = () =>
      Promise.resolve({ cap: 9_000_000n, onChain: 9_000_000n, inFlight: 1n, maxSingle: 1n });
    expect(await (await askCapacity()).json()).toMatchObject({
      remaining: '0.00',
      inFlight: '0.000001',
    });
  });

  it.each<[string, unknown, string]>([
    ['cap not set', 'TRANSFER_LIMIT_NOT_CONFIGURED', 'TRANSFER_LIMIT_NOT_CONFIGURED'],
    ['no hot wallet', 'HOT_WALLET_NOT_CONFIGURED', 'TRANSFER_LIMIT_NOT_CONFIGURED'],
    ['history unreadable', 'OUTFLOW_HISTORY_UNAVAILABLE', 'OUTFLOW_HISTORY_UNAVAILABLE'],
    ['history incomplete', 'OUTFLOW_HISTORY_INCOMPLETE', 'OUTFLOW_HISTORY_INCOMPLETE'],
    ['journal behind chain', 'JOURNAL_BEHIND_CHAIN', 'OUTFLOW_HISTORY_INCOMPLETE'],
    ['provider down', new RpcError('x', 'transport', 'p'), 'OUTFLOW_HISTORY_UNAVAILABLE'],
    ['anything else', new Error('x'), 'OUTFLOW_HISTORY_UNAVAILABLE'],
  ])('%s → 503', async (_name, failure, code) => {
    capacity = () =>
      Promise.reject(
        typeof failure === 'string' ? new SidecarError('x', failure, false) : (failure as Error),
      );
    const res = await askCapacity();
    expect(res.status).toBe(503);
    expect(await res.json()).toMatchObject({ error: code });
  });

  it.each(['starting', 'unreadable', 'stalled'] as const)(
    'finality %s → 503, the history is not even read',
    async (state) => {
      let read = false;
      const answer = capacity;
      capacity = (n) => ((read = true), answer(n));
      finality = { ...finality, state };
      const res = await askCapacity();
      expect(res.status).toBe(503);
      expect(await res.json()).toMatchObject({ error: 'OUTFLOW_HISTORY_UNAVAILABLE' });
      expect(read).toBe(false);
    },
  );

  it('no finalized block read yet → 503', async () => {
    finality = { ...finality, snapshot: null };
    expect((await askCapacity()).status).toBe(503);
  });

  it('needs the internal key', async () => {
    expect((await askCapacity('wrong')).status).toBe(401);
  });
});
