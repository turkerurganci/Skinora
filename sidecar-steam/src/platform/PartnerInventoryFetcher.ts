import { logger as defaultLogger, type Logger } from '../logger.js';
import { PlatformRateLimitedError, PLATFORM_MAX_QUEUE_WAIT_MS } from './PlatformAccountQueue.js';
import type { PlatformHttpResponse } from './PlatformHttpClient.js';
import type { PlatformCookies } from './PlatformSession.js';

/**
 * T172g — reads a buyer's PARTNER inventory with the platform account's
 * session (contract `T172g_SIDECAR_SOZLESME` §1–§3; plan §2; 08 §2.4).
 *
 * <para>
 * `GET https://steamcommunity.com/tradeoffer/new/partnerinventory/?sessionid=&partner=&appid=730&contextid=16|2&token=`
 * — context 16 (trade-protected, invisible in the public inventory) then
 * context 2. Only GET; no offer is created or sent (PlatformHttpClient's
 * allowlist). Every page goes through the platform queue. No cache: every read
 * is fresh. Every request — each page and the repeat after a refresh — carries
 * the trade offer page as `Referer`; PlatformHttpClient derives it from this
 * URL's `partner` and `token` (T172h, `tradeOfferReferer.ts`).
 * </para>
 *
 * <para><b>Outcomes</b> (the backend reads `result` and the HTTP code together):</para>
 * <list>
 *   <item>`READ` — BOTH contexts read in full. `assets` per context = the keys of
 *   `rgInventory` ∪ the keys of `rgAssetProperties` (context 16 came back with
 *   an empty `rgInventory` and only `rgAssetProperties` — measurement
 *   2026-12-08). One context unreadable → the whole answer is UNREADABLE
 *   (no half READ).</item>
 *   <item>`INVALID_LINK` — only the measured shape: the answer text contains
 *   "Trade Offers can only be sent to friends". Mis-classifying the other way
 *   is the safe direction: an invalid link taken for "unreadable" waits;
 *   "unreadable" taken for an invalid link would ask the buyer for a new link
 *   for nothing.</item>
 *   <item>`UNREADABLE` — everything else: network error, 5xx, 429
 *   (`RATE_LIMITED`), session-less answer (`PLATFORM_SESSION_DOWN`), `success`
 *   not true, broken JSON, an `rgAssetProperties` shape not recognised, a
 *   private inventory (not measured), more than 10 pages.</item>
 * </list>
 *
 * <para>
 * A session-less answer (login redirect, 401/403, HTML instead of JSON)
 * refreshes the session ONCE and repeats that request ONCE (the session may
 * refuse the refresh while it backs off after rejected cookies — then the read
 * is UNREADABLE at once). A successful page tells the session Steam accepted
 * it. A 429 is never repeated (PlatformAccountQueue cools the account down).
 * </para>
 *
 * <para><b>Never logged / returned:</b> the trade token, the cookies.</para>
 */

export const PARTNER_INVENTORY_URL = 'https://steamcommunity.com/tradeoffer/new/partnerinventory/';
/** Read order (contract §2). */
export const PARTNER_CONTEXTS = [16, 2] as const;
export const MAX_PARTNER_PAGES = 10;
const CS2_APP_ID = 730;
/** The measured "no valid trade link" text (b32_partnerinventory measurement 1). */
export const INVALID_LINK_MARKER = 'Trade Offers can only be sent to friends';

export type UnreadableCode =
  | 'STEAM_UNAVAILABLE'
  | 'RATE_LIMITED'
  | 'PLATFORM_SESSION_DOWN'
  | 'PLATFORM_SESSION_NOT_CONFIGURED';

export interface PartnerAssetProperty {
  propertyId: number;
  name: string;
  intValue: string | null;
  floatValue: string | null;
  stringValue: string | null;
}

export interface PartnerAsset {
  assetId: string;
  assetProperties: PartnerAssetProperty[];
}

export interface PartnerContext {
  contextId: number;
  assets: PartnerAsset[];
}

export type PartnerInventoryResult =
  | { result: 'READ'; contexts: PartnerContext[] }
  | { result: 'INVALID_LINK'; code: 'TRADE_LINK_INVALID'; error: string }
  | { result: 'UNREADABLE'; code: UnreadableCode; error: string };

/** Metric label for one read (contract §5). */
export type PartnerReadMetric = 'read' | 'invalid_link' | 'unreadable' | 'rate_limited';

/** What the fetcher needs from the session (PlatformSession). */
export interface PartnerSession {
  readonly state: 'not_configured' | 'connecting' | 'up' | 'down';
  cookies(): PlatformCookies | null;
  refreshAfterRejection(): Promise<boolean>;
  recordRejectedAfterRefresh(): void;
  /** Steam answered a page with the session (ends a rejection streak). */
  recordPageAccepted(): void;
}

/** What the fetcher needs from the queue (PlatformAccountQueue). */
export interface PartnerQueue {
  run<T>(fn: () => Promise<T>, notAfter: number): Promise<T>;
  recordRateLimited(): void;
  recordAccepted(): void;
}

/** What the fetcher needs from the HTTP client (PlatformHttpClient). */
export interface PartnerHttpClient {
  request(method: string, url: string, cookies: PlatformCookies): Promise<PlatformHttpResponse>;
}

export interface PartnerInventoryReader {
  read(steamId: string, token: string): Promise<PartnerInventoryResult>;
}

export interface PartnerInventoryFetcherOptions {
  session: PartnerSession;
  queue: PartnerQueue;
  http: PartnerHttpClient;
  now?: () => number;
  maxQueueWaitMs?: number;
  onOutcome?: (result: PartnerReadMetric) => void;
  log?: Logger;
}

/** One request's failure, carried out of the page loop. */
class ReadFailure extends Error {
  constructor(readonly outcome: Exclude<PartnerInventoryResult, { result: 'READ' }>) {
    super(outcome.error);
  }
}

function unreadable(code: UnreadableCode, error: string): ReadFailure {
  return new ReadFailure({ result: 'UNREADABLE', code, error });
}

export class PartnerInventoryFetcher implements PartnerInventoryReader {
  private readonly session: PartnerSession;
  private readonly queue: PartnerQueue;
  private readonly http: PartnerHttpClient;
  private readonly now: () => number;
  private readonly maxQueueWaitMs: number;
  private readonly onOutcome?: (result: PartnerReadMetric) => void;
  private readonly log: Logger;

  constructor(options: PartnerInventoryFetcherOptions) {
    this.session = options.session;
    this.queue = options.queue;
    this.http = options.http;
    this.now = options.now ?? Date.now;
    this.maxQueueWaitMs = options.maxQueueWaitMs ?? PLATFORM_MAX_QUEUE_WAIT_MS;
    this.onOutcome = options.onOutcome;
    this.log = options.log ?? defaultLogger;
  }

  async read(steamId: string, token: string): Promise<PartnerInventoryResult> {
    const startedAt = this.now();
    let outcome: PartnerInventoryResult;
    let failedContext: number | null = null;
    if (this.session.state === 'not_configured') {
      outcome = {
        result: 'UNREADABLE',
        code: 'PLATFORM_SESSION_NOT_CONFIGURED',
        error: 'No platform Steam account is configured (DEPLOY_RUNBOOK "Platform Steam hesabı").',
      };
    } else {
      const notAfter = startedAt + this.maxQueueWaitMs;
      const contexts: PartnerContext[] = [];
      outcome = { result: 'READ', contexts };
      for (const contextId of PARTNER_CONTEXTS) {
        try {
          contexts.push(await this.readContext(steamId, token, contextId, notAfter));
        } catch (err) {
          if (!(err instanceof ReadFailure)) throw err;
          // One context unreadable → the whole answer (contract §2: no half READ).
          failedContext = contextId;
          outcome = err.outcome;
          break;
        }
      }
    }
    const metric: PartnerReadMetric =
      outcome.result === 'READ'
        ? 'read'
        : outcome.result === 'INVALID_LINK'
          ? 'invalid_link'
          : outcome.code === 'RATE_LIMITED'
            ? 'rate_limited'
            : 'unreadable';
    this.onOutcome?.(metric);
    this.log.info(
      {
        event: 'PARTNER_INVENTORY_READ',
        partnerSteamId: steamId,
        result: outcome.result,
        ...(outcome.result === 'READ'
          ? {
              assetCounts: Object.fromEntries(
                outcome.contexts.map((c) => [String(c.contextId), c.assets.length]),
              ),
            }
          : { code: outcome.code, failedContext }),
        durationMs: this.now() - startedAt,
      },
      'Partner inventory read (trade token and cookies are never logged)',
    );
    return outcome;
  }

  private async readContext(
    steamId: string,
    token: string,
    contextId: number,
    notAfter: number,
  ): Promise<PartnerContext> {
    const assets = new Map<string, PartnerAssetProperty[]>();
    let start: string | null = null;
    for (let page = 0; page < MAX_PARTNER_PAGES; page++) {
      const body = await this.fetchPage(steamId, token, contextId, start, notAfter);
      mergePage(body, assets);
      if (body.more !== true) {
        return {
          contextId,
          assets: [...assets.entries()].map(([assetId, assetProperties]) => ({
            assetId,
            assetProperties,
          })),
        };
      }
      const next = body.more_start;
      if (
        (typeof next !== 'number' && typeof next !== 'string') ||
        !/^[0-9]+$/.test(String(next))
      ) {
        throw unreadable('STEAM_UNAVAILABLE', 'Steam said more pages follow but gave no start');
      }
      start = String(next);
    }
    throw unreadable(
      'STEAM_UNAVAILABLE',
      `partner inventory context ${contextId} has more than ${MAX_PARTNER_PAGES} pages`,
    );
  }

  /**
   * The session refresh, waited for no longer than this read may still start a
   * request (T226). Past that moment the queue would refuse the repeat anyway,
   * and the backend stops listening at 30 s: the read answers UNREADABLE while
   * the refresh runs on for the next one.
   */
  private async refreshSession(notAfter: number): Promise<boolean> {
    let timer: NodeJS.Timeout | undefined;
    const outOfTime = new Promise<boolean>((resolve) => {
      timer = setTimeout(() => resolve(false), Math.max(0, notAfter - this.now()));
    });
    try {
      return await Promise.race([this.session.refreshAfterRejection(), outOfTime]);
    } finally {
      clearTimeout(timer);
    }
  }

  /** One page, with the single session refresh + repeat; returns the parsed JSON body. */
  private async fetchPage(
    steamId: string,
    token: string,
    contextId: number,
    start: string | null,
    notAfter: number,
  ): Promise<PartnerPageBody> {
    for (let attempt = 1; attempt <= 2; attempt++) {
      const cookies = this.session.cookies();
      if (cookies === null) {
        throw unreadable('PLATFORM_SESSION_DOWN', 'The platform Steam session is not up.');
      }
      const url = new URL(PARTNER_INVENTORY_URL);
      url.searchParams.set('sessionid', cookies.sessionId);
      url.searchParams.set('partner', steamId);
      url.searchParams.set('appid', String(CS2_APP_ID));
      url.searchParams.set('contextid', String(contextId));
      url.searchParams.set('token', token);
      if (start !== null) url.searchParams.set('start', start);

      let response: PlatformHttpResponse;
      try {
        response = await this.queue.run(
          () => this.http.request('GET', url.toString(), cookies),
          notAfter,
        );
      } catch (err) {
        if (err instanceof PlatformRateLimitedError) throw unreadable('RATE_LIMITED', err.message);
        if (isProgrammingError(err)) throw err;
        throw unreadable('STEAM_UNAVAILABLE', 'Steam could not be reached');
      }

      if (response.status === 429) {
        // Never repeated: the account cools down (PlatformAccountQueue).
        this.queue.recordRateLimited();
        throw unreadable('RATE_LIMITED', 'Steam answered 429 to the platform account');
      }
      this.queue.recordAccepted();

      // A successful JSON page first: the marker text below must not be
      // matched inside item data (a name tag can carry any text).
      const page = successfulPage(response);
      if (page !== null) {
        this.session.recordPageAccepted();
        return page;
      }

      if (response.body.includes(INVALID_LINK_MARKER)) {
        throw new ReadFailure({
          result: 'INVALID_LINK',
          code: 'TRADE_LINK_INVALID',
          error: "Steam refused the buyer's trade link (the link was renewed or is wrong).",
        });
      }

      if (isSessionless(response)) {
        if (attempt === 1 && (await this.refreshSession(notAfter))) continue;
        if (attempt === 2) this.session.recordRejectedAfterRefresh();
        throw unreadable(
          'PLATFORM_SESSION_DOWN',
          'Steam answered as if the platform account were not logged in.',
        );
      }

      if (response.status < 200 || response.status >= 300) {
        throw unreadable('STEAM_UNAVAILABLE', `Steam answered HTTP ${response.status}`);
      }

      const parsed = parseJsonObject(response.body);
      if (parsed === null) {
        throw unreadable(
          'STEAM_UNAVAILABLE',
          'Steam answered with a body that is not a JSON object',
        );
      }
      throw unreadable('STEAM_UNAVAILABLE', 'Steam answered success != true');
    }
    // Unreachable: attempt 2 always returns or throws.
    throw unreadable('PLATFORM_SESSION_DOWN', 'The platform Steam session could not be renewed.');
  }
}

/** The parts of a partnerinventory page this reader looks at. */
interface PartnerPageBody {
  success?: unknown;
  rgInventory?: unknown;
  rgAssetProperties?: unknown;
  more?: unknown;
  more_start?: unknown;
}

const ASSET_ID = /^[0-9]+$/;

function parseJsonObject(text: string): Record<string, unknown> | null {
  try {
    const parsed: unknown = JSON.parse(text);
    return parsed !== null && typeof parsed === 'object' && !Array.isArray(parsed)
      ? (parsed as Record<string, unknown>)
      : null;
  } catch {
    return null;
  }
}

/** A 2xx JSON object with `success: true` (strictly), else null. */
function successfulPage(response: PlatformHttpResponse): PartnerPageBody | null {
  if (response.status < 200 || response.status >= 300) return null;
  const parsed = parseJsonObject(response.body);
  return parsed !== null && parsed.success === true ? (parsed as PartnerPageBody) : null;
}

/**
 * Login redirect, 401/403, or HTML where JSON was asked for — these are the
 * shapes a logged-out steamcommunity.com answer can take, all read the same way.
 *
 * <para>
 * T172h — why a 401 still means "no session": measured 2026-12-09, Steam
 * answers a session-less request AND a request without the trade offer page
 * Referer with the same 401 `{"success":false,"error":"missing required
 * parameter"}` — the answer alone cannot tell them apart. The Referer is sent
 * on EVERY request (PlatformHttpClient refuses to send a partnerinventory
 * request it cannot build one for), so the "missing Referer" cause is ruled
 * out in code and a 401 is read as a lost session (refresh + one repeat, then
 * a rejected cookie set). The redirect / 403 / HTML shapes are still not
 * measured (plan §10 item 5).
 * </para>
 * <para>
 * A stale or wrong trade token does not produce that 401 (T172h validation
 * round 2, S4-3; evidence `t172h_stale_token_read_2026-12-09.md`): with a
 * non-matching 8-character token in the query AND the Referer, Steam answered
 * 200 with the same body as the real token — this endpoint does not check the
 * token's value. So one buyer's stale link cannot count a cookie set as
 * rejected. Not measured: other partner accounts (only platform C → A) and a
 * future change on Steam's side (a missing token never leaves: no Referer).
 * </para>
 */
function isSessionless(response: PlatformHttpResponse): boolean {
  if (response.status === 401 || response.status === 403) return true;
  if (response.status >= 300 && response.status < 400) return true;
  if (response.status >= 200 && response.status < 300) {
    if (response.contentType.toLowerCase().includes('text/html')) return true;
    if (response.body.trimStart().startsWith('<')) return true;
  }
  return false;
}

/** Allowlist breaches and other bugs are not "Steam unavailable" — they propagate (500). */
function isProgrammingError(err: unknown): boolean {
  return err instanceof Error && err.name === 'PlatformRequestNotAllowedError';
}

/** Adds one page's assets (rgInventory keys ∪ rgAssetProperties keys) to `assets`. */
function mergePage(body: PartnerPageBody, assets: Map<string, PartnerAssetProperty[]>): void {
  // Both measured answers carried `rgInventory` (empty `[]` included); a
  // "success" page without it is a shape nobody has seen — not an empty read.
  if (body.rgInventory === undefined) {
    throw unreadable('STEAM_UNAVAILABLE', 'Steam answered without rgInventory');
  }
  for (const assetId of collectionKeys(body.rgInventory, 'rgInventory')) {
    if (!assets.has(assetId)) assets.set(assetId, []);
  }
  const props = body.rgAssetProperties;
  if (props === undefined || props === null || (Array.isArray(props) && props.length === 0)) {
    return;
  }
  if (typeof props !== 'object' || Array.isArray(props)) {
    throw unreadable('STEAM_UNAVAILABLE', 'rgAssetProperties has an unrecognised shape');
  }
  for (const [assetId, raw] of Object.entries(props as Record<string, unknown>)) {
    if (!ASSET_ID.test(assetId)) {
      throw unreadable('STEAM_UNAVAILABLE', 'rgAssetProperties has a key that is not an asset id');
    }
    assets.set(assetId, parseProperties(raw));
  }
}

/** Keys of an `rgInventory`-style map; `[]` (Steam's empty value) is an empty map. */
function collectionKeys(value: unknown, field: string): string[] {
  if (Array.isArray(value)) {
    if (value.length === 0) return [];
    throw unreadable('STEAM_UNAVAILABLE', `${field} has an unrecognised shape`);
  }
  if (value === null || typeof value !== 'object') {
    throw unreadable('STEAM_UNAVAILABLE', `${field} has an unrecognised shape`);
  }
  const keys = Object.keys(value);
  if (keys.some((k) => !ASSET_ID.test(k))) {
    throw unreadable('STEAM_UNAVAILABLE', `${field} has a key that is not an asset id`);
  }
  return keys;
}

interface RawProperty {
  propertyid?: unknown;
  name?: unknown;
  int_value?: unknown;
  float_value?: unknown;
  string_value?: unknown;
}

/**
 * One asset's properties. Accepted shapes (contract §2 — not fully measured):
 * `[{propertyid, int_value|float_value|string_value, name?}]` or
 * `{asset_properties: [...]}`. Anything else → UNREADABLE, never a guessed READ.
 * Values stay strings: the certificate is hex and the wear text is never used
 * for a decision (the backend decodes the certificate's float32 bits).
 */
function parseProperties(raw: unknown): PartnerAssetProperty[] {
  let entries: unknown = raw;
  if (entries !== null && typeof entries === 'object' && !Array.isArray(entries)) {
    entries = (entries as { asset_properties?: unknown }).asset_properties;
  }
  if (!Array.isArray(entries)) {
    throw unreadable('STEAM_UNAVAILABLE', 'rgAssetProperties entry has an unrecognised shape');
  }
  return entries.map((entry: unknown) => {
    if (entry === null || typeof entry !== 'object' || Array.isArray(entry)) {
      throw unreadable('STEAM_UNAVAILABLE', 'asset property has an unrecognised shape');
    }
    const p = entry as RawProperty;
    const propertyId =
      typeof p.propertyid === 'number'
        ? p.propertyid
        : typeof p.propertyid === 'string' && /^[0-9]+$/.test(p.propertyid)
          ? Number(p.propertyid)
          : NaN;
    if (!Number.isSafeInteger(propertyId)) {
      throw unreadable('STEAM_UNAVAILABLE', 'asset property has no numeric propertyid');
    }
    return {
      propertyId,
      name: typeof p.name === 'string' ? p.name : '',
      intValue: scalar(p.int_value),
      floatValue: scalar(p.float_value),
      stringValue: scalar(p.string_value),
    };
  });
}

function scalar(value: unknown): string | null {
  if (value === undefined || value === null) return null;
  if (typeof value === 'string' || typeof value === 'number') return String(value);
  throw unreadable('STEAM_UNAVAILABLE', 'asset property value has an unrecognised type');
}
