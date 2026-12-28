import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
  PLATFORM_MAX_QUEUE_WAIT_MS,
  PlatformAccountQueue,
  PlatformRateLimitedError,
} from './PlatformAccountQueue.js';

/** T185 — queue classes on the platform account's queue (08 §11.2). */
describe('PlatformAccountQueue classes (T185)', () => {
  beforeEach(() => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date('2026-12-28T00:00:00Z'));
  });
  afterEach(() => vi.useRealTimers());

  const queue = () => new PlatformAccountQueue({ requestsPerMinute: 12, cooldownSeconds: 60 });
  const deadline = () => Date.now() + PLATFORM_MAX_QUEUE_WAIT_MS;

  it('a marketplace read does not start while a P2P request waits', async () => {
    const q = queue();
    const order: string[] = [];
    let release!: () => void;
    const running = q.run(() => new Promise<void>((r) => (release = r)), deadline());
    const market = q.run(async () => order.push('market'), deadline(), 'MARKET_VERIFY');
    const p2p = q.run(async () => order.push('p2p'), deadline());
    release();
    await Promise.all([running, market, p2p]);
    expect(order).toEqual(['p2p', 'market']);
  });

  it('marketplace reads take at most half the pace and never a P2P slot', async () => {
    const q = queue();
    const market = vi.fn(async () => 'ok');
    const reads = Array.from({ length: 7 }, () =>
      q.run(market, deadline(), 'MARKET_VERIFY').catch((err: Error) => err),
    );
    await vi.advanceTimersByTimeAsync(0);
    expect(market).toHaveBeenCalledTimes(6);

    const p2p = vi.fn(async () => 'ok');
    await Promise.all(Array.from({ length: 12 }, () => q.run(p2p, deadline())));
    expect(p2p).toHaveBeenCalledTimes(12);

    await vi.advanceTimersByTimeAsync(PLATFORM_MAX_QUEUE_WAIT_MS);
    expect((await Promise.all(reads))[6]).toBeInstanceOf(PlatformRateLimitedError);
    expect(market).toHaveBeenCalledTimes(6);
  });

  it('a cool-down refuses a marketplace read, queued or new, without a request', async () => {
    const q = queue();
    const fn = vi.fn(async () => 'ok');
    let release!: () => void;
    const running = q.run(() => new Promise<void>((r) => (release = r)), deadline());
    const waiting = q.run(fn, deadline(), 'MARKET_VERIFY').catch((err: Error) => err);
    q.recordRateLimited();
    release();
    await running;
    expect(await waiting).toBeInstanceOf(PlatformRateLimitedError);
    await expect(q.run(fn, deadline(), 'MARKET_VERIFY')).rejects.toBeInstanceOf(
      PlatformRateLimitedError,
    );
    expect(fn).not.toHaveBeenCalled();
  });
});
