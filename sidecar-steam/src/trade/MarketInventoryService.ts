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
  type InventoryReadResult,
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

/** Largest inventory a marketplace read follows; a longer one is unreadable (08 §11.2). */
export const MAX_MARKET_INVENTORY_PAGES = 10;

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
 * result has the same shape as {@link InventoryService}'s.
 *
 * The P2P cache is neither read nor written: P2P must give the same answer
 * whether the marketplace is on or off (02 §24.1). The backend keeps the
 * marketplace's own last read.
 *
 * T187 — a reservation may send the read to the marketplace's own Steam
 * account. Its complete list of items is used as it is; after anything else
 * (0 items included) the inventory is read anonymously, as without the account.
 */
export class MarketInventoryService {
  private readonly flights = new SingleFlight<InventoryReadResult>();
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
  ): Promise<InventoryReadResult> {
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
  ): Promise<InventoryReadResult> {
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
      return { visibility: 'PUBLIC', inventory: buildInventoryResponse(answer.fetched.items) };
    }
    if (answer.reason === 'abandoned') {
      return classifyReadFailure(new MarketReadAbandonedError('client_closed'), steamId);
    }
    const result = await this.readAnonymously(steamId, read, signal);
    if (answer.reason === 'incomplete') {
      // Steam states more items than it sends for some inventories, to anyone
      // who asks (measured 2026-12-28: 267 of 269).
      const confirmed =
        result.visibility === 'UNAVAILABLE' && result.error instanceof InventoryShortReadError;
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
  ): Promise<InventoryReadResult> {
    let pages = 0;
    let result: InventoryReadResult;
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
      const unusable =
        fetched.totalInventoryCount == null
          ? new InventoryTotalMissingError()
          : detectShortRead(fetched);
      result = unusable
        ? { visibility: 'UNAVAILABLE', error: unusable }
        : { visibility: 'PUBLIC', inventory: buildInventoryResponse(fetched.items) };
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
        ...(result.visibility === 'PUBLIC' ? {} : { code: result.error.code }),
      },
      'Marketplace inventory read',
    );
    return result;
  }
}
