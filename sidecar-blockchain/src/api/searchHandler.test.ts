import { afterAll, beforeAll, beforeEach, describe, expect, it } from 'vitest';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import type { Server } from 'node:http';
import type { AddressInfo } from 'node:net';
import express from 'express';
import { createRouter, type RouterDeps } from './routes.js';
import { SidecarError } from '../errors/SidecarError.js';
import type {
  SearchRequest,
  SearchResult,
  TransferSearcher,
} from '../transfer/TransferSearcher.js';

/**
 * T179 — `POST /api/transfer/search` through the real router. The bodies are
 * `contracts/transfer-search/*.json`, asserted by the backend's contract test too.
 */

const KEY = 's'.repeat(64);
const example = (name: string) =>
  JSON.parse(
    readFileSync(resolve(__dirname, '../../contracts/transfer-search', name), 'utf8'),
  ) as Record<string, unknown>;
const request = example('request.json');
const response = example('response.json');

let answer: SearchResult | Error;
const asked: SearchRequest[] = [];
const searcher = {
  search: async (r: SearchRequest) => {
    asked.push(r);
    if (answer instanceof Error) throw answer;
    return answer;
  },
} as unknown as TransferSearcher;

const servers: Server[] = [];
async function listen(deps: Partial<RouterDeps>): Promise<string> {
  const app = express();
  app.use(express.json());
  app.use(createRouter({ internalKey: KEY, ...deps } as unknown as RouterDeps));
  const server = app.listen(0, '127.0.0.1');
  servers.push(server);
  await new Promise((r) => server.once('listening', r));
  return `http://127.0.0.1:${(server.address() as AddressInfo).port}/api/transfer/search`;
}

let url: string;
beforeAll(async () => {
  url = await listen({ transferSearcher: searcher });
});
beforeEach(() => {
  asked.length = 0;
  answer = response as unknown as SearchResult;
});
afterAll(async () => {
  for (const server of servers) await new Promise((r) => server.close(r));
});

const post = (to: string, body: unknown, key = KEY) =>
  fetch(to, {
    method: 'POST',
    headers: { 'content-type': 'application/json', 'x-internal-key': key },
    body: JSON.stringify(body),
  });

describe('POST /api/transfer/search (TRON)', () => {
  it('accepts the backend request file and answers the shared response file', async () => {
    const res = await post(url, request);
    expect(res.status).toBe(200);
    expect(await res.json()).toEqual(response);
    expect(asked[0]).toEqual({
      token: 'USDT',
      from: request.from,
      to: request.to,
      amountUnits: 98_200_000n,
      sinceMs: request.sinceMs,
    });
  });

  it.each([
    ['an unknown token', { token: 'DAI' }],
    ['no sender', { from: undefined }],
    ['a recipient of another network', { to: '0x5aaeb6053f3e94c9b9a09f33669435e7ef1beaed' }],
    ['seven decimals (never rounded)', { amount: '98.2000001' }],
    ['a numeric amount', { amount: 98.2 }],
    ['no start', { sinceMs: undefined }],
    ['a start that is text', { sinceMs: '1798700400000' }],
    ['a start of zero', { sinceMs: 0 }],
  ])('400 for %s, nothing asked', async (_name, change) => {
    const res = await post(url, { ...request, ...change });
    expect(res.status).toBe(400);
    expect(await res.json()).toMatchObject({ error: 'INVALID_SEARCH_REQUEST' });
    expect(asked).toHaveLength(0);
  });

  it.each([
    new SidecarError('unreadable', 'TRANSFER_SEARCH_UNREADABLE', true),
    new Error('socket hang up'),
  ])('502 when the chain cannot be read (%s)', async (error) => {
    answer = error;
    expect((await post(url, request)).status).toBe(502);
  });

  it('needs the internal key and this network', async () => {
    expect((await post(url, request, 'wrong')).status).toBe(401);
    expect((await post(url, { ...request, network: 'ETHEREUM' })).status).toBe(400);
    expect(asked).toHaveLength(0);
  });

  it('answers 501 when not wired', async () => {
    expect((await post(await listen({}), request)).status).toBe(501);
  });
});
