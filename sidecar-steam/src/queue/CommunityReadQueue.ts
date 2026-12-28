import { randomUUID } from 'node:crypto';
import { SteamRateLimitedError } from '../errors/SidecarError.js';
import {
  MarketReadAbandonedError,
  PriorityRateLimitedQueue,
  type MarketStart,
} from './PriorityRateLimitedQueue.js';
import type { TaskQueue } from './RateLimitedQueue.js';
import type { MarketQueueClass, SteamQueueClass } from './SteamQueueClass.js';

/**
 * T185 — the anonymous Steam Community queue with classes (08 §11.2, §11.3):
 * P2P reads as before, marketplace reads through a reservation, and the block
 * window a Steam 429 opens for the marketplace classes only.
 */

/** A reservation's lifetime, and the time limit for all reads of its operation. */
export const RESERVATION_TTL_MS = 20_000;
/** Longest a single marketplace request may hold the queue (and so delay P2P). */
export const MARKET_REQUEST_TIMEOUT_MS = 10_000;
/** Steam sends no Retry-After; measured 2026-10-02: the block lifted after 4 minutes. */
export const BLOCK_BASE_SECONDS = 240;
export const BLOCK_MAX_SECONDS = 1_800;

const WINDOW_MS = 60_000;
/** Publish, verify and background together, per minute. */
const SHARED_LIMIT = 1;
const SHARED_CLASSES: ReadonlySet<MarketQueueClass> = new Set([
  'MARKET_VERIFY',
  'MARKET_PUBLISH',
  'MARKET_BACKGROUND',
]);
/** Limits over a longer period, on top of the shared place. */
const LONG_LIMITS: Partial<Record<MarketQueueClass, { limit: number; periodMs: number }>> = {
  MARKET_VERIFY: { limit: 5, periodMs: 10 * 60_000 },
  MARKET_BACKGROUND: { limit: 12, periodMs: 60 * 60_000 },
};
const HISTORY_MS = 60 * 60_000;

export interface ReservationRequest {
  queueClass: MarketQueueClass;
  /** SteamID64 whose public inventory will be read. */
  inventory?: string;
  /** SteamID64 whose trade restriction will be sampled. */
  tradeCheck?: string;
  tradeSamples: number;
  marketLimitPerMinute: number;
}

export type ReservationResult =
  | {
      status: 'GRANTED';
      reservationId: string;
      granted: { inventory: boolean; tradeSamples: number };
      expiresInSeconds: number;
    }
  | { status: 'BUSY'; retryAfterSeconds: number }
  | { status: 'RATE_LIMITED'; retryAfterSeconds: number };

export type ReservationPart = 'inventory' | 'tradeCheck';

/** The right to make the requests that one part of a reservation was granted. */
export interface ReservedRead {
  /** How many requests were granted (later inventory pages come on top). */
  readonly granted: number;
  run<T>(
    fn: (signal: AbortSignal) => Promise<T>,
    options?: { continuation?: boolean; signal?: AbortSignal },
  ): Promise<T>;
}

export type ClaimResult =
  | { status: 'OK'; read: ReservedRead }
  /** Unknown to this process or past its 20 seconds — the two cannot be told apart. */
  | { status: 'EXPIRED' }
  /** Not what was reserved: another account, a part not granted, or used already. */
  | { status: 'MISMATCH' };

export type QueueRequestResult =
  | 'ok'
  | 'no_access'
  | 'rate_limited'
  | 'timeout'
  | 'dropped'
  | 'error';

export interface CommunityReadQueueOptions {
  requestsPerMinute: number;
  onDepthChange?: (depth: number, queueClass: SteamQueueClass) => void;
  /**
   * One call per finished request (P2P: per queued job, as the queue counts
   * it). `dropped` never reached Steam.
   */
  onRequest?: (queueClass: SteamQueueClass, result: QueueRequestResult) => void;
  onBusy?: (queueClass: MarketQueueClass) => void;
  /** True for Steam's definite "private" / "no inventory" answers (metric only). */
  isNoAccess?: (err: unknown) => boolean;
}

interface Reservation {
  queueClass: MarketQueueClass;
  marketLimit: number;
  expiresAt: number;
  inventory?: string;
  tradeCheck?: string;
  granted: Record<ReservationPart, number>;
  claimed: Set<ReservationPart>;
  /** Granted requests not dispatched yet; they hold their places until expiry. */
  held: number;
}

/** What the class limits count: dispatched requests and held places. */
interface Usage {
  /** Past P2P starts and the planned starts of the waiting P2P tasks. */
  p2pStarts: number[];
  marketStarts: MarketStart[];
  p2pQueueEmptyAt: number;
  holds: { queueClass: MarketQueueClass; count: number; expiresAt: number }[];
}

export class CommunityReadQueue implements TaskQueue {
  private readonly queue: PriorityRateLimitedQueue;
  private readonly reservations = new Map<string, Reservation>();
  /** Marketplace reads waiting for their slot; a 429 refuses them at once. */
  private readonly waitingReads = new Set<(err: SteamRateLimitedError) => void>();
  private blockedUntil = 0;
  private consecutiveBlocks = 0;

  constructor(private readonly options: CommunityReadQueueOptions) {
    this.queue = new PriorityRateLimitedQueue({
      maxRequests: options.requestsPerMinute,
      windowMs: WINDOW_MS,
      marketHistoryMs: HISTORY_MS,
      onDepthChange: options.onDepthChange,
    });
  }

  /** P2P lane — a read without a class. Goes out during a block window too. */
  enqueue<T>(fn: () => Promise<T>): Promise<T> {
    return this.queue.enqueue(() => this.observe('P2P', fn));
  }

  /** Requests started in the last 60 seconds, all classes (a P2P job counts once). */
  requestsInLastMinute(): number {
    return this.queue.startsInWindow();
  }

  /** Whole seconds left in the block window; 0 when there is none. */
  blockRemainingSeconds(now: number = Date.now()): number {
    return Math.max(0, Math.ceil((this.blockedUntil - now) / 1000));
  }

  reserve(request: ReservationRequest): ReservationResult {
    const now = Date.now();
    const blocked = this.blockRemainingSeconds(now);
    if (blocked > 0) return { status: 'RATE_LIMITED', retryAfterSeconds: blocked };

    this.dropExpired(now);
    const usage = this.usage(now);
    const room = this.room(request, usage, now);
    // Samples first: without the trade check no order can be opened at all.
    const tradeSamples = Math.min(request.tradeSamples, room);
    const inventory = request.inventory !== undefined && room > tradeSamples;
    if (tradeSamples === 0 && !inventory) {
      this.options.onBusy?.(request.queueClass);
      return { status: 'BUSY', retryAfterSeconds: this.retryAfter(request, usage, now) };
    }

    const reservationId = randomUUID();
    this.reservations.set(reservationId, {
      queueClass: request.queueClass,
      marketLimit: request.marketLimitPerMinute,
      expiresAt: now + RESERVATION_TTL_MS,
      inventory: request.inventory,
      tradeCheck: request.tradeCheck,
      granted: { inventory: inventory ? 1 : 0, tradeCheck: tradeSamples },
      claimed: new Set(),
      held: tradeSamples + (inventory ? 1 : 0),
    });
    return {
      status: 'GRANTED',
      reservationId,
      granted: { inventory, tradeSamples },
      expiresInSeconds: RESERVATION_TTL_MS / 1000,
    };
  }

  /** Takes one part of a reservation, once. */
  claim(reservationId: string, part: ReservationPart, steamId: string): ClaimResult {
    this.dropExpired(Date.now());
    const reservation = this.reservations.get(reservationId);
    if (!reservation) return { status: 'EXPIRED' };
    if (
      reservation[part] !== steamId ||
      reservation.granted[part] === 0 ||
      reservation.claimed.has(part)
    ) {
      return { status: 'MISMATCH' };
    }
    reservation.claimed.add(part);
    return {
      status: 'OK',
      read: {
        granted: reservation.granted[part],
        run: (fn, options = {}) => this.runReserved(reservation, fn, options),
      },
    };
  }

  private async runReserved<T>(
    reservation: Reservation,
    fn: (signal: AbortSignal) => Promise<T>,
    options: { continuation?: boolean; signal?: AbortSignal },
  ): Promise<T> {
    const { queueClass } = reservation;
    const blocked = this.blockRemainingSeconds();
    if (blocked > 0) {
      this.options.onRequest?.(queueClass, 'dropped');
      throw new SteamRateLimitedError('Steam block window is open', blocked);
    }

    let started = false;
    const refusal = new AbortController();
    let refuse!: (err: SteamRateLimitedError) => void;
    const refused = new Promise<never>((_, reject) => {
      refuse = (err) => {
        reject(err);
        refusal.abort();
      };
    });
    this.waitingReads.add(refuse);
    try {
      return await Promise.race([
        refused,
        this.queue.enqueueMarket((signal) => this.observe(queueClass, () => fn(signal), signal), {
          queueClass,
          marketLimit: reservation.marketLimit,
          continuation: options.continuation,
          notAfter: reservation.expiresAt,
          timeoutMs: MARKET_REQUEST_TIMEOUT_MS,
          signal: options.signal
            ? AbortSignal.any([options.signal, refusal.signal])
            : refusal.signal,
          onStart: () => {
            started = true;
            this.waitingReads.delete(refuse);
            // A later page was never held: the reservation covers the first one.
            if (!options.continuation) reservation.held -= 1;
          },
        }),
      ]);
    } catch (err) {
      if (!started) this.options.onRequest?.(queueClass, 'dropped');
      else if (err instanceof MarketReadAbandonedError) {
        this.options.onRequest?.(queueClass, 'timeout');
      }
      throw err;
    } finally {
      this.waitingReads.delete(refuse);
    }
  }

  /** Runs a request in its slot and feeds the block window with its outcome. */
  private async observe<T>(
    queueClass: SteamQueueClass,
    fn: () => Promise<T>,
    signal?: AbortSignal,
  ): Promise<T> {
    try {
      const value = await fn();
      // A request that was cut off is already counted; its late answer is not used.
      if (!signal?.aborted) {
        this.blockedUntil = 0;
        this.consecutiveBlocks = 0;
        this.options.onRequest?.(queueClass, 'ok');
      }
      return value;
    } catch (err) {
      if (signal?.aborted) throw err;
      if (err instanceof SteamRateLimitedError) {
        this.openBlockWindow();
        err.retryAfterSeconds = this.blockRemainingSeconds();
        this.options.onRequest?.(queueClass, 'rate_limited');
      } else {
        this.options.onRequest?.(
          queueClass,
          this.options.isNoAccess?.(err) ? 'no_access' : 'error',
        );
      }
      throw err;
    }
  }

  private openBlockWindow(): void {
    const seconds = Math.min(BLOCK_BASE_SECONDS * 2 ** this.consecutiveBlocks, BLOCK_MAX_SECONDS);
    this.consecutiveBlocks += 1;
    this.blockedUntil = Date.now() + seconds * 1000;
    for (const refuse of [...this.waitingReads]) {
      refuse(new SteamRateLimitedError('Steam block window opened', seconds));
    }
  }

  private dropExpired(now: number): void {
    for (const [id, reservation] of this.reservations) {
      if (reservation.expiresAt <= now) this.reservations.delete(id);
    }
  }

  private usage(now: number): Usage {
    // The last planned time belongs to a task that would arrive now; the ones
    // before it are the P2P tasks already waiting.
    const waitingP2p = this.queue.estimatedP2pDispatchTimes(now).slice(0, -1);
    return {
      p2pStarts: [...this.queue.p2pStartTimes(now), ...waitingP2p],
      marketStarts: this.queue.marketStartsSince(now - HISTORY_MS),
      // Later than `now` while a P2P task waits, even if its slot is free.
      p2pQueueEmptyAt: waitingP2p.length > 0 ? Math.max(waitingP2p.at(-1)!, now + 1) : now,
      holds: [...this.reservations.values()]
        .filter((r) => r.held > 0)
        .map((r) => ({ queueClass: r.queueClass, count: r.held, expiresAt: r.expiresAt })),
    };
  }

  /** How many requests of the asked class could be reserved at time `at`. */
  private room(request: ReservationRequest, usage: Usage, at: number): number {
    if (at < usage.p2pQueueEmptyAt) return 0;
    const { queueClass, marketLimitPerMinute } = request;
    const used = (periodMs: number, counts: (c: MarketQueueClass) => boolean): number =>
      usage.marketStarts.filter((s) => at - s.at < periodMs && counts(s.queueClass)).length +
      usage.holds
        .filter((h) => h.expiresAt > at && counts(h.queueClass))
        .reduce((sum, h) => sum + h.count, 0);

    const market = used(WINDOW_MS, () => true);
    const p2p = usage.p2pStarts.filter((t) => at - t < WINDOW_MS).length;
    const limits = [this.options.requestsPerMinute - p2p - market, marketLimitPerMinute - market];
    if (queueClass !== 'MARKET_APPROVE') {
      // One place is the seller approval's alone.
      limits.push(marketLimitPerMinute - 1 - used(WINDOW_MS, (c) => c !== 'MARKET_APPROVE'));
    }
    if (SHARED_CLASSES.has(queueClass)) {
      limits.push(SHARED_LIMIT - used(WINDOW_MS, (c) => SHARED_CLASSES.has(c)));
    }
    const long = LONG_LIMITS[queueClass];
    if (long) limits.push(long.limit - used(long.periodMs, (c) => c === queueClass));
    return Math.max(0, Math.min(...limits));
  }

  /** Seconds until one place frees up if nothing else arrives. */
  private retryAfter(request: ReservationRequest, usage: Usage, now: number): number {
    const longPeriodMs = LONG_LIMITS[request.queueClass]?.periodMs ?? WINDOW_MS;
    const freeAt = [
      usage.p2pQueueEmptyAt,
      ...usage.holds.map((h) => h.expiresAt),
      ...usage.p2pStarts.map((t) => t + WINDOW_MS),
      ...usage.marketStarts.flatMap((s) => [s.at + WINDOW_MS, s.at + longPeriodMs]),
    ]
      .filter((t) => t > now)
      .sort((a, b) => a - b)
      .find((t) => this.room(request, usage, t) > 0);
    return Math.max(1, Math.ceil(((freeAt ?? now + WINDOW_MS) - now) / 1000));
  }
}
