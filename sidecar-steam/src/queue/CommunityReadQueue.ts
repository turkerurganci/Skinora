import { randomUUID } from 'node:crypto';
import { SteamRateLimitedError } from '../errors/SidecarError.js';
import {
  MarketReadAbandonedError,
  PriorityRateLimitedQueue,
  type MarketStart,
} from './PriorityRateLimitedQueue.js';
import type { AccountHold } from '../platform/MarketReadAccount.js';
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
/** Part of an operation's 20 seconds kept for the anonymous read after a failed account read. */
export const FALLBACK_RESERVE_MS = 6_000;
/** Read with the marketplace's own account when there is one; delivery (MARKET_VERIFY) never is. */
const ACCOUNT_CLASSES: ReadonlySet<MarketQueueClass> = new Set([
  'MARKET_APPROVE',
  'MARKET_BUY',
  'MARKET_PUBLISH',
  'MARKET_BACKGROUND',
]);

/** T187 — the marketplace's reading account as the reservation sees it. */
export interface InventoryAccount {
  tryHold(steamId: string, queueClass: MarketQueueClass, expiresAt: number): AccountHold;
}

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
  /**
   * T187 — this read was promised to the marketplace's account and holds no
   * anonymous place. `run` is then the way back: it takes a place on its first
   * call and fails if there is none.
   */
  readonly account?: {
    readonly queueClass: MarketQueueClass;
    /** Epoch ms by which the account must have answered. */
    readonly notAfter: number;
    /** The account has finished with this read. */
    release(): void;
    /** The read was not needed: its place under the long limits returns as well. */
    giveBack(): void;
  };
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
  /** T187 — absent when no second account is configured. */
  inventoryAccount?: InventoryAccount;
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
  /** T187 — set when the inventory goes to the marketplace's account. */
  releaseAccount?: () => void;
  /** T187 — the account read this anonymous place stands in for: one read, counted once. */
  replaces?: MarketStart;
}

/** What the class limits count: dispatched requests and held places. */
interface Usage {
  /** Past P2P starts and the planned starts of the waiting P2P tasks. */
  p2pStarts: number[];
  marketStarts: MarketStart[];
  /** Reads given to the marketplace's account; only the long limits count them. */
  accountStarts: MarketStart[];
  p2pQueueEmptyAt: number;
  holds: Hold[];
  /** Reads promised to the account and not asked for yet; only the long limits count them. */
  accountHolds: Hold[];
}

interface Hold {
  queueClass: MarketQueueClass;
  count: number;
  expiresAt: number;
}

export class CommunityReadQueue implements TaskQueue {
  private readonly queue: PriorityRateLimitedQueue;
  private readonly reservations = new Map<string, Reservation>();
  /** Marketplace reads waiting for their slot; a 429 refuses them at once. */
  private readonly waitingReads = new Set<(err: SteamRateLimitedError) => void>();
  private accountStarts: MarketStart[] = [];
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
    const expiresAt = now + RESERVATION_TTL_MS;
    const blocked = this.blockRemainingSeconds(now);

    this.dropExpired(now);
    const usage = this.usage(now);
    const room = blocked > 0 ? 0 : this.room(request, usage, now);
    // Samples first: without the trade check no order can be opened at all.
    // For the same reason the account is not used while a sample is missing.
    const tradeSamples = Math.min(request.tradeSamples, room);
    const account =
      tradeSamples === request.tradeSamples
        ? this.holdAccount(request, usage, now, expiresAt)
        : null;
    const onAccount = account?.status === 'HELD';
    const anonymous = !onAccount && request.inventory !== undefined && room > tradeSamples;
    const inventory = onAccount || anonymous;
    if (tradeSamples === 0 && !inventory) {
      const accountRetry = account?.status === 'FULL' ? account.retryAfterSeconds : null;
      if (blocked > 0 && accountRetry === null) {
        return { status: 'RATE_LIMITED', retryAfterSeconds: blocked };
      }
      this.options.onBusy?.(request.queueClass);
      const anonymousRetry = blocked > 0 ? blocked : this.retryAfter(request, usage, now);
      return {
        status: 'BUSY',
        retryAfterSeconds: Math.min(anonymousRetry, accountRetry ?? anonymousRetry),
      };
    }

    const reservationId = randomUUID();
    this.reservations.set(reservationId, {
      queueClass: request.queueClass,
      marketLimit: request.marketLimitPerMinute,
      expiresAt,
      inventory: request.inventory,
      tradeCheck: request.tradeCheck,
      granted: { inventory: inventory ? 1 : 0, tradeCheck: tradeSamples },
      claimed: new Set(),
      held: tradeSamples + (anonymous ? 1 : 0),
      releaseAccount: onAccount ? account.release : undefined,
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
    if (part === 'inventory' && reservation.releaseAccount) {
      return { status: 'OK', read: this.accountRead(reservation, reservation.releaseAccount) };
    }
    return {
      status: 'OK',
      read: {
        granted: reservation.granted[part],
        run: (fn, options = {}) => this.runReserved(reservation, fn, options),
      },
    };
  }

  /** A place on the marketplace's account for the inventory, if it may and can take it. */
  private holdAccount(
    request: ReservationRequest,
    usage: Usage,
    now: number,
    expiresAt: number,
  ): AccountHold | null {
    const { queueClass, inventory } = request;
    const { inventoryAccount } = this.options;
    if (!inventoryAccount || inventory === undefined || !ACCOUNT_CLASSES.has(queueClass)) {
      return null;
    }
    if (this.longRoom(queueClass, usage, now) < 1) return null;
    return inventoryAccount.tryHold(inventory, queueClass, expiresAt);
  }

  private accountRead(reservation: Reservation, release: () => void): ReservedRead {
    let place: Reservation | null = null;
    const start: MarketStart = { at: Date.now(), queueClass: reservation.queueClass };
    this.accountStarts.push(start);
    return {
      granted: 1,
      account: {
        queueClass: reservation.queueClass,
        notAfter: reservation.expiresAt - FALLBACK_RESERVE_MS,
        release,
        giveBack: () => {
          release();
          this.dropAccountStart(start);
        },
      },
      run: async (fn, options = {}) => {
        place ??= this.takeAnonymousPlace(reservation, start);
        return this.runReserved(place, fn, options);
      },
    };
  }

  /** The account could not read: one anonymous place now, under the usual limits, or none. */
  private takeAnonymousPlace(original: Reservation, replaces: MarketStart): Reservation {
    const now = Date.now();
    const blocked = this.blockRemainingSeconds(now);
    if (blocked > 0) throw new SteamRateLimitedError('Steam block window is open', blocked);
    this.dropExpired(now);
    const { queueClass, marketLimit, inventory, expiresAt } = original;
    const request = { queueClass, inventory, tradeSamples: 0, marketLimitPerMinute: marketLimit };
    const usage = this.usage(now);
    const accountStarts = usage.accountStarts.filter((s) => s !== replaces);
    if (this.room(request, { ...usage, accountStarts }, now) < 1) {
      throw new Error('The marketplace account could not read and no anonymous place is free');
    }
    const place: Reservation = {
      queueClass,
      marketLimit,
      expiresAt,
      inventory,
      granted: { inventory: 1, tradeCheck: 0 },
      claimed: new Set<ReservationPart>(['inventory']),
      held: 1,
      replaces,
    };
    this.reservations.set(randomUUID(), place);
    return place;
  }

  private dropAccountStart(start: MarketStart): void {
    this.accountStarts = this.accountStarts.filter((s) => s !== start);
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
            if (reservation.replaces) this.dropAccountStart(reservation.replaces);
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
    this.accountStarts = this.accountStarts.filter((s) => now - s.at < HISTORY_MS);
    return {
      p2pStarts: [...this.queue.p2pStartTimes(now), ...waitingP2p],
      marketStarts: this.queue.marketStartsSince(now - HISTORY_MS),
      accountStarts: this.accountStarts,
      // Later than `now` while a P2P task waits, even if its slot is free.
      p2pQueueEmptyAt: waitingP2p.length > 0 ? Math.max(waitingP2p.at(-1)!, now + 1) : now,
      holds: [...this.reservations.values()]
        .filter((r) => r.held > 0)
        .map((r) => ({ queueClass: r.queueClass, count: r.held, expiresAt: r.expiresAt })),
      accountHolds: [...this.reservations.values()]
        .filter((r) => r.releaseAccount && !r.claimed.has('inventory'))
        .map((r) => ({ queueClass: r.queueClass, count: 1, expiresAt: r.expiresAt })),
    };
  }

  /** How many requests of the asked class could be reserved at time `at`. */
  private room(request: ReservationRequest, usage: Usage, at: number): number {
    if (at < usage.p2pQueueEmptyAt) return 0;
    const { queueClass, marketLimitPerMinute } = request;
    const used = (counts: (c: MarketQueueClass) => boolean): number =>
      countUsed(usage.marketStarts, usage.holds, at, WINDOW_MS, counts);

    const market = used(() => true);
    const p2p = usage.p2pStarts.filter((t) => at - t < WINDOW_MS).length;
    const limits = [this.options.requestsPerMinute - p2p - market, marketLimitPerMinute - market];
    if (queueClass !== 'MARKET_APPROVE') {
      // One place is the seller approval's alone.
      limits.push(marketLimitPerMinute - 1 - used((c) => c !== 'MARKET_APPROVE'));
    }
    if (SHARED_CLASSES.has(queueClass)) {
      limits.push(SHARED_LIMIT - used((c) => SHARED_CLASSES.has(c)));
    }
    limits.push(this.longRoom(queueClass, usage, at));
    return Math.max(0, Math.min(...limits));
  }

  /** Room under the class's 10-minute / hourly limit, whichever way it reads. */
  private longRoom(queueClass: MarketQueueClass, usage: Usage, at: number): number {
    const long = LONG_LIMITS[queueClass];
    if (!long) return Infinity;
    const starts = [...usage.marketStarts, ...usage.accountStarts];
    const holds = [...usage.holds, ...usage.accountHolds];
    return long.limit - countUsed(starts, holds, at, long.periodMs, (c) => c === queueClass);
  }

  /** Seconds until one place frees up if nothing else arrives. */
  private retryAfter(request: ReservationRequest, usage: Usage, now: number): number {
    const longPeriodMs = LONG_LIMITS[request.queueClass]?.periodMs ?? WINDOW_MS;
    const freeAt = [
      usage.p2pQueueEmptyAt,
      ...[...usage.holds, ...usage.accountHolds].map((h) => h.expiresAt),
      ...usage.p2pStarts.map((t) => t + WINDOW_MS),
      ...[...usage.marketStarts, ...usage.accountStarts].flatMap((s) => [
        s.at + WINDOW_MS,
        s.at + longPeriodMs,
      ]),
    ]
      .filter((t) => t > now)
      .sort((a, b) => a - b)
      .find((t) => this.room(request, usage, t) > 0);
    return Math.max(1, Math.ceil(((freeAt ?? now + WINDOW_MS) - now) / 1000));
  }
}

/** Requests of the matching classes started within `periodMs` before `at`, plus held places. */
function countUsed(
  starts: readonly MarketStart[],
  holds: Usage['holds'],
  at: number,
  periodMs: number,
  counts: (c: MarketQueueClass) => boolean,
): number {
  return (
    starts.filter((s) => at - s.at < periodMs && counts(s.queueClass)).length +
    holds
      .filter((h) => h.expiresAt > at && counts(h.queueClass))
      .reduce((sum, h) => sum + h.count, 0)
  );
}
