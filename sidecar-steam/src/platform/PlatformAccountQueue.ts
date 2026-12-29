import { RateLimitedQueue } from '../queue/RateLimitedQueue.js';

/**
 * T172g — the platform account's request queue (plan §2 "Hız sınırı kuyruğu").
 *
 * <para>
 * SEPARATE from the anonymous Community queue (index.ts): the 2026-12-08
 * measurement (`b32_ratelimit_partnerinventory`) saw an anonymous read from
 * the same IP answered 200 while the logged-in account got 429 — the limit
 * is at least per session / account, so the two budgets are independent. One
 * instance per platform account (today: one).
 * </para>
 *
 * <list>
 *   <item>Pace: {@link RateLimitedQueue}'s sliding window, default 12/min
 *   (`STEAM_PLATFORM_REQUESTS_PER_MINUTE`) — 60 % of the 20/min measured clean;
 *   ~30 fast requests drew a 429.</item>
 *   <item>429: the request is NOT repeated (the caller answers RATE_LIMITED);
 *   the account cools down 60 s (`STEAM_PLATFORM_COOLDOWN_SECONDS`), then
 *   120 → 240 → at most 600 s on consecutive 429s (the measured block lifted
 *   30–60 s after the last 429, once ≤ ~4 min). A non-429 answer resets the
 *   streak.</item>
 *   <item>Fail fast: during a cool-down, or when the request would wait past
 *   its deadline (the read's start + 20 s; the backend gives up at 30 s), it is
 *   refused AT ONCE with {@link PlatformRateLimitedError} — never held. A
 *   task that reaches its slot after its deadline, or inside a cool-down that
 *   began while it waited, is refused without being sent.</item>
 * </list>
 */

export class PlatformRateLimitedError extends Error {
  readonly code = 'RATE_LIMITED';
  constructor(message: string) {
    super(message);
    this.name = 'PlatformRateLimitedError';
  }
}

/** Longest a read may queue (from its start) before it is refused. */
export const PLATFORM_MAX_QUEUE_WAIT_MS = 20_000;
/** Cool-down ceiling. */
export const PLATFORM_MAX_COOLDOWN_SECONDS = 600;

export interface PlatformAccountQueueOptions {
  requestsPerMinute: number;
  cooldownSeconds: number;
  now?: () => number;
  onDepthChange?: (depth: number) => void;
}

export class PlatformAccountQueue {
  private readonly queue: RateLimitedQueue;
  private readonly baseCooldownMs: number;
  private readonly now: () => number;
  private cooldownUntil = 0;
  private consecutiveRateLimits = 0;

  constructor(options: PlatformAccountQueueOptions) {
    this.queue = new RateLimitedQueue(options.requestsPerMinute, 60_000, options.onDepthChange);
    this.baseCooldownMs = options.cooldownSeconds * 1000;
    this.now = options.now ?? Date.now;
  }

  /** Remaining cool-down in seconds (0 when none) — the cooldown gauge. */
  cooldownRemainingSeconds(): number {
    return Math.max(0, (this.cooldownUntil - this.now()) / 1000);
  }

  /**
   * Runs `fn` in its slot. Refuses at once (no wait) during a cool-down or when
   * the slot would come after `notAfter` (epoch ms).
   */
  async run<T>(fn: () => Promise<T>, notAfter: number): Promise<T> {
    const now = this.now();
    if (now < this.cooldownUntil) {
      throw new PlatformRateLimitedError(
        `platform account cooling down after a Steam 429 (${Math.ceil((this.cooldownUntil - now) / 1000)} s left)`,
      );
    }
    const waitMs = this.queue.estimatedDispatchDelayMs(now);
    if (now + waitMs > notAfter) {
      throw new PlatformRateLimitedError(
        `platform queue full: the request would wait ${Math.ceil(waitMs / 1000)} s`,
      );
    }
    return this.queue.enqueue(async () => {
      const at = this.now();
      if (at < this.cooldownUntil) {
        throw new PlatformRateLimitedError('platform account entered a cool-down while queued');
      }
      if (at > notAfter) {
        throw new PlatformRateLimitedError('platform request waited past its deadline');
      }
      return fn();
    });
  }

  /** Steam answered 429: start (or extend) the cool-down. The request is not repeated. */
  recordRateLimited(): void {
    this.consecutiveRateLimits += 1;
    const seconds = Math.min(
      (this.baseCooldownMs / 1000) * 2 ** (this.consecutiveRateLimits - 1),
      PLATFORM_MAX_COOLDOWN_SECONDS,
    );
    this.cooldownUntil = Math.max(this.cooldownUntil, this.now() + seconds * 1000);
  }

  /** Steam answered something other than 429: the 429 streak is over. */
  recordAccepted(): void {
    this.consecutiveRateLimits = 0;
  }
}
