import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import express from 'express';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import type { AddressInfo } from 'net';

const spyLog = vi.hoisted(() => {
  const lines: string[] = [];
  const record = (...args: unknown[]) => void lines.push(JSON.stringify(args));
  return { lines, logger: { info: record, warn: record, error: record, debug: record } };
});

vi.mock('../logger.js', () => ({
  logger: spyLog.logger,
  loggerForRequest: () => ({ logger: spyLog.logger, correlationId: 'test-correlation-id' }),
}));
// The prom-client registry is process-wide; this suite does not need the metrics.
vi.mock('../metrics.js', () => ({
  metricsHandler: (_req: unknown, res: { end: (s: string) => void }) => res.end(''),
}));

import { buildRouter } from './routes.js';
import { correlationMiddleware } from './middleware.js';
import { InMemoryInventoryCache } from '../cache/InventoryCache.js';
import { InMemoryLimitedAccountCache } from '../cache/LimitedAccountCache.js';
import { PartnerInventoryFetcher } from '../platform/PartnerInventoryFetcher.js';
import { PlatformAccountQueue } from '../platform/PlatformAccountQueue.js';
import { CommunityReadQueue } from '../queue/CommunityReadQueue.js';
import { RateLimitedQueue, type TaskQueue } from '../queue/RateLimitedQueue.js';
import { HttpInventoryFetcher } from '../trade/HttpInventoryFetcher.js';
import { InventoryService } from '../trade/InventoryService.js';
import { LimitedAccountService } from '../trade/LimitedAccountService.js';
import { MarketInventoryService } from '../trade/MarketInventoryService.js';

/**
 * T185 — the routes, services and queue wired together against a scripted
 * Steam (08 §11.2, §11.3). Nothing here reaches the network.
 */
const KEY = 'test-internal-key-'.padEnd(64, 'k');
const SELLER = '76561198000000001';
const BUYER = '76561198000000002';

type SteamAnswer = { status: number; body: unknown } | 'hang';
type Steam = (url: URL) => SteamAnswer;

function page(index: number, total: number): SteamAnswer {
  return {
    status: 200,
    body: {
      success: 1,
      total_inventory_count: total,
      assets: [{ assetid: `A${index}`, classid: 'C1', instanceid: '0' }],
      descriptions: [{ classid: 'C1', instanceid: '0', name: 'AK-47', tradable: 1 }],
      ...(index + 1 < total ? { more_items: 1, last_assetid: `A${index}` } : {}),
    },
  };
}
const pageOf = (url: URL): number => {
  const start = url.searchParams.get('start_assetid');
  return start === null ? 0 : Number(start.slice(1)) + 1;
};
const profile = (limited: 0 | 1): SteamAnswer => ({
  status: 200,
  body: `<profile><isLimitedAccount>${limited}</isLimitedAccount></profile>`,
});
const isProfile = (url: URL): boolean => url.pathname.startsWith('/profiles/');
const healthy: Steam = (url) => (isProfile(url) ? profile(0) : page(pageOf(url), 1));

function services(steam: { answer: Steam }, queue: TaskQueue) {
  const calls: { url: string; at: number }[] = [];
  const fetchImpl = ((input: string, init?: { signal?: AbortSignal }) => {
    calls.push({ url: input, at: Date.now() });
    const answer = steam.answer(new URL(input));
    if (answer === 'hang') {
      return new Promise((_, reject) => {
        init?.signal?.addEventListener('abort', () => reject(new Error('aborted')));
      });
    }
    const text = typeof answer.body === 'string' ? answer.body : JSON.stringify(answer.body);
    return Promise.resolve(new Response(text, { status: answer.status }));
  }) as unknown as typeof fetch;
  const fetcher = new HttpInventoryFetcher({ fetchImpl });
  const cache = new InMemoryInventoryCache();
  const limitedCache = new InMemoryLimitedAccountCache();
  const tooLarge = vi.fn();
  const pages = vi.fn();
  return {
    calls,
    cache,
    limitedCache,
    tooLarge,
    pages,
    inventoryService: new InventoryService(fetcher, cache, queue),
    marketInventoryService: new MarketInventoryService({
      fetcher,
      onPages: pages,
      onTooLarge: tooLarge,
    }),
    limitedAccountService: new LimitedAccountService({
      cache: limitedCache,
      queue,
      fetchFn: fetchImpl as never,
    }),
  };
}

const closers: (() => Promise<void>)[] = [];

async function serve(answer: Steam = healthy) {
  const steam = { answer };
  const queue = new CommunityReadQueue({ requestsPerMinute: 10 });
  const wired = services(steam, queue);
  const partnerRead = vi.fn(async () => ({ result: 'READ' as const, contexts: [] }));
  const app = express();
  app.use(express.json());
  app.use(correlationMiddleware);
  app.use(
    buildRouter({
      internalKey: KEY,
      ...wired,
      communityQueue: queue,
      partnerInventoryReader: { read: partnerRead },
    }),
  );
  const server = await new Promise<import('http').Server>((resolve) => {
    const s = app.listen(0, () => resolve(s));
  });
  const base = `http://127.0.0.1:${(server.address() as AddressInfo).port}`;
  closers.push(
    () =>
      new Promise((resolve) => {
        server.closeAllConnections();
        server.close(() => resolve());
      }),
  );
  const get = async (path: string, signal?: AbortSignal) => {
    const res = await fetch(base + path, { headers: { 'X-Internal-Key': KEY }, signal });
    return { status: res.status, body: (await res.json()) as Record<string, unknown> };
  };
  const reserve = async (body: unknown) => {
    const res = await fetch(`${base}/api/inventory-queue/reservations`, {
      method: 'POST',
      headers: { 'X-Internal-Key': KEY, 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
    });
    return { status: res.status, body: (await res.json()) as Record<string, unknown> };
  };
  /** Every call's `Incoming request` line is out, so all of them reached the service. */
  const arrived = (path: string, count: number) =>
    vi.waitFor(() =>
      expect(
        spyLog.lines.filter((l) => l.includes('Incoming request') && l.includes(path)),
      ).toHaveLength(count),
    );
  /** Requests whose caller closed the connection before the answer. */
  const hungUp: string[] = [];
  server.on('request', (req, res) => {
    res.on('close', () => {
      if (!res.writableFinished) hungUp.push(String(req.url));
    });
  });
  /** Keeps the queue busy with one P2P job until the returned function is called. */
  const holdQueue = () => {
    let release!: () => void;
    const job = queue.enqueue(() => new Promise<void>((resolve) => (release = resolve)));
    return () => {
      release();
      return job;
    };
  };
  const reserveId = async (body: Record<string, unknown>) =>
    String((await reserve({ marketLimitPerMinute: 4, ...body })).body.reservationId);
  return {
    ...wired,
    steam,
    queue,
    base,
    get,
    reserve,
    reserveId,
    partnerRead,
    arrived,
    holdQueue,
    hungUp,
  };
}

beforeEach(() => {
  spyLog.lines.length = 0;
});
afterEach(async () => {
  vi.useRealTimers();
  vi.restoreAllMocks();
  await Promise.all(closers.splice(0).map((close) => close()));
});

describe('POST /api/inventory-queue/reservations', () => {
  it('answers with the contract of 08 §11.2, partial grant included', async () => {
    const s = await serve();
    const res = await s.reserve({
      queueClass: 'MARKET_BUY',
      inventory: SELLER,
      tradeCheck: BUYER,
      tradeSamples: 3,
      marketLimitPerMinute: 4,
    });
    expect(res).toEqual({
      status: 200,
      body: {
        reservationId: expect.any(String),
        granted: { inventory: false, tradeSamples: 3 },
        expiresInSeconds: 20,
      },
    });
    const busy = await s.reserve({
      queueClass: 'MARKET_BUY',
      inventory: SELLER,
      marketLimitPerMinute: 4,
    });
    expect(busy.status).toBe(503);
    expect(busy.body).toMatchObject({ code: 'MARKET_QUEUE_BUSY', retryAfterSeconds: 20 });
    expect(s.calls).toEqual([]);
  });

  it.each([
    [{ queueClass: 'P2P', inventory: SELLER, marketLimitPerMinute: 4 }],
    [{ queueClass: 'MARKET_OTHER', inventory: SELLER, marketLimitPerMinute: 4 }],
    [{ queueClass: 'MARKET_BUY', inventory: 'x', marketLimitPerMinute: 4 }],
    [{ queueClass: 'MARKET_BUY', inventory: SELLER }],
    [{ queueClass: 'MARKET_BUY', inventory: SELLER, marketLimitPerMinute: 11 }],
    [{ queueClass: 'MARKET_BUY', marketLimitPerMinute: 4 }],
    [{ queueClass: 'MARKET_BUY', tradeSamples: 1, marketLimitPerMinute: 4 }],
    [{ queueClass: 'MARKET_BUY', tradeCheck: BUYER, tradeSamples: 4, marketLimitPerMinute: 4 }],
  ])('400 for %j', async (body) => {
    expect((await (await serve()).reserve(body)).status).toBe(400);
  });

  it('401 without the internal key or with a wrong one, and no place is taken', async () => {
    const s = await serve();
    const body = { queueClass: 'MARKET_APPROVE', inventory: SELLER, marketLimitPerMinute: 1 };
    const keys: Record<string, string>[] = [{}, { 'X-Internal-Key': 'x'.repeat(KEY.length) }];
    for (const key of keys) {
      const res = await fetch(`${s.base}/api/inventory-queue/reservations`, {
        method: 'POST',
        headers: { ...key, 'Content-Type': 'application/json' },
        body: JSON.stringify(body),
      });
      expect(res.status).toBe(401);
    }
    // The only place of a limit of 1 is still free.
    expect((await s.reserve(body)).status).toBe(200);
  });

  it('answers 500 like the other routes when something throws', async () => {
    const s = await serve();
    const body = { queueClass: 'MARKET_BUY', inventory: SELLER, marketLimitPerMinute: 4 };
    const reserve = vi.spyOn(s.queue, 'reserve').mockImplementation(() => {
      throw new Error('broken');
    });
    expect(await s.reserve(body)).toEqual({ status: 500, body: { error: 'broken' } });

    reserve.mockRestore();
    expect((await s.reserve(body)).status).toBe(200);
  });
});

describe('GET /api/inventory/:steamId with a reservation', () => {
  it('reads live, one request per page, and leaves the P2P cache alone', async () => {
    const s = await serve((url) => page(pageOf(url), 3));
    const id = await s.reserveId({ queueClass: 'MARKET_APPROVE', inventory: SELLER });
    const res = await s.get(`/api/inventory/${SELLER}?reservationId=${id}`);
    expect(res.status).toBe(200);
    expect(res.body).toMatchObject({ visibility: 'PUBLIC', totalCount: 3 });
    expect(s.calls).toHaveLength(3);
    expect(s.queue.requestsInLastMinute()).toBe(3);
    expect(s.pages).toHaveBeenCalledWith(3);
    expect(await s.cache.get(SELLER)).toBeNull();
  });

  it('reads 10 pages; an 11-page inventory is unreadable after 10 requests', async () => {
    for (const [total, status] of [
      [10, 200],
      [11, 503],
    ]) {
      const s = await serve((url) => page(pageOf(url), total));
      const id = await s.reserveId({ queueClass: 'MARKET_APPROVE', inventory: SELLER });
      const res = await s.get(`/api/inventory/${SELLER}?reservationId=${id}`);
      expect(res.status).toBe(status);
      expect(s.calls).toHaveLength(10);
      expect(s.tooLarge).toHaveBeenCalledTimes(total === 11 ? 1 : 0);
      if (status === 503) expect(res.body.code).toBe('STEAM_UNAVAILABLE');
    }
  });

  it('a 429 is not retried: STEAM_RATE_LIMITED, and the next reservation is refused', async () => {
    const s = await serve(() => ({ status: 429, body: 'x' }));
    const id = await s.reserveId({ queueClass: 'MARKET_APPROVE', inventory: SELLER });
    const res = await s.get(`/api/inventory/${SELLER}?reservationId=${id}`);
    expect(res.status).toBe(503);
    expect(res.body).toMatchObject({
      visibility: 'UNAVAILABLE',
      code: 'STEAM_RATE_LIMITED',
      retryAfterSeconds: 240,
    });
    expect(s.calls).toHaveLength(1);
    const next = await s.reserve({
      queueClass: 'MARKET_BUY',
      inventory: SELLER,
      marketLimitPerMinute: 4,
    });
    expect(next.status).toBe(503);
    expect(next.body.code).toBe('STEAM_RATE_LIMITED');
  });

  it('5xx is not retried and stays STEAM_UNAVAILABLE; private stays 422', async () => {
    const s = await serve(() => ({ status: 502, body: 'x' }));
    const id = await s.reserveId({ queueClass: 'MARKET_APPROVE', inventory: SELLER });
    const res = await s.get(`/api/inventory/${SELLER}?reservationId=${id}`);
    expect(res.body).toEqual({
      visibility: 'UNAVAILABLE',
      code: 'STEAM_UNAVAILABLE',
      error: 'HTTP error 502',
    });
    expect(s.calls).toHaveLength(1);

    s.steam.answer = () => ({ status: 403, body: 'null' });
    const second = await s.reserveId({ queueClass: 'MARKET_APPROVE', inventory: SELLER });
    expect((await s.get(`/api/inventory/${SELLER}?reservationId=${second}`)).status).toBe(422);
  });

  it('two reads of one account share one request', async () => {
    let answer!: (value: Response) => void;
    const s = await serve();
    const first = await s.reserveId({ queueClass: 'MARKET_APPROVE', inventory: SELLER });
    const second = await s.reserveId({ queueClass: 'MARKET_BUY', inventory: SELLER });
    // Hold the queue with a P2P job so both callers are waiting together.
    const p2p = s.queue.enqueue(() => new Promise<Response>((resolve) => (answer = resolve)));
    const both = Promise.all([
      s.get(`/api/inventory/${SELLER}?reservationId=${first}`),
      s.get(`/api/inventory/${SELLER}?reservationId=${second}`),
    ]);
    await vi.waitFor(() =>
      expect(spyLog.lines.filter((l) => l.includes('/api/inventory/'))).toHaveLength(2),
    );
    answer(new Response());
    await p2p;
    const [a, b] = await both;
    expect(a.status).toBe(200);
    expect(b).toEqual(a);
    expect(s.calls).toHaveLength(1);
  });

  it('the first caller hanging up does not stop the read the second one joined', async () => {
    const s = await serve();
    const first = await s.reserveId({ queueClass: 'MARKET_APPROVE', inventory: SELLER });
    const second = await s.reserveId({ queueClass: 'MARKET_BUY', inventory: SELLER });
    const release = s.holdQueue();
    const caller = new AbortController();
    const gone = s.get(`/api/inventory/${SELLER}?reservationId=${first}`, caller.signal);
    gone.catch(() => {});
    await s.arrived('/api/inventory/', 1);
    const stays = s.get(`/api/inventory/${SELLER}?reservationId=${second}`);
    await s.arrived('/api/inventory/', 2);
    caller.abort();
    await expect(gone).rejects.toThrow();
    await vi.waitFor(() => expect(s.hungUp).toHaveLength(1));
    await release();
    expect(await stays).toMatchObject({ status: 200, body: { visibility: 'PUBLIC' } });
    expect(s.calls).toHaveLength(1);
  });

  it('a list shorter than the count Steam gives is unreadable, not "item gone"', async () => {
    const s = await serve(() => {
      const partial = page(0, 1) as { status: number; body: Record<string, unknown> };
      return { status: 200, body: { ...partial.body, total_inventory_count: 5 } };
    });
    const id = await s.reserveId({ queueClass: 'MARKET_APPROVE', inventory: SELLER });
    const res = await s.get(`/api/inventory/${SELLER}?reservationId=${id}`);
    expect(res.status).toBe(503);
    expect(res.body).toMatchObject({ visibility: 'UNAVAILABLE', code: 'STEAM_UNAVAILABLE' });
    expect(res.body).not.toHaveProperty('items');
  });

  /** One page with `sent` items out of `total`; `more` is what Steam says about a next page. */
  const shortPage = (sent: number, total: number, more: object = {}): SteamAnswer => ({
    status: 200,
    body: {
      success: 1,
      total_inventory_count: total,
      assets: Array.from({ length: sent }, (_, i) => ({ assetid: `A${i}`, classid: 'C1' })),
      descriptions: [{ classid: 'C1', instanceid: '0', name: 'AK-47', tradable: 1 }],
      ...more,
    },
  });

  // Measured 2026-12-28: an inventory permanently states 269 items and sends 267.
  it('Steam ends the list slightly short of its own total: read, marked as not complete', async () => {
    const s = await serve(() => shortPage(267, 269));
    const id = await s.reserveId({ queueClass: 'MARKET_APPROVE', inventory: SELLER });
    const res = await s.get(`/api/inventory/${SELLER}?reservationId=${id}`);
    expect(res.status).toBe(200);
    expect(res.body).toMatchObject({ visibility: 'PUBLIC', totalCount: 269, complete: false });
    expect(res.body.items).toHaveLength(267);
  });

  it('a whole list says so', async () => {
    const s = await serve(() => shortPage(3, 3));
    const id = await s.reserveId({ queueClass: 'MARKET_APPROVE', inventory: SELLER });
    const res = await s.get(`/api/inventory/${SELLER}?reservationId=${id}`);
    expect(res.body).toMatchObject({ visibility: 'PUBLIC', totalCount: 3, complete: true });
  });

  it.each([
    ['exactly a tenth missing', 90, 100, 200],
    ['more than a tenth missing', 89, 100, 503],
    ['half missing', 50, 100, 503],
    ['no items at all', 0, 5, 503],
  ])('%s: %i of %i → %i', async (_label, sent, total, status) => {
    const s = await serve(() => shortPage(sent, total));
    const id = await s.reserveId({ queueClass: 'MARKET_APPROVE', inventory: SELLER });
    const res = await s.get(`/api/inventory/${SELLER}?reservationId=${id}`);
    expect(res.status).toBe(status);
    if (status === 503) expect(res.body).not.toHaveProperty('items');
  });

  const firstPage = shortPage(267, 269, { more_items: 1, last_assetid: 'A266' });
  it.each([
    ['says more items follow but not where', shortPage(267, 269, { more_items: 1 }), 'hang'],
    [
      'ends in a page without items',
      firstPage,
      { status: 200, body: { success: 1, total_inventory_count: 269 } },
    ],
    ['ends in an error', firstPage, { status: 500, body: 'x' }],
  ] as [string, SteamAnswer, SteamAnswer][])(
    'a read that %s is unreadable',
    async (_label, first, second) => {
      const s = await serve((url) => (url.searchParams.has('start_assetid') ? second : first));
      const id = await s.reserveId({ queueClass: 'MARKET_APPROVE', inventory: SELLER });
      const res = await s.get(`/api/inventory/${SELLER}?reservationId=${id}`);
      expect(res.status).toBe(503);
      expect(res.body).not.toHaveProperty('items');
    },
  );

  /** Two pages: items `first` (from, to), then items `second`; `total` on both. */
  const twoPages =
    (first: [number, number], second: [number, number], total: number): Steam =>
    (url) => {
      const isSecond = url.searchParams.has('start_assetid');
      const [from, to] = isSecond ? second : first;
      return {
        status: 200,
        body: {
          success: 1,
          total_inventory_count: total,
          assets: Array.from({ length: to - from }, (_, i) => ({
            assetid: `A${from + i}`,
            classid: 'C1',
          })),
          descriptions: [{ classid: 'C1', instanceid: '0', name: 'AK-47', tradable: 1 }],
          ...(isSecond ? {} : { more_items: 1, last_assetid: `A${to - 1}` }),
        },
      };
    };

  // T186: rows are not items; "A9" twice must not hide a missing "A10".
  it.each([
    ['the second page starts over', twoPages([0, 1000], [0, 999], 1009), 1000, 1009],
    ['one item on two pages, one missing', twoPages([0, 1000], [999, 1008], 1009), 1008, 1009],
  ])('%s: each item once, marked as not complete', async (_label, steam, items, total) => {
    const s = await serve(steam);
    const id = await s.reserveId({ queueClass: 'MARKET_APPROVE', inventory: SELLER });
    const res = await s.get(`/api/inventory/${SELLER}?reservationId=${id}`);
    expect(res.status).toBe(200);
    expect(res.body).toMatchObject({ totalCount: total, tradeableCount: items, complete: false });
    const ids = (res.body.items as { assetId: string }[]).map((i) => i.assetId);
    expect(ids).toHaveLength(items);
    expect(new Set(ids).size).toBe(items);
  });

  it.each([
    ['the second page starts over, too much is missing', twoPages([0, 10], [0, 9], 19)],
    ['one item on two pages, none missing', twoPages([0, 10], [9, 19], 19)],
  ])('%s: unreadable', async (_label, steam) => {
    const s = await serve(steam);
    const id = await s.reserveId({ queueClass: 'MARKET_APPROVE', inventory: SELLER });
    const res = await s.get(`/api/inventory/${SELLER}?reservationId=${id}`);
    expect(res.status).toBe(503);
    expect(res.body).toMatchObject({ visibility: 'UNAVAILABLE', code: 'STEAM_UNAVAILABLE' });
    expect(res.body).not.toHaveProperty('items');
  });

  it('two pages without a repeated item: whole', async () => {
    const s = await serve(twoPages([0, 10], [10, 19], 19));
    const id = await s.reserveId({ queueClass: 'MARKET_APPROVE', inventory: SELLER });
    const res = await s.get(`/api/inventory/${SELLER}?reservationId=${id}`);
    expect(res.body).toMatchObject({ totalCount: 19, complete: true });
  });

  it('P2P: a repeated item is answered and cached as before', async () => {
    const s = await serve(twoPages([0, 10], [9, 19], 20));
    const res = await s.get(`/api/inventory/${SELLER}`);
    expect(res.status).toBe(200);
    expect(res.body).toMatchObject({ visibility: 'PUBLIC', totalCount: 20 });
    expect(res.body.items).toHaveLength(20);
    expect((await s.cache.get(SELLER))?.totalCount).toBe(20);
  });

  // 02 §24.1 — delivery of a P2P transaction is decided by counting this list.
  it('P2P: the same answer stays unreadable, uncached, and a whole one has no new field', async () => {
    const s = await serve(() => shortPage(267, 269));
    const short = await s.get(`/api/inventory/${SELLER}`);
    expect(short.status).toBe(503);
    expect(Object.keys(short.body)).toEqual(['visibility', 'code', 'error']);
    expect(await s.cache.get(SELLER)).toBeNull();
    s.steam.answer = () => shortPage(1, 1);
    const whole = await s.get(`/api/inventory/${SELLER}`);
    expect(Object.keys(whole.body)).toEqual([
      'visibility',
      'items',
      'totalCount',
      'tradeableCount',
    ]);
  });

  it.each([
    [{ success: 1 }],
    [{ success: 1, rwgrsn: -2 }],
    [{ ...(page(0, 1) as { body: object }).body, total_inventory_count: undefined }],
  ])('200 without a total is unreadable, not "all items gone": %j', async (body) => {
    const s = await serve(() => ({ status: 200, body }));
    const id = await s.reserveId({ queueClass: 'MARKET_APPROVE', inventory: SELLER });
    const res = await s.get(`/api/inventory/${SELLER}?reservationId=${id}`);
    expect(res.status).toBe(503);
    expect(res.body).toMatchObject({ visibility: 'UNAVAILABLE', code: 'STEAM_UNAVAILABLE' });
  });

  it('the caller hanging up stops the request and frees the queue for P2P', async () => {
    const s = await serve(() => 'hang');
    const id = await s.reserveId({ queueClass: 'MARKET_APPROVE', inventory: SELLER });
    const caller = new AbortController();
    const read = s.get(`/api/inventory/${SELLER}?reservationId=${id}`, caller.signal);
    read.catch(() => {});
    await vi.waitFor(() => expect(s.calls).toHaveLength(1));
    const p2p = s.queue.enqueue(async () => 'p2p');
    caller.abort();
    await expect(read).rejects.toThrow();
    await expect(p2p).resolves.toBe('p2p');
  });

  it('refuses a class without a reservation, a reused, a foreign and an unknown one', async () => {
    const s = await serve();
    expect((await s.get(`/api/inventory/${SELLER}?queueClass=MARKET_BUY`)).status).toBe(400);
    expect((await s.get(`/api/inventory/${SELLER}?reservationId=`)).status).toBe(400);
    const id = await s.reserveId({ queueClass: 'MARKET_APPROVE', inventory: SELLER });
    const foreign = await s.get(`/api/inventory/${BUYER}?reservationId=${id}`);
    expect([foreign.status, foreign.body.code]).toEqual([409, 'RESERVATION_MISMATCH']);
    await s.get(`/api/inventory/${SELLER}?reservationId=${id}`);
    expect((await s.get(`/api/inventory/${SELLER}?reservationId=${id}`)).status).toBe(409);
    const unknown = await s.get(
      `/api/inventory/${SELLER}?reservationId=6f1c2f0e-6c0b-4e55-9a51-0d5a1f0f8a11`,
    );
    expect([unknown.status, unknown.body.code]).toEqual([503, 'STEAM_UNAVAILABLE']);
    expect(s.calls).toHaveLength(1);
  });
});

describe('GET /api/account-limited/:steamId with a reservation', () => {
  const buy = { queueClass: 'MARKET_BUY', tradeCheck: BUYER };

  it('reads exactly the granted samples; a partial check does not mark the account clean', async () => {
    const s = await serve();
    const id = await s.reserveId({ ...buy, tradeSamples: 1 });
    const res = await s.get(`/api/account-limited/${BUYER}?reservationId=${id}`);
    expect(res).toEqual({ status: 200, body: { limited: false, samples: 1, source: 'live' } });
    expect(await s.limitedCache.isKnownClean(BUYER)).toBe(false);
  });

  it('three samples in one call mark it clean, 3 s apart; a known clean account costs nothing', async () => {
    const s = await serve();
    const id = await s.reserveId({ ...buy, tradeSamples: 3 });
    const res = await s.get(`/api/account-limited/${BUYER}?reservationId=${id}`);
    expect(res.body).toEqual({ limited: false, samples: 3, source: 'live' });
    expect(s.calls[1].at - s.calls[0].at).toBeGreaterThanOrEqual(2_990);
    expect(await s.limitedCache.isKnownClean(BUYER)).toBe(true);

    const again = await s.reserveId({
      queueClass: 'MARKET_APPROVE',
      tradeCheck: BUYER,
      tradeSamples: 1,
    });
    const cached = await s.get(`/api/account-limited/${BUYER}?reservationId=${again}`);
    expect(cached.body).toEqual({ limited: false, samples: 0, source: 'cache' });
    expect(s.calls).toHaveLength(3);
  }, 15_000);

  /** ⚠ PARA — the backend adds up `samples`; one read must not count twice. */
  describe('two checks of one buyer at the same time', () => {
    const checkBoth = async (
      s: Awaited<ReturnType<typeof serve>>,
      firstSamples: number,
      secondSamples: number,
    ) => {
      const first = await s.reserveId({ ...buy, tradeSamples: firstSamples });
      const second = await s.reserveId({ ...buy, tradeSamples: secondSamples });
      const release = s.holdQueue();
      const path = `/api/account-limited/${BUYER}`;
      const a = s.get(`${path}?reservationId=${first}`);
      await s.arrived(path, 1);
      const b = s.get(`${path}?reservationId=${second}`);
      await s.arrived(path, 2);
      await release();
      return Promise.all([a, b]);
    };

    it('the samples reported add up to the requests Steam got (1 + 1)', async () => {
      const s = await serve();
      const [a, b] = await checkBoth(s, 1, 1);
      expect(a).toEqual({ status: 200, body: { limited: false, samples: 1, source: 'live' } });
      expect(b).toEqual({
        status: 200,
        body: { limited: false, samples: 0, source: 'live', joined: true },
      });
      expect(s.calls).toHaveLength(1);
    });

    it('2 + 1 reserved: two requests, two samples, the account is not marked clean', async () => {
      const s = await serve();
      const [a, b] = await checkBoth(s, 2, 1);
      expect(s.calls).toHaveLength(2);
      expect(Number(a.body.samples) + Number(b.body.samples)).toBe(2);
      expect([a.body.joined, b.body.joined]).toEqual([undefined, true]);
      expect(await s.limitedCache.isKnownClean(BUYER)).toBe(false);
    }, 15_000);

    it('"restricted" reaches the joined call as it is, with 0 samples', async () => {
      const s = await serve(() => profile(1));
      const [, b] = await checkBoth(s, 1, 1);
      expect(b.body).toEqual({ limited: true, samples: 0, source: 'live', joined: true });
    });

    it('"unreadable" too: only the call that read reports the sample before the failure', async () => {
      let n = 0;
      const s = await serve(() =>
        n++ === 0 ? profile(0) : { status: 200, body: '<html></html>' },
      );
      const [a, b] = await checkBoth(s, 2, 1);
      expect(a.body).toMatchObject({ code: 'STEAM_PROFILE_UNREADABLE', samples: 1 });
      expect(a.body).not.toHaveProperty('joined');
      expect(b.status).toBe(503);
      expect(b.body).toMatchObject({
        code: 'STEAM_PROFILE_UNREADABLE',
        samples: 0,
        joined: true,
      });
    }, 15_000);
  });

  it('a restricted account ends the check at once and is not stored', async () => {
    const s = await serve(() => profile(1));
    const id = await s.reserveId({ ...buy, tradeSamples: 3 });
    const res = await s.get(`/api/account-limited/${BUYER}?reservationId=${id}`);
    expect(res.body).toEqual({ limited: true, samples: 1, source: 'live' });
    expect(await s.limitedCache.isKnownClean(BUYER)).toBe(false);
  });

  it('a failure reports the samples read before it; 429 and a broken page differ', async () => {
    let n = 0;
    const s = await serve(() => (n++ === 0 ? profile(0) : { status: 200, body: '<html></html>' }));
    const id = await s.reserveId({ ...buy, tradeSamples: 2 });
    const broken = await s.get(`/api/account-limited/${BUYER}?reservationId=${id}`);
    expect(broken.status).toBe(503);
    expect(broken.body).toMatchObject({ code: 'STEAM_PROFILE_UNREADABLE', samples: 1 });

    s.steam.answer = () => ({ status: 429, body: '<html></html>' });
    const second = await s.reserveId({ ...buy, tradeSamples: 1 });
    const blocked = await s.get(`/api/account-limited/${BUYER}?reservationId=${second}`);
    expect(blocked.body).toMatchObject({
      code: 'STEAM_RATE_LIMITED',
      samples: 0,
      retryAfterSeconds: 240,
    });
  }, 15_000);
});

/**
 * T186 — the bodies the backend sends (contracts/market-reads/requests.json;
 * MarketReadsContractTests holds the backend to the same file), against the real
 * queue. ⚠ PARA — the seller's approval must not be lost because the buyer is
 * already known.
 */
describe('a buyer the 24-hour record knows', () => {
  const requests = JSON.parse(
    readFileSync(resolve(__dirname, '../../contracts/market-reads/requests.json'), 'utf8'),
  ) as Record<
    'purchase' | 'purchaseWithOneReadLeft' | 'purchaseOfStoredBuyer' | 'approval' | 'publish',
    Record<string, unknown>
  >;
  type Served = Awaited<ReturnType<typeof serve>>;

  /** Reserves and reads the inventory; both must work and cost Steam one request. */
  const readsInventory = async (s: Served, body: unknown) => {
    const before = s.calls.length;
    const place = await s.reserve(body);
    expect(place).toMatchObject({ status: 200, body: { granted: { inventory: true } } });
    const read = await s.get(
      `/api/inventory/${SELLER}?reservationId=${String(place.body.reservationId)}`,
    );
    expect(read).toMatchObject({ status: 200, body: { visibility: 'PUBLIC' } });
    expect(s.calls.length - before).toBe(1);
    return place.body;
  };

  it('checked by P2P: the purchase reads the inventory, and the approval right after it too', async () => {
    const s = await serve();
    expect((await s.get(`/api/account-limited/${BUYER}`)).body).toMatchObject({ samples: 3 });

    const place = await readsInventory(s, requests.purchase);
    expect(place.granted).toEqual({ inventory: true, tradeSamples: 0 });
    expect(place.tradeCheckCleanForSeconds).toBeGreaterThan(86_300);
    expect(place.tradeCheckCleanForSeconds).toBeLessThanOrEqual(86_400);

    await readsInventory(s, requests.approval);
  }, 15_000);

  it('one other read in the window does not make the approval busy, try after try', async () => {
    const s = await serve();
    await s.limitedCache.markClean(BUYER);
    await readsInventory(s, requests.publish);
    await readsInventory(s, requests.approval);
    await readsInventory(s, requests.approval);
  });

  it('costs the same places as a buyer the backend itself knows', async () => {
    for (const purchase of [requests.purchaseOfStoredBuyer, requests.purchase]) {
      const s = await serve();
      await s.limitedCache.markClean(BUYER);
      await readsInventory(s, requests.publish);
      await readsInventory(s, purchase);
      await readsInventory(s, purchase);
      expect((await s.reserve(purchase)).status).toBe(503); // the approval's own place
      await readsInventory(s, requests.approval);
    }
  });

  it('is reported when there is no place or Steam blocks: the purchase can go on without the inventory', async () => {
    const s = await serve();
    await s.limitedCache.markClean(BUYER);
    for (let i = 0; i < 3; i++) await readsInventory(s, requests.purchase);
    const busy = await s.reserve(requests.purchase);
    expect(busy).toMatchObject({
      status: 503,
      body: { code: 'MARKET_QUEUE_BUSY', tradeCheckCleanForSeconds: expect.any(Number) },
    });

    s.steam.answer = () => ({ status: 429, body: 'x' });
    const place = await s.reserve(requests.approval);
    await s.get(`/api/inventory/${SELLER}?reservationId=${String(place.body.reservationId)}`);
    expect(await s.reserve(requests.purchase)).toMatchObject({
      status: 503,
      body: { code: 'STEAM_RATE_LIMITED', tradeCheckCleanForSeconds: expect.any(Number) },
    });
  });

  it('a record in its last second, or over, is not used: samples are reserved', async () => {
    const s = await serve();
    await s.limitedCache.markClean(BUYER);
    const left = vi.spyOn(s.limitedCache, 'cleanForSeconds').mockResolvedValue(0);
    const place = await s.reserve(requests.purchase);
    expect(left).toHaveBeenCalledWith(BUYER);
    expect(place.body.granted).toEqual({ inventory: false, tradeSamples: 3 });
    expect(place.body).not.toHaveProperty('tradeCheckCleanForSeconds');
  });

  it('a caller that does not ask for the record gets the samples it asked for', async () => {
    const s = await serve();
    await s.limitedCache.markClean(BUYER);
    const before = { ...requests.purchase };
    delete before.acceptKnownClean;
    delete before.maxReads;
    const place = await s.reserve(before);
    expect(place.body).toEqual({
      reservationId: expect.any(String),
      granted: { inventory: false, tradeSamples: 3 },
      expiresInSeconds: 20,
    });
  });

  it('maxReads caps samples and inventory together, samples first', async () => {
    const granted = async (body: Record<string, unknown>, clean = false) => {
      const s = await serve();
      if (clean) await s.limitedCache.markClean(BUYER);
      return (await s.reserve({ marketLimitPerMinute: 10, ...body })).body.granted;
    };
    const wide = { ...requests.purchase, marketLimitPerMinute: 10 };
    expect(await granted(wide)).toEqual({ inventory: true, tradeSamples: 3 });
    expect(await granted({ ...wide, maxReads: 3 })).toEqual({ inventory: false, tradeSamples: 3 });
    expect(await granted({ ...wide, maxReads: 1 })).toEqual({ inventory: false, tradeSamples: 1 });
    expect(await granted({ ...wide, maxReads: 1 }, true)).toEqual({
      inventory: true,
      tradeSamples: 0,
    });
  });

  it.each([[{ maxReads: 0 }], [{ maxReads: 5 }], [{ maxReads: '1' }], [{ acceptKnownClean: 'x' }]])(
    '400 for %j',
    async (field) => {
      expect((await (await serve()).reserve({ ...requests.purchase, ...field })).status).toBe(400);
    },
  );
});

describe('reads without a class (P2P)', () => {
  it('200 without a total: an empty list, as before (only the marketplace refuses it)', async () => {
    const s = await serve(() => ({ status: 200, body: { success: 1 } }));
    const res = await s.get(`/api/inventory/${SELLER}`);
    expect(res).toMatchObject({ status: 200, body: { visibility: 'PUBLIC', totalCount: 0 } });
  });

  it('a 429 on the inventory: three tries as before, then STEAM_RATE_LIMITED', async () => {
    const s = await serve(() => ({ status: 429, body: 'x' }));
    const res = await s.get(`/api/inventory/${SELLER}`);
    expect(res).toEqual({
      status: 503,
      body: {
        visibility: 'UNAVAILABLE',
        code: 'STEAM_RATE_LIMITED',
        error: 'HTTP error 429',
        retryAfterSeconds: 240,
      },
    });
    expect(s.calls).toHaveLength(3);
  }, 15_000);

  it('a 429 on the trade restriction: STEAM_RATE_LIMITED; other failures as before', async () => {
    const s = await serve(() => ({ status: 429, body: '<html></html>' }));
    const res = await s.get(`/api/account-limited/${BUYER}`);
    expect(res.status).toBe(503);
    expect(res.body).toMatchObject({ code: 'STEAM_RATE_LIMITED', retryAfterSeconds: 240 });
    s.steam.answer = () => ({ status: 503, body: '<html></html>' });
    const other = await s.get(`/api/account-limited/${BUYER}`);
    expect(other.body).toEqual({
      code: 'STEAM_PROFILE_UNREADABLE',
      error: expect.stringContaining('html'),
    });
  });

  /**
   * The same script through the queue as it was (RateLimitedQueue) and as it is:
   * same requests at the same moments, same answers, same cache.
   */
  it('requests, moments, answers and cache are the same as with the old queue', async () => {
    const play = async (queue: TaskQueue) => {
      vi.useFakeTimers();
      vi.setSystemTime(new Date('2026-12-28T00:00:00Z'));
      const failures = new Map<string, number>();
      const steam: Steam = (url) => {
        if (isProfile(url)) return profile(0);
        const id = url.pathname.split('/')[2];
        const kind = Number(id.slice(-1));
        const seen = failures.get(id) ?? 0;
        failures.set(id, seen + 1);
        if (kind === 1 && seen === 0) return { status: 429, body: 'x' };
        if (kind === 2) return { status: 503, body: 'x' };
        if (kind === 3) return { status: 403, body: 'null' };
        if (kind === 4) return { status: 401, body: 'null' };
        return page(pageOf(url), kind === 5 ? 3 : 1);
      };
      const s = services({ answer: steam }, queue);
      const reads: Promise<unknown>[] = [];
      for (let i = 0; i < 14; i++) {
        const id = `7656119800000010${i % 7}`;
        reads.push(s.inventoryService.getInventory(id, { refresh: i % 3 === 0 }));
        if (i % 5 === 0)
          reads.push(s.limitedAccountService.isLimited(id).catch((e: Error) => e.name));
        await vi.advanceTimersByTimeAsync(700);
      }
      const all = Promise.all(reads);
      await vi.advanceTimersByTimeAsync(400_000);
      const answers = await all;
      const cached = await Promise.all(
        [0, 1, 2, 3, 4, 5, 6].map((k) => s.cache.get(`7656119800000010${k}`)),
      );
      vi.useRealTimers();
      return { calls: s.calls, answers, cached };
    };
    const before = await play(new RateLimitedQueue(10, 60_000));
    const after = await play(new CommunityReadQueue({ requestsPerMinute: 10 }));
    expect(before.calls.length).toBeGreaterThan(20);
    expect(after).toEqual(before);
  });
});

describe('platform account queue (08 §11.2, criterion 7)', () => {
  it('the route takes P2P and MARKET_VERIFY, nothing else; no class stays the old call', async () => {
    const s = await serve();
    const path = `/api/partner-inventory/${BUYER}?token=abc`;
    expect((await s.get(path)).status).toBe(200);
    expect(s.partnerRead).toHaveBeenLastCalledWith(BUYER, 'abc');
    expect((await s.get(`${path}&queueClass=MARKET_VERIFY`)).status).toBe(200);
    expect(s.partnerRead).toHaveBeenLastCalledWith(BUYER, 'abc', 'MARKET_VERIFY');
    expect((await s.get(`${path}&queueClass=MARKET_BUY`)).status).toBe(400);
  });

  it('the class reaches the queue: a marketplace read waits for the P2P one', async () => {
    const queue = new PlatformAccountQueue({ requestsPerMinute: 12, cooldownSeconds: 60 });
    const partners: string[] = [];
    const outcomes: unknown[] = [];
    const fetcher = new PartnerInventoryFetcher({
      queue,
      onOutcome: (...outcome) => outcomes.push(outcome),
      session: {
        state: 'up',
        cookies: () => ({ sessionId: 's' }) as never,
        refreshAfterRejection: async () => false,
        recordRejectedAfterRefresh: () => {},
        recordPageAccepted: () => {},
      },
      http: {
        request: async (_method, url) => {
          partners.push(new URL(url).searchParams.get('partner')!);
          return {
            status: 200,
            location: null,
            contentType: 'application/json',
            body: '{"success":true,"rgInventory":[],"more":false}',
          };
        },
      },
    });
    let release!: () => void;
    const running = queue.run(() => new Promise<void>((r) => (release = r)), Date.now() + 20_000);
    const market = fetcher.read(SELLER, 't', 'MARKET_VERIFY');
    const p2p = fetcher.read(BUYER, 't');
    release();
    await Promise.all([running, market, p2p]);
    expect(partners[0]).toBe(BUYER);
    expect(partners).toHaveLength(4);
    // 05 §12.12 — the outcome is counted per class.
    expect(outcomes).toEqual([
      ['read', 'P2P'],
      ['read', 'MARKET_VERIFY'],
    ]);
    expect(spyLog.lines.filter((l) => l.includes(SELLER))).toEqual([]);
  });
});

describe('log lines (05 §12.11)', () => {
  it('a marketplace operation logs no reservation id, and no SteamID beyond the request line', async () => {
    const s = await serve((url) => (isProfile(url) ? { status: 429, body: 'x' } : page(0, 1)));
    const id = await s.reserveId({
      queueClass: 'MARKET_APPROVE',
      inventory: SELLER,
      tradeCheck: BUYER,
      tradeSamples: 1,
    });
    await s.get(`/api/inventory/${SELLER}?reservationId=${id}`);
    await s.get(`/api/account-limited/${BUYER}?reservationId=${id}`);
    expect(spyLog.lines.some((l) => l.includes('Marketplace inventory read'))).toBe(true);
    expect(spyLog.lines.filter((l) => l.includes(id))).toEqual([]);
    const withSteamId = spyLog.lines.filter((l) => l.includes(SELLER) || l.includes(BUYER));
    expect(withSteamId.every((l) => l.includes('Incoming request'))).toBe(true);
  });
});

/**
 * T186 — the answers the backend's marketplace client is tested against
 * (MarketReadsContractTests). Every one is produced here by the real
 * routes, services and queue; a changed answer breaks this test first.
 */
describe('contracts/market-reads/answers.json', () => {
  const contract = JSON.parse(
    readFileSync(resolve(__dirname, '../../contracts/market-reads/answers.json'), 'utf8'),
  ) as Record<string, unknown>;
  const RESERVATION = '6f1c2f0e-6c0b-4e55-9a51-0d5a1f0f8a11';
  const buy = {
    queueClass: 'MARKET_BUY',
    inventory: SELLER,
    tradeCheck: BUYER,
    tradeSamples: 3,
    marketLimitPerMinute: 4,
  };
  const inventoryOnly = { queueClass: 'MARKET_BUY', inventory: SELLER };
  const samples = (tradeSamples: number) => ({
    queueClass: 'MARKET_BUY',
    tradeCheck: BUYER,
    tradeSamples,
  });
  type Served = Awaited<ReturnType<typeof serve>>;
  type Answer = { status: number; body: Record<string, unknown> };

  const reserved = async (s: Served, body: unknown): Promise<Answer> => {
    const answer = await s.reserve(body);
    if (answer.body.reservationId !== undefined) {
      expect(answer.body.reservationId).toMatch(/^[0-9a-f-]{36}$/);
      answer.body.reservationId = RESERVATION;
    }
    if (answer.body.tradeCheckCleanForSeconds !== undefined) {
      expect(answer.body.tradeCheckCleanForSeconds).toBeGreaterThan(86_300);
      answer.body.tradeCheckCleanForSeconds = 86_399;
    }
    return answer;
  };
  const inventory = async (s: Served) =>
    s.get(`/api/inventory/${SELLER}?reservationId=${await s.reserveId(inventoryOnly)}`);
  const trade = async (s: Served, count: number) =>
    s.get(`/api/account-limited/${BUYER}?reservationId=${await s.reserveId(samples(count))}`);
  const steamSays = (status: number, body: unknown) => serve(() => ({ status, body }));

  const produce: Record<string, () => Promise<Answer>> = {
    reservationPartial: async () => reserved(await serve(), buy),
    reservationInventoryOnly: async () =>
      reserved(await serve(), { ...inventoryOnly, marketLimitPerMinute: 4 }),
    reservationBusy: async () => {
      const s = await serve();
      await s.reserve(buy);
      return reserved(s, buy);
    },
    reservationKnownClean: async () => {
      const s = await serve();
      await s.limitedCache.markClean(BUYER);
      return reserved(s, { ...buy, acceptKnownClean: true });
    },
    reservationKnownCleanBusy: async () => {
      const s = await serve();
      await s.reserve(buy);
      await s.limitedCache.markClean(BUYER);
      return reserved(s, { ...buy, acceptKnownClean: true });
    },
    reservationKnownCleanBlocked: async () => {
      const s = await steamSays(429, 'x');
      await inventory(s);
      await s.limitedCache.markClean(BUYER);
      return reserved(s, { ...buy, acceptKnownClean: true });
    },
    reservationBlocked: async () => {
      const s = await steamSays(429, 'x');
      await inventory(s);
      return reserved(s, buy);
    },
    reservationInvalid: async () => reserved(await serve(), { ...buy, marketLimitPerMinute: 0 }),
    inventoryPublic: async () =>
      inventory(
        await steamSays(200, {
          success: 1,
          total_inventory_count: 2,
          assets: [
            { assetid: '27348562891', classid: '310776557', instanceid: '302028390' },
            { assetid: '27348562999', classid: '310776999', instanceid: '0' },
          ],
          descriptions: [
            {
              classid: '310776557',
              instanceid: '302028390',
              name: 'AK-47 | Redline',
              market_hash_name: 'AK-47 | Redline (Field-Tested)',
              icon_url: 'abc',
              tradable: 1,
              marketable: 1,
              tags: [
                { category: 'Type', localized_tag_name: 'Rifle' },
                { category: 'Exterior', localized_tag_name: 'Field-Tested' },
              ],
            },
            {
              classid: '310776999',
              instanceid: '0',
              name: 'Operation Case',
              market_hash_name: 'Operation Case',
              icon_url: 'def',
              tradable: 0,
              marketable: 0,
              type: 'Base Grade Container',
            },
          ],
          asset_properties: [
            {
              assetid: '27348562891',
              asset_properties: [
                { propertyid: 1, name: 'Pattern Template', int_value: '412' },
                { propertyid: 2, name: 'Wear Rating', float_value: '0.2214000076055526733' },
                { propertyid: 6, name: 'Item Certificate', string_value: '00180720' },
              ],
            },
          ],
        }),
      ),
    // Ten stated, nine sent, no further page.
    inventoryNotComplete: async () =>
      inventory(
        await steamSays(200, {
          success: 1,
          total_inventory_count: 10,
          assets: Array.from({ length: 9 }, (_, i) => ({
            assetid: `2734856290${i}`,
            classid: '310776999',
            instanceid: '0',
          })),
          descriptions: [
            {
              classid: '310776999',
              instanceid: '0',
              name: 'Operation Case',
              market_hash_name: 'Operation Case',
              tradable: 1,
              marketable: 1,
            },
          ],
        }),
      ),
    inventoryEmpty: async () =>
      inventory(await steamSays(200, { success: 1, total_inventory_count: 0 })),
    inventoryWithoutTotal: async () => inventory(await steamSays(200, { success: 1 })),
    inventoryPrivate: async () => inventory(await steamSays(403, 'null')),
    inventoryNone: async () => inventory(await steamSays(401, 'null')),
    inventoryBlocked: async () => inventory(await steamSays(429, 'x')),
    inventorySteamError: async () => inventory(await steamSays(500, 'x')),
    reservationExpired: async () =>
      (await serve()).get(`/api/inventory/${SELLER}?reservationId=${RESERVATION}`),
    reservationMismatch: async () => {
      const s = await serve();
      return s.get(`/api/inventory/${BUYER}?reservationId=${await s.reserveId(inventoryOnly)}`);
    },
    tradeClean: async () => trade(await serve(), 2),
    tradeKnownClean: async () => {
      const s = await serve();
      await s.limitedCache.markClean(BUYER);
      return trade(s, 3);
    },
    tradeRestricted: async () => trade(await serve(() => profile(1)), 3),
    tradeJoined: async () => {
      const s = await serve();
      const first = await s.reserveId(samples(1));
      const second = await s.reserveId(samples(1));
      const release = s.holdQueue();
      const path = `/api/account-limited/${BUYER}`;
      const reading = s.get(`${path}?reservationId=${first}`);
      await s.arrived(path, 1);
      const joined = s.get(`${path}?reservationId=${second}`);
      await s.arrived(path, 2);
      await release();
      await reading;
      return joined;
    },
    tradeBlocked: async () => trade(await steamSays(429, 'x'), 3),
    tradeUnreadableAfterOne: async () => {
      let n = 0;
      return trade(
        await serve(() => (n++ === 0 ? profile(0) : { status: 200, body: '<html></html>' })),
        2,
      );
    },
    tradeReservationExpired: async () =>
      (await serve()).get(`/api/account-limited/${BUYER}?reservationId=${RESERVATION}`),
  };

  it('has an example for every case, and no other', () => {
    expect(Object.keys(contract).sort()).toEqual(Object.keys(produce).sort());
  });

  it.each(Object.keys(produce))(
    '%s',
    async (name) => {
      expect(await produce[name]()).toEqual(contract[name]);
    },
    15_000,
  );
});
