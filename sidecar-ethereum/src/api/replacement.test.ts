import { readFileSync } from 'node:fs';
import type { Server } from 'node:http';
import type { AddressInfo } from 'node:net';
import { resolve } from 'node:path';
import { afterAll, beforeAll, beforeEach, describe, expect, it } from 'vitest';
import type { EthFeeEstimationService } from '../fee/FeeEstimationService.js';
import { RpcError } from '../rpc/RpcClient.js';
import type { TransferService } from '../transfer/TransferService.js';
import { EthereumHdWallet } from '../wallet/HdWalletService.js';
import { createApp } from './routes.js';

/**
 * T179 — the two things the retry tool adds to the HTTP surface: the
 * `replacesRevertedTxHash` field of the three sends and the signing record.
 * Bodies are the shared files in `contracts/` (the backend asserts them too).
 */

const KEY = 'i'.repeat(64);
const example = (path: string) =>
  JSON.parse(readFileSync(resolve(__dirname, '../../contracts', path), 'utf8')) as Record<
    string,
    unknown
  >;
const HASH = '0x' + 'cd'.repeat(32);
const calls: Array<Record<string, unknown> | unknown[]> = [];
const sent = async (request: Record<string, unknown>) => {
  calls.push(request);
  return { txHash: HASH, nonce: 1, replayed: false };
};
let record: () => Promise<unknown>;
const service = {
  payout: sent,
  refund: sent,
  sweep: sent,
  signingRecord: (...args: unknown[]) => (calls.push(args), record()),
} as unknown as TransferService;

let server: Server;
let base: string;
beforeAll(async () => {
  server = createApp({
    internalKey: KEY,
    chainId: 11155111,
    wallet: new EthereumHdWallet(`${'abandon '.repeat(11)}about`),
    finality: () => ({ state: 'ok', snapshot: null, ageSeconds: null, lastError: null }),
    transfers: service,
    feeEstimator: {} as EthFeeEstimationService,
  }).listen(0, '127.0.0.1');
  await new Promise((r) => server.once('listening', r));
  base = `http://127.0.0.1:${(server.address() as AddressInfo).port}/api/transfer/`;
});
afterAll(async () => {
  await new Promise((r) => server.close(r));
});
beforeEach(() => {
  calls.length = 0;
  record = async () => example('signing-record/response.json');
});

const post = (path: string, body: unknown) =>
  fetch(base + path, {
    method: 'POST',
    headers: { 'content-type': 'application/json', 'x-internal-key': KEY },
    body: JSON.stringify(body),
  });

const payout = example('transfer-payout/replacement.request.json');
const id = payout.blockchainTransactionId;
const deposit = { depositIndex: 5, depositAddress: '0x9858EfFD232B4033E47d90003D41EC34EcaEda94' };
const common = {
  network: 'ETHEREUM',
  blockchainTransactionId: id,
  amount: '98.2',
  token: 'USDT',
  feeCapUsd: '0.5',
};
const to = payout.toAddress;
const FLOWS: Array<[string, string, Record<string, unknown>]> = [
  ['a payout', 'payout', payout],
  ['a refund', 'refund', { ...common, ...deposit, toBuyerAddress: to, refundType: 'BUYER_REFUND' }],
  [
    'a hot-wallet refund',
    'refund',
    { ...common, source: 'HOT_WALLET', toBuyerAddress: to, refundType: 'BUYER_REFUND' },
  ],
  ['a sweep', 'sweep', { ...common, ...deposit, toHotWalletAddress: to }],
];

describe('replacesRevertedTxHash', () => {
  it.each(FLOWS)('reaches the service for %s', async (_name, path, body) => {
    const upper = '0x' + 'CD'.repeat(32);
    expect((await post(path, { ...body, replacesRevertedTxHash: upper })).status).toBe(200);
    expect(calls[0]).toMatchObject({ blockchainTransactionId: id, replacesRevertedTxHash: HASH });
  });

  it.each(FLOWS)('is a refusal when malformed, for %s', async (_name, path, body) => {
    for (const bad of ['cd'.repeat(32), '0x12', 7, true]) {
      const res = await post(path, { ...body, replacesRevertedTxHash: bad });
      expect(res.status).toBe(400);
    }
    expect(calls).toHaveLength(0);
  });
});

describe('expectedFromAddress', () => {
  const HOT_FLOWS = [FLOWS[0], FLOWS[2]];

  it.each(HOT_FLOWS)('reaches the service for %s', async (_name, path, body) => {
    const expectedFromAddress = payout.expectedFromAddress;
    expect((await post(path, { ...body, expectedFromAddress })).status).toBe(200);
    expect(calls[0]).toMatchObject({ expectedFromAddress });
    const older = { ...body };
    delete older.expectedFromAddress;
    expect((await post(path, older)).status).toBe(200);
    expect(calls[1]).not.toHaveProperty('expectedFromAddress');
  });

  it.each(HOT_FLOWS)('is a refusal when malformed, for %s', async (_name, path, body) => {
    for (const bad of ['TLa2f6VPqDgRE67v1736s7bJ8Ray5wYjU7', '', 7]) {
      expect((await post(path, { ...body, expectedFromAddress: bad })).status).toBe(400);
    }
    expect(calls).toHaveLength(0);
  });
});

describe('POST /api/transfer/signing-record', () => {
  const request = example('signing-record/request.json');

  it('accepts the backend request file and answers the shared response file', async () => {
    const res = await post('signing-record', request);
    expect(res.status).toBe(200);
    expect(await res.json()).toEqual(example('signing-record/response.json'));
    expect(calls[0]).toEqual([request.blockchainTransactionId, request.from]);
  });

  it.each([{ blockchainTransactionId: 'x' }, { from: 'TLa2f6VPqDgRE67v1736s7bJ8Ray5wYjU7' }])(
    '400 for %j',
    async (change) => {
      expect((await post('signing-record', { ...request, ...change })).status).toBe(400);
      expect(calls).toHaveLength(0);
    },
  );

  it('502 when the node cannot answer', async () => {
    record = () => Promise.reject(new RpcError('down', 'transport', 'fake'));
    expect((await post('signing-record', request)).status).toBe(502);
  });
});
