import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
  PLATFORM_MAX_COOLDOWN_SECONDS,
  PLATFORM_MAX_QUEUE_WAIT_MS,
  PlatformAccountQueue,
  PlatformRateLimitedError,
} from './PlatformAccountQueue.js';

vi.mock('../logger.js', () => ({
  logger: { info: vi.fn(), warn: vi.fn(), error: vi.fn(), debug: vi.fn() },
}));

/**
 * T172g — plan §2 "Hız sınırı kuyruğu" and §7 (PlatformAccountQueue): 12/min,
 * 429 → cool-down 60 → 120 → 240 → … ≤ 600 s, never a repeat, anything that
 * would wait past 20 s refused AT ONCE.
 */
describe('PlatformAccountQueue (T172g)', () => {
  beforeEach(() => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date('2026-12-09T00:00:00Z'));
  });
  afterEach(() => vi.useRealTimers());

  const queue = (depth?: (d: number) => void) =>
    new PlatformAccountQueue({ requestsPerMinute: 12, cooldownSeconds: 60, onDepthChange: depth });
  const deadline = () => Date.now() + PLATFORM_MAX_QUEUE_WAIT_MS;

  it('runs up to 12 requests a minute at once', async () => {
    const q = queue();
    const fn = vi.fn(async () => 'ok');
    const runs = Array.from({ length: 12 }, () => q.run(fn, deadline()));
    await vi.advanceTimersByTimeAsync(0);
    expect(await Promise.all(runs)).toHaveLength(12);
    expect(fn).toHaveBeenCalledTimes(12);
  });

  it('the 13th request in the same minute would wait ~60 s → RATE_LIMITED at once, never sent', async () => {
    const q = queue();
    const fn = vi.fn(async () => 'ok');
    await Promise.all(Array.from({ length: 12 }, () => q.run(fn, deadline())));
    await expect(q.run(fn, deadline())).rejects.toBeInstanceOf(PlatformRateLimitedError);
    expect(fn).toHaveBeenCalledTimes(12);
  });

  it('a request that fits its deadline waits for its slot', async () => {
    const q = queue();
    const fn = vi.fn(async () => 'ok');
    await Promise.all(Array.from({ length: 12 }, () => q.run(fn, deadline())));
    vi.advanceTimersByTime(45_000);
    const late = q.run(fn, deadline());
    await vi.advanceTimersByTimeAsync(16_000);
    await expect(late).resolves.toBe('ok');
  });

  it('429 → cool-down: the next request is refused at once, without a Steam call', async () => {
    const q = queue();
    const fn = vi.fn(async () => 'ok');
    q.recordRateLimited();
    expect(q.cooldownRemainingSeconds()).toBe(60);
    await expect(q.run(fn, deadline())).rejects.toThrow(/cooling down/);
    expect(fn).not.toHaveBeenCalled();
    vi.advanceTimersByTime(60_000);
    await expect(q.run(fn, deadline())).resolves.toBe('ok');
  });

  it('consecutive 429s double the cool-down up to 600 s; an accepted answer resets it', () => {
    const q = queue();
    const seen: number[] = [];
    for (let i = 0; i < 6; i++) {
      q.recordRateLimited();
      seen.push(q.cooldownRemainingSeconds());
      vi.advanceTimersByTime(q.cooldownRemainingSeconds() * 1000);
    }
    expect(seen).toEqual([60, 120, 240, 480, 600, 600]);
    expect(PLATFORM_MAX_COOLDOWN_SECONDS).toBe(600);
    q.recordAccepted();
    q.recordRateLimited();
    expect(q.cooldownRemainingSeconds()).toBe(60);
  });

  it('a task queued before a 429 is refused at its slot, not sent', async () => {
    const q = queue();
    let release: () => void = () => {};
    const first = q.run(
      () =>
        new Promise<string>((r) => {
          release = () => r('first');
        }),
      deadline(),
    );
    const fn = vi.fn(async () => 'second');
    const second = q.run(fn, deadline());
    q.recordRateLimited();
    release();
    await expect(first).resolves.toBe('first');
    await expect(second).rejects.toBeInstanceOf(PlatformRateLimitedError);
    expect(fn).not.toHaveBeenCalled();
  });

  it('a task that reaches its slot after its deadline is refused, not sent', async () => {
    const q = queue();
    let release: () => void = () => {};
    const first = q.run(
      () =>
        new Promise<string>((r) => {
          release = () => r('first');
        }),
      deadline(),
    );
    const fn = vi.fn(async () => 'second');
    const second = q.run(fn, Date.now() + 1_000);
    vi.advanceTimersByTime(2_000);
    release();
    await first;
    await expect(second).rejects.toThrow(/deadline/);
    expect(fn).not.toHaveBeenCalled();
  });

  it('publishes its depth', async () => {
    const depth = vi.fn();
    const q = queue(depth);
    await q.run(async () => 'ok', deadline());
    expect(depth).toHaveBeenCalledWith(1);
    expect(depth).toHaveBeenLastCalledWith(0);
  });

  it('carries the RATE_LIMITED code', () => {
    expect(new PlatformRateLimitedError('x').code).toBe('RATE_LIMITED');
  });
});
