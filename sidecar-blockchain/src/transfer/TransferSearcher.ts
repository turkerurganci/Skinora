import { SidecarError } from '../errors/SidecarError.js';
import { timedTronFetch } from '../metrics.js';
import { tronHex20 } from './TransferVerifier.js';

/**
 * T179 (⚠ PARA) — every successful token transfer from one account to one
 * recipient for exactly one amount since a moment, read from the chain. The
 * backend's retry tool asks before it opens a failed row again: TRON keeps no
 * signing journal, so an earlier attempt the row does not remember can only be
 * found here (07 §9.37, 08 §3.3b).
 *
 * Fail-closed: an answer that is not exactly shaped, an unreadable page and a
 * history longer than the page budget are errors, never "nothing found". The
 * solid head is read BEFORE the list, so the list covers at least everything
 * up to {@link SearchResult.solidBlockTimestampMs}. Read-only.
 *
 * The list is asked for without a contract (doğrulama tur 2, bulgu 1): the row
 * does not record which contract its token was at the time, and the setting may
 * have changed since. A transfer of any contract the service does not know as
 * its OTHER token counts as a match.
 */

export interface SearchRequest {
  readonly token: 'USDT' | 'USDC';
  /** Base58 account the tokens left. */
  readonly from: string;
  /** Base58 recipient. */
  readonly to: string;
  /** Raw token units (6 decimals applied). */
  readonly amountUnits: bigint;
  /** Unix ms; older transfers are not looked at. */
  readonly sinceMs: number;
}

export interface SearchMatch {
  readonly txHash: string;
  readonly blockTimestampMs: number;
}

export interface SearchResult {
  readonly matches: readonly SearchMatch[];
  /** Production time of the solid head the search is complete up to. */
  readonly solidBlockTimestampMs: number;
}

export interface SearcherDeps {
  readonly fullNodeUrl: string;
  readonly apiKey: string;
  readonly tokenContracts: { readonly USDT: string; readonly USDC: string };
  readonly client: {
    getNowSolidBlockHeader(): Promise<{ number: number; timestampMs: number | null }>;
  };
  readonly fetchFn?: typeof fetch;
  readonly maxPages?: number;
}

const PAGE_LIMIT = 200;
const DEFAULT_MAX_PAGES = 50;
const TX_ID = /^[0-9a-fA-F]{64}$/;
const UNSIGNED_INTEGER = /^\d+$/;

function unreadable(message: string): SidecarError {
  return new SidecarError(message, 'TRANSFER_SEARCH_UNREADABLE', true);
}

interface Page {
  readonly data: readonly unknown[];
  readonly fingerprint: string | null;
}

export class TransferSearcher {
  private readonly fetchFn: typeof fetch;
  private readonly maxPages: number;

  constructor(private readonly deps: SearcherDeps) {
    this.fetchFn = deps.fetchFn ?? fetch;
    this.maxPages = deps.maxPages ?? DEFAULT_MAX_PAGES;
  }

  async search(request: SearchRequest): Promise<SearchResult> {
    const contract20 = tronHex20(this.deps.tokenContracts[request.token]);
    const otherToken20 = tronHex20(
      this.deps.tokenContracts[request.token === 'USDT' ? 'USDC' : 'USDT'],
    );
    const from20 = tronHex20(request.from);
    const to20 = tronHex20(request.to);
    if (contract20 === null || from20 === null || to20 === null) {
      throw new SidecarError(
        'Token contract, sender or recipient is not a TRON address.',
        'INVALID_SEARCH_REQUEST',
        false,
      );
    }

    const head = await this.deps.client.getNowSolidBlockHeader();
    if (head.timestampMs === null) throw unreadable('The solid head carries no time.');

    const matches = new Map<string, SearchMatch>();
    let fingerprint: string | null = null;
    for (let pages = 1; ; pages++) {
      const page: Page = await this.readPage(request, fingerprint);
      for (const raw of page.data) {
        const match = this.matchOf(
          raw,
          contract20 === otherToken20 ? null : otherToken20,
          from20,
          to20,
          request.amountUnits,
        );
        if (match) matches.set(match.txHash, match);
      }
      fingerprint = page.fingerprint;
      if (fingerprint === null) break;
      if (pages >= this.maxPages) {
        throw unreadable(`The account's history is longer than ${this.maxPages} pages.`);
      }
    }
    return { matches: [...matches.values()], solidBlockTimestampMs: head.timestampMs };
  }

  private async readPage(request: SearchRequest, fingerprint: string | null): Promise<Page> {
    const params = new URLSearchParams({
      only_confirmed: 'true',
      only_from: 'true',
      min_timestamp: String(request.sinceMs),
      limit: String(PAGE_LIMIT),
    });
    if (fingerprint !== null) params.set('fingerprint', fingerprint);
    const headers: Record<string, string> = { accept: 'application/json' };
    if (this.deps.apiKey) headers['TRON-PRO-API-KEY'] = this.deps.apiKey;

    const response = await timedTronFetch(this.fetchFn, 'trc20.unfiltered')(
      `${this.deps.fullNodeUrl}/v1/accounts/${encodeURIComponent(request.from)}/transactions/trc20?${params.toString()}`,
      { headers },
    );
    if (!response.ok) throw unreadable(`The transfer list answered HTTP ${response.status}.`);
    const json = (await response.json()) as {
      success?: unknown;
      data?: unknown;
      meta?: { fingerprint?: unknown };
    } | null;
    if (!json || json.success !== true || !Array.isArray(json.data)) {
      throw unreadable('The transfer list is not a success answer with a list.');
    }
    const next = json.meta?.fingerprint;
    if (next !== undefined && next !== null && typeof next !== 'string') {
      throw unreadable('The transfer list has an unreadable page marker.');
    }
    return { data: json.data, fingerprint: next ? next : null };
  }

  /** The record as a match; null when it is another transfer; an error when it cannot be read. */
  private matchOf(
    raw: unknown,
    otherToken20: string | null,
    from20: string,
    to20: string,
    amountUnits: bigint,
  ): SearchMatch | null {
    const r = (raw ?? {}) as Record<string, unknown>;
    if (r.type === 'Approval') return null;
    const token = (r.token_info ?? {}) as Record<string, unknown>;
    const address = (value: unknown): string | null =>
      typeof value === 'string' ? tronHex20(value) : null;
    const from = address(r.from);
    const to = address(r.to);
    const contract = address(token.address);
    // Someone else's transfer is not ours to read further: a foreign token may
    // describe itself in any way.
    if (from !== null && to !== null && (from !== from20 || to !== to20)) return null;
    if (
      typeof r.transaction_id !== 'string' ||
      !TX_ID.test(r.transaction_id) ||
      typeof r.block_timestamp !== 'number' ||
      typeof r.value !== 'string' ||
      !UNSIGNED_INTEGER.test(r.value) ||
      from === null ||
      to === null ||
      contract === null
    ) {
      throw unreadable('A record of the transfer list cannot be read.');
    }
    if (contract === otherToken20) return null;
    if (BigInt(r.value) !== amountUnits) return null;
    return { txHash: r.transaction_id.toLowerCase(), blockTimestampMs: r.block_timestamp };
  }
}
