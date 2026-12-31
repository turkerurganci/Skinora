import { logger as defaultLogger, type Logger } from '../logger.js';
import type { MarketReadAccount } from '../platform/MarketReadAccount.js';
import type { ReservedRead } from '../queue/CommunityReadQueue.js';
import { MarketReadAbandonedError } from '../queue/PriorityRateLimitedQueue.js';
import { SingleFlight } from '../queue/SingleFlight.js';
import { InventoryPageLimitError, type PagedInventoryFetcher } from './HttpInventoryFetcher.js';
import {
  buildInventoryResponse,
  classifyReadFailure,
  detectShortRead,
  INVENTORY_LANGUAGE,
  InventoryShortReadError,
  SteamUnavailableError,
  type InventoryFetchResult,
  type InventoryReadFailure,
  type InventoryResponse,
} from './InventoryService.js';

/**
 * T186 — a 200 without `total_inventory_count`: nothing says the list is whole,
 * and an incomplete one would close the seller's listings (05 §12.9). P2P still
 * accepts such an answer (02 §24.1).
 */
class InventoryTotalMissingError extends SteamUnavailableError {
  constructor() {
    super('Steam gave no total_inventory_count, so the list may not be whole');
    this.name = 'InventoryTotalMissingError';
  }
}

/**
 * An item came twice although as many different items as stated were sent: the
 * list changed while it was read, so an item missing from it proves nothing.
 */
class InventoryRepeatsItemError extends SteamUnavailableError {
  constructor() {
    super('Steam sent an item twice, so the list may not be whole');
    this.name = 'InventoryRepeatsItemError';
  }
}

/**
 * ⚠ PARA — the list with each item once. Rows must not be counted: an item on two pages
 * would stand in for one that was not sent. P2P still counts rows (02 §24.1).
 */
export function dropRepeatedItems(fetched: InventoryFetchResult): {
  distinct: InventoryFetchResult;
  repeated: boolean;
} {
  const seen = new Set<string>();
  const items = fetched.items.filter((item) => {
    const id = String(item.assetid ?? item.id);
    if (seen.has(id)) return false;
    seen.add(id);
    return true;
  });
  return { distinct: { ...fetched, items }, repeated: items.length < fetched.items.length };
}

/** Largest inventory a marketplace read follows; a longer one is unreadable (08 §11.2). */
export const MAX_MARKET_INVENTORY_PAGES = 10;

/**
 * How much of the stated total may be missing from a list Steam itself ended.
 * Measured: 2 of 269 (0.7 %); more than a tenth looks like a broken answer.
 */
export const MAX_MISSING_PERCENT = 10;

/**
 * A marketplace read. `complete: false`: every page was read and Steam still
 * sent fewer items than `totalCount`, its own total. An item in the list is
 * there; one that is not in it may be there too.
 */
export type MarketInventoryReadResult =
  | { visibility: 'PUBLIC'; inventory: InventoryResponse & { complete: boolean } }
  | InventoryReadFailure;

function judgeList(fetched: InventoryFetchResult): MarketInventoryReadResult {
  const total = fetched.totalInventoryCount;
  if (total == null) return { visibility: 'UNAVAILABLE', error: new InventoryTotalMissingError() };
  const { distinct, repeated } = dropRepeatedItems(fetched);
  const inventory = buildInventoryResponse(distinct.items);
  const short = detectShortRead(distinct);
  if (!short) {
    return repeated
      ? { visibility: 'UNAVAILABLE', error: new InventoryRepeatsItemError() }
      : { visibility: 'PUBLIC', inventory: { ...inventory, complete: true } };
  }
  // Also refuses 0 items: all of them are missing then.
  const fewMissing = (total - distinct.items.length) * 100 <= total * MAX_MISSING_PERCENT;
  return fetched.endedBySteam && fewMissing
    ? { visibility: 'PUBLIC', inventory: { ...inventory, totalCount: total, complete: false } }
    : { visibility: 'UNAVAILABLE', error: short };
}

export interface MarketInventoryServiceDeps {
  fetcher: PagedInventoryFetcher;
  /** T187 — the marketplace's own reading account, when there is one. */
  account?: MarketReadAccount;
  /** Pages requested by one read. */
  onPages?: (pages: number) => void;
  onTooLarge?: () => void;
  log?: Logger;
}

/**
 * T185 — a seller's public inventory for the marketplace (08 §11.2): one
 * request per page, each in its own queue slot, no retries, always live. The
 * result has the shape of {@link InventoryService}'s plus `complete`.
 *
 * The P2P cache is neither read nor written: P2P must give the same answer
 * whether the marketplace is on or off (02 §24.1). The backend keeps the
 * marketplace's own last read.
 *
 * T187 — a reservation may send the read to the marketplace's own Steam
 * account. Its complete list of items is used as it is; after anything else
 * (0 items included) the inventory is read anonymously, as without the account.
 * Its slightly short list is kept for the case that this read fails.
 */
export class MarketInventoryService {
  private readonly flights = new SingleFlight<MarketInventoryReadResult>();
  private readonly fetcher: PagedInventoryFetcher;
  private readonly account?: MarketReadAccount;
  private readonly onPages?: (pages: number) => void;
  private readonly onTooLarge?: () => void;
  private readonly log: Logger;

  constructor(deps: MarketInventoryServiceDeps) {
    this.fetcher = deps.fetcher;
    this.account = deps.account;
    this.onPages = deps.onPages;
    this.onTooLarge = deps.onTooLarge;
    this.log = deps.log ?? defaultLogger;
  }

  /** A read of the same account already running is joined; `read` then stays unused. */
  async read(
    steamId: string,
    read: ReservedRead,
    callerGone?: AbortSignal,
  ): Promise<MarketInventoryReadResult> {
    let used = false;
    try {
      const { value } = await this.flights.run(
        steamId,
        (signal) => {
          used = true;
          return this.readLive(steamId, read, signal);
        },
        callerGone,
      );
      return value;
    } catch (err) {
      return classifyReadFailure(err, steamId);
    } finally {
      // Also when the caller hung up before the joined read ended.
      if (!used) read.account?.giveBack();
    }
  }

  private async readLive(
    steamId: string,
    read: ReservedRead,
    signal: AbortSignal,
  ): Promise<MarketInventoryReadResult> {
    if (!read.account || !this.account) return this.readAnonymously(steamId, read, signal);
    const { queueClass, notAfter, release } = read.account;
    const answer = await this.account.read(steamId, queueClass, notAfter, signal);
    release();
    if (answer.ok) {
      this.onPages?.(answer.pages);
      this.log.info(
        { visibility: 'PUBLIC', pages: answer.pages, via: 'account' },
        'Marketplace inventory read',
      );
      return judgeList(answer.fetched);
    }
    if (answer.reason === 'abandoned') {
      return classifyReadFailure(new MarketReadAbandonedError('client_closed'), steamId);
    }
    const result = await this.readAnonymously(steamId, read, signal);
    if (answer.reason === 'incomplete') {
      // Steam states more items than it sends for some inventories, to anyone
      // who asks (measured 2026-12-28: 267 of 269).
      if (result.visibility === 'UNAVAILABLE' && answer.fetched) {
        const own = judgeList(answer.fetched);
        if (own.visibility === 'PUBLIC') {
          this.log.info(
            { visibility: 'PUBLIC', complete: false, via: 'account' },
            'Marketplace inventory read',
          );
          return own;
        }
      }
      const confirmed =
        result.visibility === 'PUBLIC'
          ? !result.inventory.complete
          : result.error instanceof InventoryShortReadError ||
            result.error instanceof InventoryRepeatsItemError;
      if (!confirmed) this.account.recordUnconfirmedAnswer();
    } else if (answer.reason === 'no_access' || answer.reason === 'empty') {
      const confirmed =
        result.visibility === 'PRIVATE' ||
        result.visibility === 'NO_INVENTORY' ||
        (answer.reason === 'empty' &&
          (result.visibility === 'PUBLIC'
            ? result.inventory.totalCount === 0
            : result.error instanceof InventoryTotalMissingError));
      if (!confirmed) this.account.recordUnconfirmedAnswer();
    }
    return result;
  }

  private async readAnonymously(
    steamId: string,
    read: ReservedRead,
    signal: AbortSignal,
  ): Promise<MarketInventoryReadResult> {
    let pages = 0;
    let result: MarketInventoryReadResult;
    try {
      const fetched = await this.fetcher.fetchPaged(
        steamId,
        INVENTORY_LANGUAGE,
        MAX_MARKET_INVENTORY_PAGES,
        (request, pageIndex) => {
          pages = pageIndex + 1;
          return read.run(request, { continuation: pageIndex > 0, signal });
        },
      );
      result = judgeList(fetched);
    } catch (err) {
      if (err instanceof InventoryPageLimitError) this.onTooLarge?.();
      result = classifyReadFailure(err, steamId);
    }
    this.onPages?.(pages);
    // No SteamID in marketplace log lines (05 §12.11).
    this.log.info(
      {
        visibility: result.visibility,
        pages,
        ...(result.visibility === 'PUBLIC'
          ? { complete: result.inventory.complete }
          : { code: result.error.code }),
      },
      'Marketplace inventory read',
    );
    return result;
  }
}
