import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

vi.mock('../logger.js', () => {
  const none = () => {};
  return { logger: { info: none, warn: none, error: none, debug: none } };
});

import type { Logger } from '../logger.js';
import { CommunityReadQueue, type ReservationResult } from '../queue/CommunityReadQueue.js';
import type { MarketQueueClass } from '../queue/SteamQueueClass.js';
import { HttpInventoryFetcher } from '../trade/HttpInventoryFetcher.js';
import type { InventoryReadResult } from '../trade/InventoryService.js';
import { MarketInventoryService } from '../trade/MarketInventoryService.js';
import {
  createMarketSession,
  MARKET_ACCOUNT_GAP_MS,
  MARKET_LOGIN_TIMEOUT_MS,
  MarketReadAccount,
} from './MarketReadAccount.js';
import { MARKET_ACCOUNT_REQUEST_ALLOWLIST, PlatformHttpClient } from './PlatformHttpClient.js';

/**
 * T187 — reservation, account and anonymous fallback wired together on a fake
 * clock against a scripted Steam. Nothing here reaches the network.
 */
const ACCOUNT = '76561198000000099';
const SELLERS = Array.from({ length: 9 }, (_, i) => `7656119800000001${i}`);
const [SELLER] = SELLERS;
const BUYER = '76561198000000002';

type Answer =
  | { status: number; body?: unknown; type?: string; headers?: Record<string, string> }
  | 'hang'
  | 'network';
interface Call {
  via: 'account' | 'anonymous';
  method: string;
  path: string;
  at: number;
}

const page = (index = 0, pages = 1, total = pages): Answer => ({
  status: 200,
  body: {
    success: 1,
    total_inventory_count: total,
    assets: [{ assetid: `A${index}`, classid: 'C1', instanceid: '0' }],
    descriptions: [{ classid: 'C1', instanceid: '0', name: 'AK-47', tradable: 1 }],
    ...(index + 1 < pages ? { more_items: 1, last_assetid: `A${index}` } : {}),
  },
});
const pageOf = (url: URL) => {
  const start = url.searchParams.get('start_assetid');
  return start === null ? 0 : Number(start.slice(1)) + 1;
};

function setup(options: { account?: boolean; login?: () => Promise<string[]> } = {}) {
  const steam = {
    account: (_url: URL): Answer => page(),
    anonymous: (_url: URL): Answer => page(),
    /** Time Steam takes for one answer. */
    latencyMs: 0,
  };
  const calls: Call[] = [];
  const fetchImpl = (async (input: string, init: RequestInit = {}) => {
    const url = new URL(input);
    const via = new Headers(init.headers).has('cookie') ? 'account' : 'anonymous';
    calls.push({ via, method: init.method ?? 'GET', path: url.pathname, at: Date.now() });
    const answer = steam[via](url);
    if (answer === 'network') throw new TypeError('fetch failed');
    if (answer === 'hang') {
      return new Promise((_, reject) => {
        init.signal?.addEventListener('abort', () => reject(new Error('aborted')));
      });
    }
    if (steam.latencyMs > 0) await new Promise((r) => setTimeout(r, steam.latencyMs));
    const { body = null, status, type = 'application/json' } = answer;
    return new Response(typeof body === 'string' ? body : JSON.stringify(body), {
      status,
      headers: { 'content-type': type, ...answer.headers },
    });
  }) as unknown as typeof fetch;

  const lines: string[] = [];
  const record = (...args: unknown[]) => void lines.push(JSON.stringify(args));
  const log = { info: record, warn: record, error: record, debug: record } as unknown as Logger;
  const login = vi.fn(
    options.login ??
      (async () => ['steamLoginSecure=secret; Domain=steamcommunity.com', 'sessionid=abc123']),
  );
  const session = createMarketSession({
    refreshToken: 'token',
    refreshTokenExpiresAt: new Date(Date.now() + 86_400_000),
    cookieSource: login,
    log,
  });
  const outcomes: string[] = [];
  const account = new MarketReadAccount({
    session,
    http: new PlatformHttpClient({ fetchImpl, allowlist: MARKET_ACCOUNT_REQUEST_ALLOWLIST }),
    ownSteamId: ACCOUNT,
    onOutcome: (_class, result) => void outcomes.push(result),
    log,
  });
  const used = options.account === false ? undefined : account;
  const queue = new CommunityReadQueue({ requestsPerMinute: 10, inventoryAccount: used });
  const service = new MarketInventoryService({
    fetcher: new HttpInventoryFetcher({ fetchImpl }),
    account: used,
    log,
  });
  session.start();

  const reserve = (
    steamId: string,
    queueClass: MarketQueueClass = 'MARKET_BUY',
    tradeSamples = 0,
  ): ReservationResult =>
    queue.reserve({
      queueClass,
      inventory: steamId,
      tradeCheck: BUYER,
      tradeSamples,
      marketLimitPerMinute: 4,
    });
  const readReserved = (
    reservation: ReservationResult,
    steamId: string,
    signal?: AbortSignal,
  ): Promise<InventoryReadResult> => {
    if (reservation.status !== 'GRANTED') throw new Error(reservation.status);
    const claim = queue.claim(reservation.reservationId, 'inventory', steamId);
    if (claim.status !== 'OK') throw new Error(claim.status);
    return service.read(steamId, claim.read, signal);
  };
  const read = async (steamId: string, queueClass?: MarketQueueClass) => {
    const pending = readReserved(reserve(steamId, queueClass), steamId);
    await vi.advanceTimersByTimeAsync(20_000);
    return pending;
  };
  return {
    steam,
    calls,
    lines,
    login,
    session,
    outcomes,
    account,
    queue,
    reserve,
    readReserved,
    read,
    via: () => calls.map((c) => c.via),
  };
}

beforeEach(() => {
  vi.useFakeTimers({ now: new Date('2026-12-28T00:00:00Z') });
});
afterEach(() => {
  vi.useRealTimers();
});
const settle = () => vi.advanceTimersByTimeAsync(0);

describe('which reads go to the marketplace account', () => {
  it.each(['MARKET_BUY', 'MARKET_APPROVE', 'MARKET_PUBLISH', 'MARKET_BACKGROUND'] as const)(
    '%s: read with the account; no anonymous place is used',
    async (queueClass) => {
      const t = setup();
      await settle();
      const result = await t.read(SELLER, queueClass);
      expect(result.visibility).toBe('PUBLIC');
      expect(t.via()).toEqual(['account']);
      expect(t.queue.requestsInLastMinute()).toBe(0);
    },
  );

  it('MARKET_VERIFY (delivery, settlement) never does', async () => {
    const t = setup();
    await settle();
    await t.read(SELLER, 'MARKET_VERIFY');
    expect(t.via()).toEqual(['anonymous']);
    expect(t.account.tryHold(SELLER, 'MARKET_VERIFY', Date.now() + 20_000).status).toBe(
      'UNAVAILABLE',
    );
  });

  it('P2P reads stay anonymous', async () => {
    const t = setup();
    await settle();
    const held = t.reserve(SELLER);
    expect(held.status).toBe('GRANTED');
    await t.queue.enqueue(async () => 'p2p');
    expect(t.calls).toEqual([]);
    expect(t.queue.requestsInLastMinute()).toBe(1);
  });

  it('the trade check keeps its anonymous places; with the inventory off them three samples fit', async () => {
    const t = setup();
    await settle();
    const result = t.reserve(SELLER, 'MARKET_BUY', 3);
    expect(result).toMatchObject({ granted: { inventory: true, tradeSamples: 3 } });
    if (result.status !== 'GRANTED') throw new Error();
    const claim = t.queue.claim(result.reservationId, 'tradeCheck', BUYER);
    if (claim.status !== 'OK') throw new Error();
    expect(claim.read.account).toBeUndefined();
    // The same request without the account: the inventory finds no place (08 §11.2).
    const plain = setup({ account: false });
    expect(plain.reserve(SELLER, 'MARKET_BUY', 3)).toMatchObject({
      granted: { inventory: false, tradeSamples: 3 },
    });
  });

  it('a purchase that is missing samples does not take the account', async () => {
    const t = setup();
    await settle();
    t.reserve(SELLERS[1], 'MARKET_BUY', 2);
    expect(t.reserve(SELLER, 'MARKET_BUY', 3)).toMatchObject({
      granted: { inventory: false, tradeSamples: 1 },
    });
    expect(t.reserve(SELLER, 'MARKET_BUY', 3).status).toBe('BUSY');
  });

  it("the account's own inventory is read anonymously", async () => {
    const t = setup();
    await settle();
    await t.read(ACCOUNT);
    expect(t.via()).toEqual(['anonymous']);
  });

  it('background keeps its 12 reads per hour', async () => {
    const t = setup();
    await settle();
    for (let i = 0; i < 12; i++) {
      await t.read(SELLER, 'MARKET_BACKGROUND');
      await vi.advanceTimersByTimeAsync(60_000);
    }
    expect(t.reserve(SELLER, 'MARKET_BACKGROUND').status).toBe('BUSY');
    expect(t.reserve(SELLER, 'MARKET_BUY').status).toBe('GRANTED');
  });

  it('two purchases wait at most; the third place is the approval, then the anonymous way', async () => {
    const t = setup();
    await settle();
    const expiresAt = Date.now() + 20_000;
    expect(t.account.tryHold(SELLERS[1], 'MARKET_BUY', expiresAt).status).toBe('HELD');
    expect(t.account.tryHold(SELLERS[2], 'MARKET_BACKGROUND', expiresAt).status).toBe('FULL');
    expect(t.account.tryHold(SELLERS[2], 'MARKET_PUBLISH', expiresAt).status).toBe('HELD');
    expect(t.account.tryHold(SELLERS[3], 'MARKET_BUY', expiresAt).status).toBe('FULL');
    expect(t.account.tryHold(SELLERS[4], 'MARKET_APPROVE', expiresAt).status).toBe('HELD');
    await t.read(SELLERS[5]);
    expect(t.via()).toEqual(['anonymous']);
    // Unused promises end with their reservation.
    expect(t.account.tryHold(SELLERS[3], 'MARKET_BUY', Date.now() + 20_000).status).toBe('HELD');
  });

  it('an anonymous block window does not stop account reads', async () => {
    const t = setup();
    await settle();
    t.steam.anonymous = () => ({ status: 429 });
    await t.read(ACCOUNT);
    expect(t.queue.blockRemainingSeconds()).toBeGreaterThan(0);
    expect((await t.read(SELLER)).visibility).toBe('PUBLIC');
    expect(t.reserve(SELLER, 'MARKET_BUY', 1).status).toBe('RATE_LIMITED');
  });

  it('two reads of one seller share one request and give both places back', async () => {
    const t = setup();
    await settle();
    t.steam.latencyMs = 500;
    const both = [t.reserve(SELLER), t.reserve(SELLER)].map((r) => t.readReserved(r, SELLER));
    await vi.advanceTimersByTimeAsync(1_000);
    expect((await Promise.all(both)).map((r) => r.visibility)).toEqual(['PUBLIC', 'PUBLIC']);
    expect(t.calls).toHaveLength(1);
    expect(t.account.tryHold(SELLER, 'MARKET_BACKGROUND', Date.now() + 20_000).status).toBe('HELD');
  });
});

describe('3 seconds between reads, and the 500', () => {
  it('requests start at least 3 s after the previous answer, pages included', async () => {
    const t = setup();
    await settle();
    t.steam.latencyMs = 700;
    t.steam.account = (url) => page(pageOf(url), 2);
    const both = [SELLERS[0], SELLERS[1]].map((s) => t.readReserved(t.reserve(s), s));
    await vi.advanceTimersByTimeAsync(20_000);
    await Promise.all(both);
    const at = t.calls.filter((c) => c.via === 'account').map((c) => c.at);
    expect(at).toHaveLength(4);
    for (let i = 1; i < at.length; i++) {
      expect(at[i] - (at[i - 1] + 700)).toBeGreaterThanOrEqual(MARKET_ACCOUNT_GAP_MS);
    }
  });

  it('a 500 is repeated once, 3 s later, and is no result of its own', async () => {
    const t = setup();
    await settle();
    let answers = 0;
    t.steam.account = () => (answers++ === 0 ? { status: 500 } : page());
    expect((await t.read(SELLER)).visibility).toBe('PUBLIC');
    expect(t.via()).toEqual(['account', 'account']);
    expect(t.calls[1].at - t.calls[0].at).toBeGreaterThanOrEqual(MARKET_ACCOUNT_GAP_MS);
  });

  it('a second 500 is not repeated: the anonymous read answers, or the inventory is unreadable', async () => {
    const t = setup();
    await settle();
    t.steam.account = () => ({ status: 500 });
    expect((await t.read(SELLER)).visibility).toBe('PUBLIC');
    expect(t.via()).toEqual(['account', 'account', 'anonymous']);
    t.steam.anonymous = () => ({ status: 500 });
    expect(await t.read(SELLER)).toMatchObject({
      visibility: 'UNAVAILABLE',
      error: { code: 'STEAM_UNAVAILABLE' },
    });
  });
});

describe('falling back to the anonymous read', () => {
  it('blocked (429): not repeated, this read and the next ones go anonymously, then it returns', async () => {
    const t = setup();
    await settle();
    t.steam.account = () => ({ status: 429 });
    expect((await t.read(SELLER)).visibility).toBe('PUBLIC');
    expect(t.via()).toEqual(['account', 'anonymous']);
    // A 429 of the account is not the anonymous queue's block.
    expect(t.queue.blockRemainingSeconds()).toBe(0);
    await t.read(SELLERS[1]);
    expect(t.via()).toEqual(['account', 'anonymous', 'anonymous']);
    t.steam.account = () => page();
    await vi.advanceTimersByTimeAsync(60_000);
    await t.read(SELLERS[2]);
    expect(t.via().at(-1)).toBe('account');
  });

  it('closed account (login refused): every read is anonymous', async () => {
    const t = setup({ login: () => Promise.reject(new Error('AccessDenied')) });
    await settle();
    expect((await t.read(SELLER)).visibility).toBe('PUBLIC');
    expect(t.via()).toEqual(['anonymous']);
    // Not chosen at all, so its place counts against the anonymous limits from the start.
    expect(t.outcomes).toEqual([]);
  });

  it.each([
    ['login redirect', { status: 302, headers: { location: 'https://steamcommunity.com/login' } }],
    ['HTML', { status: 200, body: '<html>Sign In</html>', type: 'text/html' }],
    ['401 with an error', { status: 401, body: { success: false } }],
  ])('lost session (%s): one refresh, one repeat, then anonymous', async (_label, answer) => {
    const t = setup();
    await settle();
    t.steam.account = () => answer as Answer;
    expect((await t.read(SELLER)).visibility).toBe('PUBLIC');
    expect(t.via()).toEqual(['account', 'account', 'anonymous']);
    expect(t.login).toHaveBeenCalledTimes(2);
    expect(t.outcomes).toEqual(['session_down']);
  });

  it('a session that Steam keeps refusing goes down and comes back with an accepted page', async () => {
    const t = setup();
    await settle();
    t.steam.account = () => ({ status: 302 });
    for (let i = 0; i < 3; i++) {
      await t.read(SELLER);
      await vi.advanceTimersByTimeAsync(5 * 60_000);
    }
    expect(t.session.state).toBe('down');
    t.steam.account = () => page();
    await vi.advanceTimersByTimeAsync(30 * 60_000);
    await t.read(SELLER);
    expect(t.session.state).toBe('up');
  });

  it.each([
    [403, 'PRIVATE'],
    [401, 'NO_INVENTORY'],
  ])('%i "null" is not trusted: the anonymous read decides', async (status, visibility) => {
    const t = setup();
    await settle();
    t.steam.account = () => ({ status });
    expect((await t.read(SELLER)).visibility).toBe('PUBLIC');
    t.steam.anonymous = () => ({ status });
    expect((await t.read(SELLER)).visibility).toBe(visibility);
  });

  it('refusals nobody confirms pause the account; confirmed ones do not', async () => {
    const t = setup();
    await settle();
    t.steam.account = () => ({ status: 403 });
    t.steam.anonymous = () => ({ status: 403 });
    for (let i = 0; i < 4; i++) await t.read(SELLER);
    expect(t.account.cooldownRemainingSeconds()).toBe(0);
    t.steam.anonymous = () => page();
    await vi.advanceTimersByTimeAsync(60_000);
    for (let i = 0; i < 3; i++) await t.read(SELLER);
    expect(t.account.cooldownRemainingSeconds()).toBeGreaterThan(0);
  });

  it('lists shorter than their total pause the account only when the anonymous one is whole', async () => {
    const t = setup();
    await settle();
    t.steam.account = () => page(0, 1, 5);
    t.steam.anonymous = () => page(0, 1, 5);
    for (let i = 0; i < 4; i++) expect((await t.read(SELLER)).visibility).toBe('UNAVAILABLE');
    expect(t.account.cooldownRemainingSeconds()).toBe(0);
    t.steam.anonymous = () => page();
    await vi.advanceTimersByTimeAsync(60_000);
    for (let i = 0; i < 3; i++) expect((await t.read(SELLER)).visibility).toBe('PUBLIC');
    expect(t.account.cooldownRemainingSeconds()).toBeGreaterThan(0);
  });

  describe('an account list with one item on two pages', () => {
    /** `A0…A9`, then `A9…A18`: 20 rows, 19 items. */
    const repeating =
      (total: number) =>
      (url: URL): Answer => {
        const second = url.searchParams.has('start_assetid');
        return {
          status: 200,
          body: {
            success: 1,
            total_inventory_count: total,
            assets: Array.from({ length: 10 }, (_, i) => ({
              assetid: `A${(second ? 9 : 0) + i}`,
              classid: 'C1',
            })),
            descriptions: [{ classid: 'C1', instanceid: '0', name: 'AK-47', tradable: 1 }],
            ...(second ? {} : { more_items: 1, last_assetid: 'A9' }),
          },
        };
      };

    it.each([19, 20])('is not taken as whole (total %i): the anonymous list is used', async (n) => {
      const t = setup();
      await settle();
      t.steam.account = repeating(n);
      t.steam.anonymous = () => page();
      expect(await t.read(SELLER)).toMatchObject({ inventory: { totalCount: 1, complete: true } });
      expect(t.outcomes).toEqual(['incomplete']);
    });

    it.each([19, 20])('the anonymous list repeats too (total %i): not blamed', async (n) => {
      const t = setup();
      await settle();
      t.steam.account = repeating(n);
      t.steam.anonymous = repeating(n);
      for (let i = 0; i < 4; i++) {
        expect((await t.read(SELLER)).visibility).toBe(n === 20 ? 'PUBLIC' : 'UNAVAILABLE');
      }
      expect(t.account.cooldownRemainingSeconds()).toBe(0);
    });
  });

  describe('an inventory whose list always ends slightly short (267 of 269)', () => {
    const list = (sent: number, total: number): Answer => ({
      status: 200,
      body: {
        success: 1,
        total_inventory_count: total,
        assets: Array.from({ length: sent }, (_, i) => ({ assetid: `A${i}`, classid: 'C1' })),
        descriptions: [{ classid: 'C1', instanceid: '0', name: 'AK-47', tradable: 1 }],
      },
    });

    it('both ways say the same: not complete, and the account is not blamed', async () => {
      const t = setup();
      await settle();
      t.steam.account = () => list(267, 269);
      t.steam.anonymous = () => list(267, 269);
      for (let i = 0; i < 4; i++) {
        const read = await t.read(SELLER);
        expect(read).toMatchObject({
          visibility: 'PUBLIC',
          inventory: { totalCount: 269, complete: false },
        });
      }
      expect(t.account.cooldownRemainingSeconds()).toBe(0);
    });

    it('the anonymous list is whole: that one is used', async () => {
      const t = setup();
      await settle();
      t.steam.account = () => list(267, 269);
      t.steam.anonymous = () => list(269, 269);
      expect(await t.read(SELLER)).toMatchObject({
        inventory: { totalCount: 269, complete: true },
      });
    });

    it.each([
      ['blocked', { status: 429 }],
      ['down', { status: 500 }],
      ['far too short', list(100, 269)],
    ] as [string, Answer][])(
      "the anonymous way is %s: the account's list is used and the account is not blamed",
      async (_label, answer) => {
        const t = setup();
        await settle();
        t.steam.account = () => list(267, 269);
        t.steam.anonymous = () => answer;
        for (let i = 0; i < 3; i++) {
          expect(await t.read(SELLER)).toMatchObject({
            visibility: 'PUBLIC',
            inventory: { totalCount: 269, complete: false },
          });
          await vi.advanceTimersByTimeAsync(600_000);
        }
        expect(t.account.cooldownRemainingSeconds()).toBe(0);
      },
    );
  });

  it.each([
    ['network error', 'network'],
    ['a short list', page(0, 1, 5)],
    ['a body that is not an inventory', { status: 200, body: { success: false } }],
    ['no answer', 'hang'],
  ] as [string, Answer][])('%s: anonymous within the same 20 seconds', async (_label, answer) => {
    const t = setup();
    await settle();
    t.steam.account = () => answer;
    const started = Date.now();
    expect((await t.read(SELLER)).visibility).toBe('PUBLIC');
    expect(t.via()).toEqual(['account', 'anonymous']);
    expect(t.calls[1].at - started).toBeLessThanOrEqual(14_000);
  });

  it('a repeat that is still running is cut off 6 s before the reservation ends', async () => {
    const t = setup();
    await settle();
    t.steam.account = () => ({ status: 500 });
    t.steam.latencyMs = 9_000;
    const started = Date.now();
    const pending = t.readReserved(t.reserve(SELLER), SELLER);
    await vi.advanceTimersByTimeAsync(12_500);
    expect(t.via()).toEqual(['account', 'account']);
    t.steam.latencyMs = 0;
    await vi.advanceTimersByTimeAsync(7_500);
    expect((await pending).visibility).toBe('PUBLIC');
    expect(t.via()).toEqual(['account', 'account', 'anonymous']);
    expect(t.calls[2].at - started).toBe(14_000);
  });

  it('the way back obeys the marketplace limit: other reservations hold every place', async () => {
    const t = setup();
    await settle();
    t.steam.account = () => ({ status: 403 });
    // Three trade samples: the approval's place is all that is left of the 4.
    expect(t.reserve(SELLERS[1], 'MARKET_BUY', 3)).toMatchObject({
      granted: { inventory: true, tradeSamples: 3 },
    });
    expect(await t.read(SELLER)).toMatchObject({ error: { code: 'STEAM_UNAVAILABLE' } });
    expect(t.via()).toEqual(['account']);
  });

  it('three failed reads in a row pause the account', async () => {
    const t = setup();
    await settle();
    t.steam.account = () => 'network';
    for (let i = 0; i < 3; i++) await t.read(SELLER);
    expect(t.account.cooldownRemainingSeconds()).toBeGreaterThan(0);
  });

  it('an inventory of more than 3 pages goes to the anonymous read after the first', async () => {
    const t = setup();
    await settle();
    t.steam.account = () => page(0, 4, 3_001);
    t.steam.anonymous = (url) => page(pageOf(url), 4);
    expect((await t.read(SELLER)).visibility).toBe('PUBLIC');
    expect(t.via()).toEqual(['account', ...Array(4).fill('anonymous')]);
  });

  it('no anonymous place left: unreadable; in a block window: STEAM_RATE_LIMITED', async () => {
    const t = setup();
    await settle();
    t.steam.account = () => ({ status: 500 });
    const reservation = t.reserve(SELLER);
    for (let i = 0; i < 10; i++) void t.queue.enqueue(async () => 'p2p');
    const busy = t.readReserved(reservation, SELLER);
    await vi.advanceTimersByTimeAsync(20_000);
    expect(await busy).toMatchObject({ error: { code: 'STEAM_UNAVAILABLE' } });
    expect(t.via()).toEqual(['account', 'account']);

    const u = setup();
    await settle();
    u.steam.anonymous = () => ({ status: 429 });
    await u.read(ACCOUNT);
    u.steam.account = () => ({ status: 500 });
    expect(await u.read(SELLER)).toMatchObject({ error: { code: 'STEAM_RATE_LIMITED' } });
  });

  it('the caller hanging up ends the read without an anonymous one', async () => {
    const t = setup();
    await settle();
    t.steam.account = () => 'hang';
    const caller = new AbortController();
    const pending = t.readReserved(t.reserve(SELLER), SELLER, caller.signal);
    await vi.advanceTimersByTimeAsync(1_000);
    caller.abort();
    await vi.advanceTimersByTimeAsync(20_000);
    expect((await pending).visibility).toBe('UNAVAILABLE');
    expect(t.via()).toEqual(['account']);
    expect(t.outcomes).toEqual(['abandoned']);
  });
});

/** The first login answers at once, every later one after `ms` (null: never). */
const slowRelogin = (ms: number | null) => {
  let logins = 0;
  return (): Promise<string[]> => {
    const cookies = [`steamLoginSecure=login${++logins}; Domain=steamcommunity.com`];
    if (logins === 1) return Promise.resolve(cookies);
    return new Promise((resolve) => {
      if (ms !== null) setTimeout(() => resolve(cookies), ms);
    });
  };
};

describe('lost session while Steam answers the new login late or never', () => {
  it.each([[15_000], [25_000], [null]])(
    'login takes %s ms: the anonymous read still answers within the 20 seconds',
    async (loginMs) => {
      const t = setup({ login: slowRelogin(loginMs) });
      await settle();
      t.steam.account = () => ({ status: 302 });
      const started = Date.now();
      let result: InventoryReadResult | undefined;
      void t.readReserved(t.reserve(SELLER), SELLER).then((r) => (result = r));
      await vi.advanceTimersByTimeAsync(20_000);
      expect(result?.visibility).toBe('PUBLIC');
      expect(t.via()).toEqual(['account', 'anonymous']);
      expect(t.calls[1].at - started).toBeLessThanOrEqual(14_000);
      expect(t.outcomes).toEqual(['session_down']);
    },
  );

  it('a login that never answers: 20 approvals in an hour are all read', async () => {
    const t = setup({ login: slowRelogin(null) });
    await settle();
    t.steam.account = () => ({ status: 302 });
    let read = 0;
    for (let i = 0; i < 20; i++) {
      const reservation = t.reserve(SELLER, 'MARKET_APPROVE');
      void t.readReserved(reservation, SELLER).then((r) => {
        if (r.visibility === 'PUBLIC') read += 1;
      });
      await vi.advanceTimersByTimeAsync(3 * 60_000);
    }
    expect(read).toBe(20);
    // The gauge shows it (index.ts: session_up = state 'up').
    expect(t.session.state).not.toBe('up');
  });
});

describe('the login itself', () => {
  it('while one is under way no read is given to the account', async () => {
    const t = setup({ login: slowRelogin(null) });
    await settle();
    t.steam.account = () => ({ status: 302 });
    void t.readReserved(t.reserve(SELLER), SELLER);
    await vi.advanceTimersByTimeAsync(1_000);
    expect(t.account.tryHold(SELLERS[1], 'MARKET_BUY', Date.now() + 20_000).status).toBe(
      'UNAVAILABLE',
    );
    // The next purchase does not wait at all.
    let second: InventoryReadResult | undefined;
    void t.readReserved(t.reserve(SELLERS[1]), SELLERS[1]).then((r) => (second = r));
    await settle();
    expect(second?.visibility).toBe('PUBLIC');
    expect(t.via()).toEqual(['account', 'anonymous']);
  });

  it('past its limit it has failed: session not up, retried a minute later, late cookies unused', async () => {
    const answers: ((cookies: string[]) => void)[] = [];
    const t = setup({ login: () => new Promise((resolve) => answers.push(resolve)) });
    const cookies = (name: string) => [`steamLoginSecure=${name}; Domain=steamcommunity.com`];
    answers[0](cookies('first'));
    await settle();
    void t.session.refreshAfterRejection();
    await vi.advanceTimersByTimeAsync(MARKET_LOGIN_TIMEOUT_MS - 1);
    expect(t.session.state).toBe('up');
    await vi.advanceTimersByTimeAsync(1);
    expect(t.session.state).toBe('connecting');
    expect(t.session.cookies()).toBeNull();

    await vi.advanceTimersByTimeAsync(60_000);
    expect(t.login).toHaveBeenCalledTimes(3);
    answers[1](cookies('late'));
    await settle();
    expect(t.session.state).toBe('connecting');
    expect(t.session.refreshing).toBe(true);
    answers[2](cookies('third'));
    await settle();
    expect(t.session.state).toBe('up');
    expect(t.session.cookies()?.steamLoginSecure).toBe('third');
  });

  it('the caller hanging up during it ends the read at once', async () => {
    const t = setup({ login: slowRelogin(null) });
    await settle();
    t.steam.account = () => ({ status: 302 });
    const reservation = t.reserve(SELLER);
    if (reservation.status !== 'GRANTED') throw new Error();
    const caller = new AbortController();
    const ended = t.account.read(SELLER, 'MARKET_BUY', Date.now() + 14_000, caller.signal);
    await vi.advanceTimersByTimeAsync(1_000);
    caller.abort();
    await settle();
    expect(await ended).toEqual({ ok: false, reason: 'abandoned' });
  });
});

describe('an account answer without items is not trusted', () => {
  const EMPTY: [string, Answer][] = [
    ['0 items', { status: 200, body: { success: 1, total_inventory_count: 0 } }],
    ['neither items nor a total', { status: 200, body: { success: 1 } }],
    [
      'items without a total',
      {
        status: 200,
        body: {
          success: 1,
          assets: [{ assetid: 'A', classid: 'C1', instanceid: '0' }],
          descriptions: [{ classid: 'C1', instanceid: '0' }],
        },
      },
    ],
  ];

  it.each(EMPTY)('%s: the anonymous read decides', async (_label, answer) => {
    const t = setup();
    await settle();
    t.steam.account = () => answer;
    t.steam.anonymous = () => page(0, 1, 1);
    const result = await t.read(SELLER);
    expect(t.via()).toEqual(['account', 'anonymous']);
    expect(result).toMatchObject({ visibility: 'PUBLIC', inventory: { totalCount: 1 } });
    expect(t.outcomes).toEqual(['empty']);
  });

  it('no total from either: unreadable (T186), and the account is not blamed', async () => {
    const t = setup();
    await settle();
    t.steam.account = () => EMPTY[1][1];
    t.steam.anonymous = () => EMPTY[1][1];
    for (let i = 0; i < 4; i++) {
      expect(await t.read(SELLER)).toMatchObject({ visibility: 'UNAVAILABLE' });
    }
    expect(t.account.cooldownRemainingSeconds()).toBe(0);
  });

  it('three that the anonymous read contradicts pause the account; confirmed ones do not', async () => {
    const t = setup();
    await settle();
    t.steam.account = () => EMPTY[0][1];
    t.steam.anonymous = () => EMPTY[0][1];
    for (let i = 0; i < 4; i++) {
      expect(await t.read(SELLER)).toMatchObject({ inventory: { totalCount: 0 } });
    }
    expect(t.account.cooldownRemainingSeconds()).toBe(0);
    t.steam.anonymous = () => page();
    await vi.advanceTimersByTimeAsync(60_000);
    for (let i = 0; i < 3; i++) await t.read(SELLER);
    expect(t.account.cooldownRemainingSeconds()).toBeGreaterThan(0);
  });
});

describe('what counts against the hourly background limit', () => {
  it('a reservation nobody uses gives its place back when it ends', async () => {
    const t = setup();
    await settle();
    for (let i = 0; i < 20; i++) {
      expect(t.reserve(SELLER, 'MARKET_BACKGROUND').status).toBe('GRANTED');
      await vi.advanceTimersByTimeAsync(3 * 60_000);
    }
  });

  it('it does count until then, and BUSY names that moment', async () => {
    const t = setup();
    await settle();
    for (let i = 0; i < 11; i++) {
      await t.read(SELLER, 'MARKET_BACKGROUND');
      await vi.advanceTimersByTimeAsync(60_000);
    }
    expect(t.reserve(SELLER, 'MARKET_BACKGROUND').status).toBe('GRANTED');
    expect(t.reserve(SELLER, 'MARKET_BACKGROUND')).toEqual({
      status: 'BUSY',
      retryAfterSeconds: 20,
    });
  });

  it('a read repeated anonymously counts once: 12 an hour, not 6, and not more', async () => {
    const t = setup();
    await settle();
    t.steam.account = () => ({ status: 403 });
    t.steam.anonymous = () => ({ status: 403 });
    for (let i = 0; i < 12; i++) {
      expect((await t.read(SELLER, 'MARKET_BACKGROUND')).visibility).toBe('PRIVATE');
      await vi.advanceTimersByTimeAsync(60_000);
    }
    expect(t.via().filter((v) => v === 'anonymous')).toHaveLength(12);
    expect(t.reserve(SELLER, 'MARKET_BACKGROUND').status).toBe('BUSY');
  });

  it('a read that joined another one gives its place back', async () => {
    const t = setup();
    await settle();
    t.steam.latencyMs = 500;
    for (let i = 0; i < 11; i++) {
      const background = t.reserve(SELLER, 'MARKET_BACKGROUND');
      const own = t.readReserved(t.reserve(SELLER), SELLER);
      const joined = t.readReserved(background, SELLER);
      await vi.advanceTimersByTimeAsync(60_000);
      await Promise.all([own, joined]);
    }
    for (let i = 0; i < 12; i++) {
      await t.read(SELLER, 'MARKET_BACKGROUND');
      await vi.advanceTimersByTimeAsync(20_000);
    }
    expect(t.reserve(SELLER, 'MARKET_BACKGROUND').status).toBe('BUSY');
  });

  it('a read that joined another one and hung up gives its place back at once', async () => {
    const t = setup();
    await settle();
    t.steam.latencyMs = 5_000;
    for (let i = 0; i < 12; i++) {
      const background = t.reserve(SELLER, 'MARKET_BACKGROUND');
      const own = t.readReserved(t.reserve(SELLER), SELLER);
      const caller = new AbortController();
      const joined = t.readReserved(background, SELLER, caller.signal);
      await vi.advanceTimersByTimeAsync(1_000);
      const probe = () => t.account.tryHold(SELLERS[1], 'MARKET_BUY', Date.now() + 1).status;
      expect(probe()).toBe('FULL');
      caller.abort();
      expect((await joined).visibility).toBe('UNAVAILABLE');
      expect(probe()).toBe('HELD');
      await vi.advanceTimersByTimeAsync(19_000);
      expect((await own).visibility).toBe('PUBLIC');
    }
    expect(t.calls).toHaveLength(12);
    for (let i = 0; i < 12; i++) {
      expect((await t.read(SELLER, 'MARKET_BACKGROUND')).visibility).toBe('PUBLIC');
    }
    expect(t.reserve(SELLER, 'MARKET_BACKGROUND').status).toBe('BUSY');
  });
});

it('the anonymous place taken on the way back is held while it waits for its slot', async () => {
  const t = setup();
  await settle();
  t.steam.account = () => ({ status: 403 });
  const reservation = t.reserve(SELLER);
  // A running P2P read keeps the queue busy; none is waiting.
  void t.queue.enqueue(() => new Promise((resolve) => setTimeout(resolve, 5_000)));
  const pending = t.readReserved(reservation, SELLER);
  await vi.advanceTimersByTimeAsync(1_000);
  expect(t.via()).toEqual(['account']);
  // 4 a minute, one of them the approval's, one held by the read above.
  expect(t.reserve(SELLERS[1], 'MARKET_BUY', 3)).toMatchObject({ granted: { tradeSamples: 2 } });
  await vi.advanceTimersByTimeAsync(10_000);
  expect((await pending).visibility).toBe('PUBLIC');
});

describe('secrecy and read-only', () => {
  it('no log line names the account, the seller or the cookies', async () => {
    const t = setup();
    await settle();
    await t.read(SELLER);
    t.steam.account = () => ({ status: 302 });
    await t.read(SELLER);
    t.steam.account = () => 'network';
    await t.read(SELLER);
    await t.read(ACCOUNT);
    expect(t.lines.length).toBeGreaterThan(3);
    for (const secret of [ACCOUNT, SELLER, 'steamLoginSecure', 'abc123']) {
      expect(t.lines.join('\n')).not.toContain(secret);
    }
  });

  it.each([
    ['POST', 'https://steamcommunity.com/tradeoffer/new/send'],
    ['GET', 'https://steamcommunity.com/tradeoffer/new/'],
    ['POST', 'https://steamcommunity.com/tradeoffer/1/accept'],
    [
      'GET',
      `https://steamcommunity.com/tradeoffer/new/partnerinventory/?partner=${SELLER}&token=a`,
    ],
    ['POST', `https://steamcommunity.com/inventory/${SELLER}/730/2`],
    ['GET', `https://steamcommunity.com/inventory/${SELLER}/753/6`],
    ['GET', `https://steamcommunity.com/inventory/${SELLER}/730/2/x`],
    ['GET', `https://evil.example/inventory/${SELLER}/730/2`],
  ])('its client refuses %s %s before sending', async (method, url) => {
    const fetchImpl = vi.fn();
    const client = new PlatformHttpClient({
      fetchImpl,
      allowlist: MARKET_ACCOUNT_REQUEST_ALLOWLIST,
    });
    const cookies = { sessionId: 'a', steamLoginSecure: 'b' };
    await expect(client.request(method, url, cookies)).rejects.toThrow(/allowlist/);
    expect(fetchImpl).not.toHaveBeenCalled();
  });

  it('every request it sends is a GET of a CS2 inventory with that profile as Referer', async () => {
    const fetchImpl = vi.fn(async (_url: string, _init?: RequestInit) => new Response('{}'));
    const client = new PlatformHttpClient({
      fetchImpl: fetchImpl as unknown as typeof fetch,
      allowlist: MARKET_ACCOUNT_REQUEST_ALLOWLIST,
    });
    await client.request('GET', `https://steamcommunity.com/inventory/${SELLER}/730/2?count=1000`, {
      sessionId: 'a',
      steamLoginSecure: 'b',
    });
    expect(fetchImpl.mock.calls[0][1]).toMatchObject({
      method: 'GET',
      redirect: 'manual',
      headers: {
        Referer: `https://steamcommunity.com/profiles/${SELLER}/inventory`,
        'Accept-Language': 'en-US',
      },
    });
  });
});
