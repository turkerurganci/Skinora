import {
  MarketReadAbandonedError,
  PriorityRateLimitedQueue,
} from '../queue/PriorityRateLimitedQueue.js';
import type { MarketQueueClass, SteamQueueClass } from '../queue/SteamQueueClass.js';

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
 *   <item>Pace: {@link PriorityRateLimitedQueue}'s sliding window, default 12/min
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
 *   <item>T185 (08 §11.2): a request carries a queue class, `P2P` when none is
 *   given. A marketplace request starts only while no P2P request waits, and
 *   the marketplace gets at most half of the pace; P2P's own pace counts only
 *   P2P requests, so marketplace reads never use up its slots. Together at
 *   most 18/min with the defaults — still under the 20/min measured clean.</item>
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
/** Longest one marketplace request may hold the queue (the HTTP client gives up at 8 s). */
const MARKET_REQUEST_TIMEOUT_MS = 10_000;
/** Cool-down ceiling. */
export const PLATFORM_MAX_COOLDOWN_SECONDS = 600;

export interface PlatformAccountQueueOptions {
  requestsPerMinute: number;
  cooldownSeconds: number;
  /** Marketplace share of the pace; default half (T185). */
  marketRequestsPerMinute?: number;
  /** Least time between two requests of the account (T187). */
  minGapMs?: number;
  now?: () => number;
  /** `queueClass` is given for the marketplace lane only (T185). */
  onDepthChange?: (depth: number, queueClass?: MarketQueueClass) => void;
}

export class PlatformAccountQueue {
  private readonly queue: PriorityRateLimitedQueue;
  private readonly marketLimit: number;
  private readonly baseCooldownMs: number;
  private readonly now: () => number;
  private cooldownUntil = 0;
  private consecutiveRateLimits = 0;

  constructor(options: PlatformAccountQueueOptions) {
    this.queue = new PriorityRateLimitedQueue({
      maxRequests: options.requestsPerMinute,
      windowMs: 60_000,
      minGapMs: options.minGapMs,
      onDepthChange: (depth, queueClass) => {
        if (queueClass === 'P2P') options.onDepthChange?.(depth);
        else options.onDepthChange?.(depth, queueClass);
      },
    });
    this.marketLimit =
      options.marketRequestsPerMinute ?? Math.max(1, Math.floor(options.requestsPerMinute / 2));
    this.baseCooldownMs = options.cooldownSeconds * 1000;
    this.now = options.now ?? Date.now;
  }

  /** Remaining cool-down in seconds (0 when none) — the cooldown gauge. */
  cooldownRemainingSeconds(): number {
    return Math.max(0, (this.cooldownUntil - this.now()) / 1000);
  }

  /**
   * Runs `fn` in its slot. Refuses at once (no wait) during a cool-down or when
   * the slot would come after `notAfter` (epoch ms). `callerSignal` and the
   * signal `fn` gets are for the marketplace lane only.
   */
  async run<T>(
    fn: (signal?: AbortSignal) => Promise<T>,
    notAfter: number,
    queueClass: SteamQueueClass = 'P2P',
    callerSignal?: AbortSignal,
  ): Promise<T> {
    const now = this.now();
    if (now < this.cooldownUntil) {
      throw new PlatformRateLimitedError(
        `platform account cooling down after a Steam 429 (${Math.ceil((this.cooldownUntil - now) / 1000)} s left)`,
      );
    }
    if (queueClass !== 'P2P') return this.runMarket(fn, notAfter, queueClass, callerSignal);
    const waitMs = this.queue.estimatedP2pDispatchTimes(now).at(-1)! - now;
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

  private async runMarket<T>(
    fn: (signal?: AbortSignal) => Promise<T>,
    notAfter: number,
    queueClass: MarketQueueClass,
    callerSignal?: AbortSignal,
  ): Promise<T> {
    let started = false;
    try {
      return await this.queue.enqueueMarket(
        async (signal) => {
          if (this.now() < this.cooldownUntil) {
            throw new PlatformRateLimitedError('platform account entered a cool-down while queued');
          }
          return fn(signal);
        },
        {
          queueClass,
          marketLimit: this.marketLimit,
          notAfter,
          timeoutMs: MARKET_REQUEST_TIMEOUT_MS,
          signal: callerSignal,
          onStart: () => {
            started = true;
          },
        },
      );
    } catch (err) {
      if (!started && err instanceof MarketReadAbandonedError) {
        throw new PlatformRateLimitedError('platform queue busy: the request found no slot');
      }
      throw err;
    }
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
