import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { SteamRateLimitedError } from '../errors/SidecarError.js';
import {
  CommunityReadQueue,
  type CommunityReadQueueOptions,
  type ReservationRequest,
  type ReservedRead,
} from './CommunityReadQueue.js';
import type { MarketQueueClass } from './SteamQueueClass.js';

/**
 * T185 — 08 §11.2 / §11.3: who may read when, on a fake clock. No Steam.
 */
const SELLER = '76561198000000001';
const BUYER = '76561198000000002';

beforeEach(() => {
  vi.useFakeTimers();
  vi.setSystemTime(new Date('2026-12-28T00:00:00Z'));
});
afterEach(() => vi.useRealTimers());

const advance = (ms: number) => vi.advanceTimersByTimeAsync(ms);

function community(options: Partial<CommunityReadQueueOptions> = {}) {
  return new CommunityReadQueue({ requestsPerMinute: 10, ...options });
}

function ask(
  queue: CommunityReadQueue,
  queueClass: MarketQueueClass,
  request: Partial<ReservationRequest> = {},
) {
  return queue.reserve({
    queueClass,
    inventory: SELLER,
    tradeSamples: 0,
    marketLimitPerMinute: 4,
    ...request,
  });
}

function reservedRead(
  queue: CommunityReadQueue,
  queueClass: MarketQueueClass,
  request: Partial<ReservationRequest> = {},
): ReservedRead {
  const result = ask(queue, queueClass, request);
  if (result.status !== 'GRANTED') throw new Error(`not granted: ${JSON.stringify(result)}`);
  const claim = queue.claim(result.reservationId, 'inventory', request.inventory ?? SELLER);
  if (claim.status !== 'OK') throw new Error(claim.status);
  return claim.read;
}

/** Reserves one inventory request and makes it. */
async function readOnce(queue: CommunityReadQueue, queueClass: MarketQueueClass) {
  await reservedRead(queue, queueClass).run(async () => 'ok');
}

function hang(): { fn: () => Promise<string>; release: (value?: string) => void } {
  let release!: (value?: string) => void;
  const promise = new Promise<string>((resolve) => {
    release = (value = 'ok') => resolve(value);
  });
  return { fn: () => promise, release };
}

describe('reservations (08 §11.2)', () => {
  it('a new buyer: three samples fit, the inventory does not (the documented example)', () => {
    const q = community();
    const result = ask(q, 'MARKET_BUY', { tradeCheck: BUYER, tradeSamples: 3 });
    expect(result).toEqual({
      status: 'GRANTED',
      reservationId: expect.stringMatching(/^[0-9a-f-]{36}$/),
      granted: { inventory: false, tradeSamples: 3 },
      expiresInSeconds: 20,
    });
  });

  it('grants part of the samples when only part fits, the inventory last', async () => {
    const q = community();
    await readOnce(q, 'MARKET_BUY');
    expect(ask(q, 'MARKET_BUY', { tradeCheck: BUYER, tradeSamples: 3 })).toMatchObject({
      granted: { inventory: false, tradeSamples: 2 },
    });
    expect(ask(community(), 'MARKET_BUY', { tradeCheck: BUYER, tradeSamples: 2 })).toMatchObject({
      granted: { inventory: true, tradeSamples: 2 },
    });
  });

  it('one place is kept for approval: three buys fill the rest, approval still gets in', async () => {
    const q = community();
    for (let i = 0; i < 3; i++) await readOnce(q, 'MARKET_BUY');
    for (const other of [
      'MARKET_BUY',
      'MARKET_VERIFY',
      'MARKET_PUBLISH',
      'MARKET_BACKGROUND',
    ] as const) {
      expect(ask(q, other).status).toBe('BUSY');
    }
    expect(ask(q, 'MARKET_APPROVE').status).toBe('GRANTED');
    expect(ask(q, 'MARKET_APPROVE').status).toBe('BUSY');
  });

  it('approval may use all four places', async () => {
    const q = community();
    for (let i = 0; i < 4; i++) await readOnce(q, 'MARKET_APPROVE');
    expect(ask(q, 'MARKET_APPROVE').status).toBe('BUSY');
  });

  it.each(['MARKET_VERIFY', 'MARKET_PUBLISH', 'MARKET_BACKGROUND'] as const)(
    '%s takes the one shared place; buy then gets two',
    async (holder) => {
      const q = community();
      await readOnce(q, holder);
      for (const shared of ['MARKET_VERIFY', 'MARKET_PUBLISH', 'MARKET_BACKGROUND'] as const) {
        expect(ask(q, shared).status).toBe('BUSY');
      }
      expect(ask(q, 'MARKET_BUY', { tradeCheck: BUYER, tradeSamples: 3 })).toMatchObject({
        granted: { inventory: false, tradeSamples: 2 },
      });
    },
  );

  it('verify: at most 5 in 10 minutes; background: at most 12 in an hour', async () => {
    const verify = community();
    for (let i = 0; i < 5; i++) {
      await readOnce(verify, 'MARKET_VERIFY');
      await advance(60_000);
    }
    expect(ask(verify, 'MARKET_VERIFY')).toEqual({ status: 'BUSY', retryAfterSeconds: 300 });
    await advance(300_000);
    expect(ask(verify, 'MARKET_VERIFY').status).toBe('GRANTED');

    const background = community();
    for (let i = 0; i < 12; i++) {
      await readOnce(background, 'MARKET_BACKGROUND');
      await advance(60_000);
    }
    expect(ask(background, 'MARKET_BACKGROUND')).toEqual({
      status: 'BUSY',
      retryAfterSeconds: 48 * 60,
    });
    expect(ask(background, 'MARKET_PUBLISH').status).toBe('GRANTED');
  });

  it('a held place counts at once and comes back after 20 seconds unused', async () => {
    const q = community();
    expect(ask(q, 'MARKET_PUBLISH').status).toBe('GRANTED');
    expect(ask(q, 'MARKET_PUBLISH')).toEqual({ status: 'BUSY', retryAfterSeconds: 20 });
    await advance(19_999);
    expect(ask(q, 'MARKET_PUBLISH').status).toBe('BUSY');
    await advance(1);
    expect(ask(q, 'MARKET_PUBLISH').status).toBe('GRANTED');
  });

  it('nothing is granted while P2P uses the whole minute or waits; busy is counted', async () => {
    const onBusy = vi.fn();
    const q = community({ onBusy });
    for (let i = 0; i < 10; i++) await q.enqueue(async () => i);
    expect(ask(q, 'MARKET_APPROVE')).toEqual({ status: 'BUSY', retryAfterSeconds: 60 });
    expect(onBusy).toHaveBeenCalledWith('MARKET_APPROVE');

    const idle = community();
    const running = hang();
    void idle.enqueue(running.fn);
    void idle.enqueue(async () => 'waits');
    expect(ask(idle, 'MARKET_APPROVE').status).toBe('BUSY');
    running.release();
    await advance(0);
    expect(ask(idle, 'MARKET_APPROVE').status).toBe('GRANTED');
  });

  it('nine P2P reads leave one place', async () => {
    const q = community();
    for (let i = 0; i < 9; i++) await q.enqueue(async () => i);
    expect(ask(q, 'MARKET_BUY', { tradeCheck: BUYER, tradeSamples: 3 })).toMatchObject({
      granted: { inventory: false, tradeSamples: 1 },
    });
    expect(ask(q, 'MARKET_APPROVE').status).toBe('BUSY');
  });

  it('a part is claimed once, for the reserved account only, until it expires', async () => {
    const q = community();
    const result = ask(q, 'MARKET_BUY', { tradeCheck: BUYER, tradeSamples: 3 });
    if (result.status !== 'GRANTED') throw new Error('not granted');
    const id = result.reservationId;
    expect(q.claim(id, 'inventory', SELLER)).toEqual({ status: 'MISMATCH' }); // not granted
    expect(q.claim(id, 'tradeCheck', SELLER)).toEqual({ status: 'MISMATCH' });
    expect(q.claim(id, 'tradeCheck', BUYER).status).toBe('OK');
    expect(q.claim(id, 'tradeCheck', BUYER)).toEqual({ status: 'MISMATCH' });
    await advance(20_000);
    expect(q.claim(id, 'tradeCheck', BUYER)).toEqual({ status: 'EXPIRED' });
    expect(q.claim('unknown', 'inventory', SELLER)).toEqual({ status: 'EXPIRED' });
  });
});

describe('when a marketplace read starts (08 §11.2)', () => {
  it('waits while P2P waits, and P2P waits no longer than the one running request', async () => {
    const q = community();
    const read = reservedRead(q, 'MARKET_APPROVE');
    const order: string[] = [];
    const first = hang();
    void q.enqueue(first.fn);
    const market = read.run(async () => order.push('market'));
    void q.enqueue(async () => order.push('p2p-2'));
    void q.enqueue(async () => order.push('p2p-3'));
    first.release();
    await market;
    expect(order).toEqual(['p2p-2', 'p2p-3', 'market']);
  });

  it('waits while all starts of the last minute reach 10, although it holds a place', async () => {
    const q = community();
    const read = reservedRead(q, 'MARKET_APPROVE');
    for (let i = 0; i < 10; i++) await q.enqueue(async () => i);
    const fn = vi.fn(async () => 'ok');
    const outcome = read.run(fn).catch((err: Error) => err);
    await advance(20_000);
    expect(await outcome).toMatchObject({ reason: 'deadline' });
    expect(fn).not.toHaveBeenCalled();
    expect(q.requestsInLastMinute()).toBe(10);
  });

  it('under a steady P2P load a hung marketplace request delays no P2P read by more than 10 s', async () => {
    const play = async (withMarket: boolean) => {
      vi.setSystemTime(new Date('2026-12-28T00:00:00Z'));
      const q = community();
      const outcome = withMarket
        ? reservedRead(q, 'MARKET_APPROVE')
            .run(() => new Promise<string>(() => {}))
            .catch((err: Error) => err)
        : null;
      const startedAt: number[] = [];
      for (let i = 0; i < 20; i++) {
        void q.enqueue(async () => startedAt.push(Date.now()));
        await advance(6_000);
      }
      await advance(60_000);
      return { startedAt, outcome: await outcome };
    };
    const alone = await play(false);
    const shared = await play(true);
    expect(shared.outcome).toMatchObject({ reason: 'request_timeout' });
    expect(shared.startedAt).toHaveLength(20);
    const delays = shared.startedAt.map((at, i) => at - alone.startedAt[i]);
    expect(delays[0]).toBe(10_000);
    // 10 ms: the queue's own timer margin when it waits for P2P's window.
    expect(Math.max(...delays)).toBeLessThanOrEqual(10_010);
  });

  it('P2P keeps its own 10 a minute right after marketplace reads', async () => {
    const q = community();
    for (let i = 0; i < 4; i++) await readOnce(q, 'MARKET_APPROVE');
    const fn = vi.fn(async () => 'ok');
    for (let i = 0; i < 10; i++) void q.enqueue(fn);
    await advance(0);
    expect(fn).toHaveBeenCalledTimes(10);
    expect(q.requestsInLastMinute()).toBe(14);
  });

  it('later pages pass the marketplace limit but are counted; no new operation starts', async () => {
    const q = community();
    const read = reservedRead(q, 'MARKET_BUY');
    for (let page = 0; page < 6; page++) {
      await read.run(async () => page, { continuation: page > 0 });
    }
    expect(q.requestsInLastMinute()).toBe(6);
    expect(ask(q, 'MARKET_APPROVE')).toEqual({ status: 'BUSY', retryAfterSeconds: 60 });
  });

  it('a later page still waits for the total and for P2P', async () => {
    const q = community();
    const read = reservedRead(q, 'MARKET_APPROVE');
    for (let page = 0; page < 10; page++) {
      await read.run(async () => page, { continuation: page > 0 });
    }
    const eleventh = vi.fn(async () => 'ok');
    const outcome = read.run(eleventh, { continuation: true }).catch((err: Error) => err);
    await advance(20_000);
    expect(await outcome).toMatchObject({ reason: 'deadline' });
    expect(eleventh).not.toHaveBeenCalled();
  });

  it('a reserved first request does not start while later pages fill the marketplace limit', async () => {
    const q = community();
    const big = reservedRead(q, 'MARKET_BUY');
    const small = reservedRead(q, 'MARKET_APPROVE', { inventory: BUYER });
    for (let page = 0; page < 5; page++) {
      await big.run(async () => page, { continuation: page > 0 });
    }
    const fn = vi.fn(async () => 'ok');
    const outcome = small.run(fn).catch((err: Error) => err);
    await advance(20_000);
    expect(await outcome).toMatchObject({ reason: 'deadline' });
    expect(fn).not.toHaveBeenCalled();
  });

  it('waiting reads go in class order, not arrival order', async () => {
    const q = community();
    const classes = ['MARKET_PUBLISH', 'MARKET_BUY', 'MARKET_APPROVE'] as const;
    const reads = classes.map((c) => reservedRead(q, c));
    const running = hang();
    void q.enqueue(running.fn);
    const order: string[] = [];
    const all = reads.map((r, i) => r.run(async () => order.push(classes[i])));
    running.release();
    await Promise.all(all);
    expect(order).toEqual(['MARKET_APPROVE', 'MARKET_BUY', 'MARKET_PUBLISH']);
  });

  it('all reads of the operation end 20 seconds after the reservation, even a running one', async () => {
    const q = community();
    const read = reservedRead(q, 'MARKET_APPROVE');
    await advance(15_000);
    let signal: AbortSignal | undefined;
    const outcome = read
      .run((s) => {
        signal = s;
        return new Promise<string>(() => {});
      })
      .catch((err: Error) => err);
    await advance(4_999);
    expect(signal?.aborted).toBe(false);
    await advance(1);
    expect(await outcome).toMatchObject({ reason: 'deadline' });
    expect(signal?.aborted).toBe(true);
  });

  it('is dropped without a request when the caller leaves', async () => {
    const onRequest = vi.fn();
    const q = community({ onRequest });
    const read = reservedRead(q, 'MARKET_APPROVE');
    const running = hang();
    void q.enqueue(running.fn);
    const caller = new AbortController();
    const fn = vi.fn(async () => 'ok');
    const outcome = read.run(fn, { signal: caller.signal }).catch((err: Error) => err);
    caller.abort();
    expect(await outcome).toMatchObject({ reason: 'client_closed' });
    running.release();
    await advance(0);
    expect(fn).not.toHaveBeenCalled();
    expect(onRequest).toHaveBeenCalledWith('MARKET_APPROVE', 'dropped');
  });
});

describe('block window (08 §11.3)', () => {
  const blocked = () => Promise.reject(new SteamRateLimitedError('HTTP error 429'));
  const p2p429 = (q: CommunityReadQueue) =>
    q.enqueue(blocked).catch((err: SteamRateLimitedError) => err.retryAfterSeconds);

  it('240 s, doubled on consecutive 429s, 1,800 s at most; a successful read resets it', async () => {
    const q = community();
    const seen: number[] = [];
    for (let i = 0; i < 5; i++) seen.push(await p2p429(q));
    expect(seen).toEqual([240, 480, 960, 1800, 1800]);
    await q.enqueue(async () => 'ok');
    expect(q.blockRemainingSeconds()).toBe(0);
    expect(ask(q, 'MARKET_APPROVE').status).toBe('GRANTED');
    expect(await p2p429(q)).toBe(240);
  });

  it('closes the marketplace only: reservations are refused, P2P still goes to Steam', async () => {
    const q = community();
    await p2p429(q);
    await advance(40_000);
    expect(ask(q, 'MARKET_BUY')).toEqual({ status: 'RATE_LIMITED', retryAfterSeconds: 200 });
    const fn = vi.fn(async () => 'ok');
    await q.enqueue(fn);
    expect(fn).toHaveBeenCalledTimes(1);
  });

  it('another failure does not close the window', async () => {
    const q = community();
    await p2p429(q);
    await q.enqueue(() => Promise.reject(new Error('HTTP error 500'))).catch(() => {});
    expect(q.blockRemainingSeconds()).toBe(240);
  });

  it('a marketplace 429 opens it too; reads already reserved are refused without a request', async () => {
    const onRequest = vi.fn();
    const q = community({ onRequest });
    const first = reservedRead(q, 'MARKET_BUY');
    const waiting = reservedRead(q, 'MARKET_APPROVE');
    const later = reservedRead(q, 'MARKET_APPROVE');
    const fn = vi.fn(async () => 'ok');
    const results = await Promise.all([
      first.run(blocked).catch((err: Error) => err),
      waiting.run(fn).catch((err: Error) => err),
    ]);
    for (const result of [...results, await later.run(fn).catch((err: Error) => err)]) {
      expect(result).toMatchObject({ code: 'STEAM_RATE_LIMITED', retryAfterSeconds: 240 });
    }
    expect(fn).not.toHaveBeenCalled();
    expect(onRequest.mock.calls).toEqual([
      ['MARKET_BUY', 'rate_limited'],
      ['MARKET_APPROVE', 'dropped'],
      ['MARKET_APPROVE', 'dropped'],
    ]);
  });
});
