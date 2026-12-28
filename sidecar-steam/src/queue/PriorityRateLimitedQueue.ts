import type { TaskQueue } from './RateLimitedQueue.js';
import { queueClassRank, type MarketQueueClass, type SteamQueueClass } from './SteamQueueClass.js';

/** Why a marketplace read ended without an answer from Steam. */
export type MarketReadAbandonReason = 'deadline' | 'request_timeout' | 'client_closed';

const ABANDON_MESSAGES: Record<MarketReadAbandonReason, string> = {
  deadline: 'Steam read did not finish within its time limit',
  request_timeout: 'Steam did not answer the request in time',
  client_closed: 'the caller closed the connection',
};

/** A marketplace read that was dropped from the queue or cut off while running. */
export class MarketReadAbandonedError extends Error {
  constructor(public readonly reason: MarketReadAbandonReason) {
    super(ABANDON_MESSAGES[reason]);
    this.name = 'MarketReadAbandonedError';
  }
}

export interface MarketTaskOptions {
  queueClass: MarketQueueClass;
  /** Marketplace starts allowed per window, all marketplace classes together. */
  marketLimit: number;
  /** Later page of a read that has already started: not held back by `marketLimit`. */
  continuation?: boolean;
  /** Epoch ms after which the task is dropped, or cut off when running. */
  notAfter: number;
  /** Longest a single running task may hold the queue. */
  timeoutMs: number;
  /** Aborted when nobody waits for the result any more. */
  signal?: AbortSignal;
  /** Called at the moment the task is dispatched, before it runs. */
  onStart?: () => void;
}

interface P2pTask {
  run: () => Promise<void>;
}

interface MarketTask {
  options: MarketTaskOptions;
  run: () => Promise<void>;
}

export interface MarketStart {
  at: number;
  queueClass: MarketQueueClass;
}

export interface PriorityRateLimitedQueueOptions {
  maxRequests: number;
  windowMs: number;
  /** How long marketplace starts are remembered (class limits longer than the window). */
  marketHistoryMs?: number;
  /** Least time between the end of one task and the start of the next (T187; default none). */
  minGapMs?: number;
  onDepthChange?: (depth: number, queueClass: SteamQueueClass) => void;
}

/**
 * T185 — the serial rate-limited queue with a P2P lane and a marketplace lane
 * (08 §11.2).
 *
 * - P2P behaves as in `RateLimitedQueue`: FIFO, `maxRequests` per window, and
 *   only P2P tasks are counted against that budget.
 * - A marketplace task starts only when no P2P task is waiting, ALL starts in
 *   the window are below `maxRequests` and marketplace starts are below its own
 *   limit. One running marketplace task can therefore delay P2P by at most
 *   `timeoutMs`; it is cut off even if the work ignores its signal.
 */
export class PriorityRateLimitedQueue implements TaskQueue {
  private readonly p2p: P2pTask[] = [];
  private readonly market: MarketTask[] = [];
  private p2pStarts: number[] = [];
  private marketStarts: MarketStart[] = [];
  private processing = false;
  private wake: (() => void) | null = null;
  private readonly maxRequests: number;
  private readonly windowMs: number;
  private readonly marketHistoryMs: number;
  private readonly minGapMs: number;
  private lastFinishedAt = -Infinity;
  private readonly onDepthChange?: (depth: number, queueClass: SteamQueueClass) => void;

  constructor(options: PriorityRateLimitedQueueOptions) {
    this.maxRequests = options.maxRequests;
    this.windowMs = options.windowMs;
    this.marketHistoryMs = Math.max(options.marketHistoryMs ?? 0, options.windowMs);
    this.minGapMs = options.minGapMs ?? 0;
    this.onDepthChange = options.onDepthChange;
  }

  /** P2P lane. */
  enqueue<T>(fn: () => Promise<T>): Promise<T> {
    return new Promise<T>((resolve, reject) => {
      this.p2p.push({
        run: async () => {
          try {
            resolve(await fn());
          } catch (err) {
            reject(err);
          }
        },
      });
      this.onDepthChange?.(this.p2p.length, 'P2P');
      this.kick();
    });
  }

  /** Marketplace lane. Rejects with {@link MarketReadAbandonedError} when dropped or cut off. */
  enqueueMarket<T>(
    fn: (signal: AbortSignal) => Promise<T>,
    options: MarketTaskOptions,
  ): Promise<T> {
    return new Promise<T>((resolve, reject) => {
      if (options.signal?.aborted) {
        reject(new MarketReadAbandonedError('client_closed'));
        return;
      }
      if (Date.now() >= options.notAfter) {
        reject(new MarketReadAbandonedError('deadline'));
        return;
      }

      const controller = new AbortController();
      let timer: NodeJS.Timeout | undefined;
      let releaseQueue: (() => void) | null = null;

      const finish = (settle: () => void): void => {
        clearTimeout(timer);
        options.signal?.removeEventListener('abort', onCallerGone);
        settle();
        releaseQueue?.();
      };
      const abandon = (reason: MarketReadAbandonReason): void => {
        const waiting = this.market.indexOf(task);
        if (waiting >= 0) {
          this.market.splice(waiting, 1);
          this.publishMarketDepth(options.queueClass);
          this.wake?.();
        }
        controller.abort();
        finish(() => reject(new MarketReadAbandonedError(reason)));
      };
      const onCallerGone = (): void => abandon('client_closed');

      const task: MarketTask = {
        options,
        // Resolves when the work settles OR the task is cut off.
        run: () =>
          new Promise<void>((done) => {
            releaseQueue = done;
            clearTimeout(timer);
            const left = options.notAfter - Date.now();
            timer =
              left <= options.timeoutMs
                ? setTimeout(() => abandon('deadline'), left)
                : setTimeout(() => abandon('request_timeout'), options.timeoutMs);
            fn(controller.signal).then(
              (value) => finish(() => resolve(value)),
              (err: unknown) => finish(() => reject(err)),
            );
          }),
      };

      options.signal?.addEventListener('abort', onCallerGone);
      timer = setTimeout(() => abandon('deadline'), options.notAfter - Date.now());
      this.market.push(task);
      this.publishMarketDepth(options.queueClass);
      this.kick();
    });
  }

  /** Starts (all classes) inside the current window. */
  startsInWindow(now: number = Date.now()): number {
    return this.p2pStartTimes(now).length + this.marketStartsSince(now - this.windowMs).length;
  }

  /** P2P starts inside the current window. */
  p2pStartTimes(now: number = Date.now()): number[] {
    return this.p2pStarts.filter((t) => now - t < this.windowMs);
  }

  /** Marketplace starts strictly after `since` (epoch ms). */
  marketStartsSince(since: number): MarketStart[] {
    return this.marketStarts.filter((s) => s.at > since);
  }

  /**
   * When each waiting P2P task, and last a P2P task enqueued now, would be
   * dispatched — from the P2P window alone (run times are not known and not
   * counted).
   */
  estimatedP2pDispatchTimes(now: number = Date.now()): number[] {
    const starts = this.p2pStartTimes(now);
    const planned: number[] = [];
    let at = now;
    for (let i = 0; i <= this.p2p.length; i++) {
      const inWindow = starts.filter((t) => at - t < this.windowMs);
      if (inWindow.length >= this.maxRequests) {
        at = inWindow[inWindow.length - this.maxRequests] + this.windowMs;
      }
      starts.push(at);
      planned.push(at);
    }
    return planned;
  }

  private kick(): void {
    this.wake?.();
    void this.process();
  }

  private async process(): Promise<void> {
    if (this.processing) return;
    this.processing = true;
    while (this.p2p.length > 0 || this.market.length > 0) {
      const now = Date.now();
      const gapLeft = this.lastFinishedAt + this.minGapMs - now;
      if (this.minGapMs > 0 && gapLeft > 0) {
        await this.waitFor(gapLeft);
        continue;
      }
      this.p2pStarts = this.p2pStartTimes(now);
      this.marketStarts = this.marketStartsSince(now - this.marketHistoryMs);

      // P2P first, always. While a P2P task waits, no marketplace task starts.
      if (this.p2p.length > 0) {
        if (this.p2pStarts.length >= this.maxRequests) {
          await this.waitFor(this.p2pStarts[0] + this.windowMs - now + 10);
          continue;
        }
        const task = this.p2p.shift()!;
        this.onDepthChange?.(this.p2p.length, 'P2P');
        this.p2pStarts.push(now);
        await task.run();
        this.lastFinishedAt = Date.now();
        continue;
      }

      const next = this.nextStartableMarketTask(now);
      if (next === null) {
        await this.waitFor(this.msUntilAStartLeavesTheWindow(now));
        continue;
      }
      this.market.splice(this.market.indexOf(next), 1);
      this.publishMarketDepth(next.options.queueClass);
      this.marketStarts.push({ at: now, queueClass: next.options.queueClass });
      next.options.onStart?.();
      await next.run();
      this.lastFinishedAt = Date.now();
    }
    this.processing = false;
  }

  private nextStartableMarketTask(now: number): MarketTask | null {
    if (this.startsInWindow(now) >= this.maxRequests) return null;
    const marketInWindow = this.marketStartsSince(now - this.windowMs).length;
    let best: MarketTask | null = null;
    for (const task of this.market) {
      if (!task.options.continuation && marketInWindow >= task.options.marketLimit) continue;
      if (
        best === null ||
        queueClassRank(task.options.queueClass) < queueClassRank(best.options.queueClass)
      ) {
        best = task;
      }
    }
    return best;
  }

  private msUntilAStartLeavesTheWindow(now: number): number {
    const starts = [
      ...this.p2pStarts,
      ...this.marketStartsSince(now - this.windowMs).map((s) => s.at),
    ];
    return (starts.length > 0 ? Math.min(...starts) + this.windowMs - now : this.windowMs) + 10;
  }

  private publishMarketDepth(queueClass: MarketQueueClass): void {
    this.onDepthChange?.(
      this.market.filter((t) => t.options.queueClass === queueClass).length,
      queueClass,
    );
  }

  /** Sleeps, but wakes early when a task arrives or leaves. */
  private waitFor(ms: number): Promise<void> {
    return new Promise((resolve) => {
      const done = (): void => {
        clearTimeout(timer);
        this.wake = null;
        resolve();
      };
      const timer = setTimeout(done, ms);
      this.wake = done;
    });
  }
}
