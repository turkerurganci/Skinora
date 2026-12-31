import { logger as defaultLogger, type Logger } from '../logger.js';
import type { MarketQueueClass } from '../queue/SteamQueueClass.js';
import { MarketReadAbandonedError } from '../queue/PriorityRateLimitedQueue.js';
import {
  HttpInventoryFetcher,
  INVENTORY_PAGE_SIZE,
  InventoryPageLimitError,
} from '../trade/HttpInventoryFetcher.js';
import {
  detectShortRead,
  INVENTORY_LANGUAGE,
  type InventoryFetchResult,
} from '../trade/InventoryService.js';
import { dropRepeatedItems } from '../trade/MarketInventoryService.js';
import { PlatformAccountQueue, PlatformRateLimitedError } from './PlatformAccountQueue.js';
import type { PartnerHttpClient, PartnerSession } from './PartnerInventoryFetcher.js';
import type { PlatformHttpResponse } from './PlatformHttpClient.js';
import { PlatformSession, type PlatformSessionOptions } from './PlatformSession.js';

/**
 * T187 — the marketplace's own Steam account (08 §11.2 "ikinci okuma hesabı").
 *
 * It reads sellers' inventories (`GET /inventory/{steamId}/730/2`) for buy,
 * approve, publish and background. It has its own session, queue and cool-down
 * and shares nothing with the platform account, which keeps delivery,
 * settlement and payment verification to itself.
 *
 * Only a complete inventory with items in it counts as an answer here.
 * Everything else ends as `ok: false` and the caller reads anonymously instead
 * (a short list is handed on with it, for the case that this read fails)
 * — also Steam's "private" / "no inventory" / "empty" shapes, whose meaning was
 * measured only for anonymous requests.
 */

/** Measured 2026-12-27: a request within 2 s of a successful read got a 500. */
export const MARKET_ACCOUNT_GAP_MS = 3_000;
export const MARKET_ACCOUNT_COOLDOWN_SECONDS = 60;
/** Larger inventories do not fit into the time limit with 3 s between pages. */
export const MAX_ACCOUNT_PAGES = 3;
/** Reads in a row that failed without a 429 before the account cools down. */
export const FAILURES_UNTIL_COOLDOWN = 3;

/**
 * Longest one login of the account may take. No read waits for it: a read
 * leaves at its own limit, and none is given to the account meanwhile.
 */
export const MARKET_LOGIN_TIMEOUT_MS = 30_000;

/**
 * Reads that may be promised at the same time, so that each still fits into
 * its operation's 20 seconds. The third place is the seller approval's alone;
 * background reads only use an idle account.
 */
const MAX_OUTSTANDING: Readonly<Record<MarketQueueClass, number>> = {
  MARKET_VERIFY: 0,
  MARKET_APPROVE: 3,
  MARKET_BUY: 2,
  MARKET_PUBLISH: 2,
  MARKET_BACKGROUND: 1,
};

export type AccountReadFailureReason =
  | 'rate_limited'
  | 'session_down'
  | 'server_error'
  | 'no_access'
  | 'empty'
  | 'incomplete'
  | 'too_large'
  | 'busy'
  | 'abandoned'
  | 'error';

export type AccountReadResult =
  | { ok: true; fetched: InventoryFetchResult; pages: number }
  /** `fetched`: the list Steam gave, set for `incomplete`. */
  | { ok: false; reason: AccountReadFailureReason; fetched?: InventoryFetchResult };

export type AccountHold =
  | { status: 'HELD'; release: () => void }
  | { status: 'FULL'; retryAfterSeconds: number }
  | { status: 'UNAVAILABLE' };

class AccountReadFailure extends Error {
  constructor(
    readonly reason: AccountReadFailureReason,
    readonly fetched?: InventoryFetchResult,
  ) {
    super(`marketplace account read failed: ${reason}`);
    this.name = 'AccountReadFailure';
  }
}

/** What the account needs from its session (PlatformSession). */
export interface MarketSession extends PartnerSession {
  /** True while a login is under way. */
  readonly refreshing: boolean;
}

/** The account's session: PlatformSession with a limit on each login. */
export function createMarketSession(
  options: Omit<PlatformSessionOptions, 'loginTimeoutMs'>,
): PlatformSession {
  return new PlatformSession({ ...options, loginTimeoutMs: MARKET_LOGIN_TIMEOUT_MS });
}

export interface MarketReadAccountOptions {
  session: MarketSession;
  http: PartnerHttpClient;
  /** The account's own SteamID64: its own inventory is read anonymously. Never logged. */
  ownSteamId: string;
  onOutcome?: (queueClass: MarketQueueClass, result: 'read' | AccountReadFailureReason) => void;
  onDepthChange?: (depth: number, queueClass?: MarketQueueClass) => void;
  log?: Logger;
}

export class MarketReadAccount {
  private readonly session: MarketSession;
  private readonly http: PartnerHttpClient;
  private readonly ownSteamId: string;
  private readonly onOutcome?: MarketReadAccountOptions['onOutcome'];
  private readonly log: Logger;
  private readonly queue: PlatformAccountQueue;
  private readonly fetcher: HttpInventoryFetcher;
  private readonly holds = new Set<{ expiresAt: number }>();
  private failuresInARow = 0;

  constructor(options: MarketReadAccountOptions) {
    this.session = options.session;
    this.http = options.http;
    this.ownSteamId = options.ownSteamId;
    this.onOutcome = options.onOutcome;
    this.log = options.log ?? defaultLogger;
    const perMinute = 60_000 / MARKET_ACCOUNT_GAP_MS;
    this.queue = new PlatformAccountQueue({
      requestsPerMinute: perMinute,
      marketRequestsPerMinute: perMinute,
      minGapMs: MARKET_ACCOUNT_GAP_MS,
      cooldownSeconds: MARKET_ACCOUNT_COOLDOWN_SECONDS,
      onDepthChange: options.onDepthChange,
    });
    // Pages are parsed and joined exactly as in the anonymous read.
    this.fetcher = new HttpInventoryFetcher({
      fetchImpl: ((url: string, init?: RequestInit) =>
        this.fetchPage(url, init?.signal ?? undefined)) as unknown as typeof fetch,
      log: this.log,
    });
  }

  cooldownRemainingSeconds(): number {
    return this.queue.cooldownRemainingSeconds();
  }

  /** Promises one read of `steamId` until `expiresAt` (epoch ms). Sends nothing. */
  tryHold(steamId: string, queueClass: MarketQueueClass, expiresAt: number): AccountHold {
    if (
      MAX_OUTSTANDING[queueClass] === 0 ||
      steamId === this.ownSteamId ||
      this.queue.cooldownRemainingSeconds() > 0 ||
      this.session.refreshing ||
      // Also null while the session is down; not null for its one probe read.
      this.session.cookies() === null
    ) {
      return { status: 'UNAVAILABLE' };
    }
    const now = Date.now();
    for (const hold of this.holds) if (hold.expiresAt <= now) this.holds.delete(hold);
    if (this.holds.size >= MAX_OUTSTANDING[queueClass]) {
      return { status: 'FULL', retryAfterSeconds: Math.ceil(MARKET_ACCOUNT_GAP_MS / 1000) };
    }
    const hold = { expiresAt };
    this.holds.add(hold);
    return { status: 'HELD', release: () => void this.holds.delete(hold) };
  }

  /** Never throws: a failure tells the caller to read anonymously. */
  async read(
    steamId: string,
    queueClass: MarketQueueClass,
    notAfter: number,
    signal: AbortSignal,
  ): Promise<AccountReadResult> {
    let pages = 0;
    let result: AccountReadResult;
    try {
      const fetched = await this.fetcher.fetchPaged(
        steamId,
        INVENTORY_LANGUAGE,
        MAX_ACCOUNT_PAGES,
        (request, pageIndex) => {
          pages = pageIndex + 1;
          return this.runPage(request, queueClass, notAfter, signal);
        },
      );
      if (detectShortRead(fetched)) throw new AccountReadFailure('incomplete', fetched);
      // "Empty" would close all of a seller's listings (05 §12.9).
      if (fetched.items.length === 0 || fetched.totalInventoryCount == null) {
        throw new AccountReadFailure('empty');
      }
      if (dropRepeatedItems(fetched).repeated) throw new AccountReadFailure('incomplete', fetched);
      this.failuresInARow = 0;
      this.queue.recordAccepted();
      result = { ok: true, fetched, pages };
    } catch (err) {
      const reason = failureReason(err, signal);
      if (reason === 'server_error' || reason === 'error') this.recordFailure();
      result = {
        ok: false,
        reason,
        fetched: err instanceof AccountReadFailure ? err.fetched : undefined,
      };
    }
    this.onOutcome?.(queueClass, result.ok ? 'read' : result.reason);
    if (!result.ok) {
      // Neither the seller's nor the account's SteamID (05 §12.11, 08 §11.2).
      this.log.warn(
        { event: 'MARKET_ACCOUNT_READ_FAILED', queueClass, reason: result.reason },
        'Marketplace account could not read the inventory — reading anonymously',
      );
    }
    return result;
  }

  /**
   * The account got no items or too few (`no_access`, `empty`, `incomplete`)
   * and the anonymous read did not say the same: the account, not the
   * inventory, is the likely cause.
   */
  recordUnconfirmedAnswer(): void {
    this.recordFailure();
  }

  private recordFailure(): void {
    this.failuresInARow += 1;
    // The same growing pause as after a 429.
    if (this.failuresInARow >= FAILURES_UNTIL_COOLDOWN) this.queue.recordRateLimited();
  }

  /**
   * One page. A 5xx is repeated once; a session-less answer refreshes the
   * session and is repeated once. The queue keeps the 3 s before the repeat.
   */
  private async runPage<T>(
    request: (signal: AbortSignal) => Promise<T>,
    queueClass: MarketQueueClass,
    notAfter: number,
    callerSignal: AbortSignal,
  ): Promise<T> {
    let refreshed = false;
    for (let attempt = 1; ; attempt++) {
      let sent = false;
      try {
        return await this.queue.run(
          (signal) => {
            sent = true;
            return request(signal ?? callerSignal);
          },
          notAfter,
          queueClass,
          callerSignal,
        );
      } catch (err) {
        const sessionless =
          sent && err instanceof AccountReadFailure && err.reason === 'session_down';
        if (attempt === 1) {
          if (err instanceof AccountReadFailure && err.reason === 'server_error') continue;
          if (sessionless && (await this.refreshSession(notAfter, callerSignal))) {
            refreshed = true;
            continue;
          }
        } else if (sessionless && refreshed) {
          this.session.recordRejectedAfterRefresh();
        }
        throw err;
      }
    }
  }

  /** False also when the read's time is up or its caller left; the login goes on without it. */
  private refreshSession(notAfter: number, callerSignal: AbortSignal): Promise<boolean> {
    const left = notAfter - Date.now();
    if (left <= 0 || callerSignal.aborted) return Promise.resolve(false);
    return new Promise((resolve) => {
      const finish = (refreshed: boolean): void => {
        clearTimeout(timer);
        callerSignal.removeEventListener('abort', giveUp);
        resolve(refreshed);
      };
      const giveUp = (): void => finish(false);
      const timer = setTimeout(giveUp, left);
      callerSignal.addEventListener('abort', giveUp);
      this.session.refreshAfterRejection().then(finish, giveUp);
    });
  }

  /** The `fetch` behind the page reader: hands on complete JSON pages, throws on the rest. */
  private async fetchPage(url: string, signal?: AbortSignal): Promise<Response> {
    const cookies = this.session.cookies();
    if (cookies === null) throw new AccountReadFailure('session_down');
    const response = await this.http.request('GET', url, cookies, signal);
    if (response.status === 429) {
      this.queue.recordRateLimited();
      throw new AccountReadFailure('rate_limited');
    }
    const refusal = refusalReason(response);
    if (refusal !== null) throw new AccountReadFailure(refusal);
    const page = parsePage(response.body);
    if (page === null) throw new AccountReadFailure('error');
    this.session.recordPageAccepted();
    if (Number(page.total_inventory_count) > MAX_ACCOUNT_PAGES * INVENTORY_PAGE_SIZE) {
      throw new AccountReadFailure('too_large');
    }
    return { ok: true, status: 200, json: async () => page } as unknown as Response;
  }
}

function refusalReason(response: PlatformHttpResponse): AccountReadFailureReason | null {
  const { status } = response;
  const body = response.body.trim();
  if (status >= 500) return 'server_error';
  if (status === 401 || status === 403) {
    return body === '' || body === 'null' ? 'no_access' : 'session_down';
  }
  if (status >= 300 && status < 400) return 'session_down';
  if (status < 200 || status >= 300) return 'error';
  const html = response.contentType.toLowerCase().includes('text/html') || body.startsWith('<');
  return html ? 'session_down' : null;
}

interface InventoryPage {
  success?: unknown;
  total_inventory_count?: unknown;
}

function parsePage(body: string): InventoryPage | null {
  try {
    const parsed = JSON.parse(body) as InventoryPage | null;
    return parsed !== null && typeof parsed === 'object' && parsed.success ? parsed : null;
  } catch {
    return null;
  }
}

function failureReason(err: unknown, signal: AbortSignal): AccountReadFailureReason {
  if (signal.aborted) return 'abandoned';
  if (err instanceof AccountReadFailure) return err.reason;
  if (err instanceof InventoryPageLimitError) return 'too_large';
  if (err instanceof PlatformRateLimitedError) return 'busy';
  if (err instanceof MarketReadAbandonedError && err.reason === 'client_closed') return 'abandoned';
  return 'error';
}
