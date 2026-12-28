import type { PlatformCookies } from './PlatformSession.js';
import { tradeOfferPageReferer } from './tradeOfferReferer.js';
import { withSteamRequestHeaders } from '../steamRequestHeaders.js';

/**
 * T172g — the ONLY HTTP client that carries the platform account's session
 * cookies (plan §2 "Teklif gönderme yolunun olmadığının testi", acceptance
 * criterion 2: no offer is ever created or sent).
 *
 * <para>
 * Every request is checked against {@link PLATFORM_REQUEST_ALLOWLIST} BEFORE
 * anything leaves the process: one method (`GET`), one origin
 * (`https://steamcommunity.com`), one path
 * (`/tradeoffer/new/partnerinventory/`). Anything else — the offer-sending
 * endpoint, `/tradeoffer/<id>/cancel`, another host — is a
 * programming error and throws {@link PlatformRequestNotAllowedError}; it is
 * never sent. The trade offer page itself (`/tradeoffer/new/`) is NOT on the
 * list and is never loaded.
 * </para>
 *
 * <para>
 * T172h — every partnerinventory request carries the trade offer page as its
 * `Referer` (`tradeOfferReferer.ts`; measured 2026-12-09: without it Steam
 * answers 401 "missing required parameter"; the 2026-12-08 browser
 * measurements had it because they ran from the page). The Referer is derived
 * HERE, from the partner and token of the very URL being sent, so it cannot
 * drift from the query, every page and every repeat carries it, and no caller
 * can name another page. A partnerinventory URL without a valid partner or
 * token is refused before sending (that request would come back 401 and be
 * counted as a lost session). The Referer goes to steamcommunity.com only (the
 * origin is pinned) and is never logged.
 * </para>
 *
 * <para>
 * The anonymous `steamcommunity` instance (trade/InventoryService.ts) never
 * receives these cookies — that library has write methods (accept/decline
 * offers, profile edits) a logged-in instance could reach.
 * </para>
 */

export interface AllowedPlatformRequest {
  readonly method: 'GET';
  readonly origin: string;
  /** The exact path, or a pattern that matches the whole path (T187). */
  readonly path: string | RegExp;
}

export const PLATFORM_REQUEST_ALLOWLIST: readonly AllowedPlatformRequest[] = Object.freeze([
  Object.freeze({
    method: 'GET',
    origin: 'https://steamcommunity.com',
    path: '/tradeoffer/new/partnerinventory/',
  } as const),
]);

/** `/inventory/<SteamID64>/730/2` — a CS2 inventory; group 1 is its owner. */
const INVENTORY_PATH = /^\/inventory\/(7656119[0-9]{10})\/730\/2$/;

/**
 * T187 — the marketplace's reading account: public CS2 inventories and nothing
 * else. Not the partner inventory either: that read stays with the platform
 * account (08 §11.2). Neither list contains an offer endpoint.
 */
export const MARKET_ACCOUNT_REQUEST_ALLOWLIST: readonly AllowedPlatformRequest[] = Object.freeze([
  Object.freeze({
    method: 'GET',
    origin: 'https://steamcommunity.com',
    path: INVENTORY_PATH,
  } as const),
]);

export class PlatformRequestNotAllowedError extends Error {
  constructor(
    method: string,
    path: string,
    reason = 'is not on the read-only allowlist ' +
      '(the platform account only reads partner inventories — 08 §2.4)',
  ) {
    super(`Platform session request refused: ${method} ${path} ${reason}.`);
    this.name = 'PlatformRequestNotAllowedError';
  }
}

const PARTNER_INVENTORY_PATH = '/tradeoffer/new/partnerinventory/';

/**
 * The headers of one allowed request. A partnerinventory request gets the
 * trade offer page Referer or is refused (T172h).
 */
function requestHeaders(
  method: string,
  url: URL,
  cookies: PlatformCookies,
): Record<string, string> {
  const headers: Record<string, string> = {
    Accept: 'application/json, text/javascript, */*; q=0.01',
    Cookie: `sessionid=${cookies.sessionId}; steamLoginSecure=${cookies.steamLoginSecure}`,
  };
  if (url.pathname === PARTNER_INVENTORY_PATH) {
    const referer = tradeOfferPageReferer(
      url.searchParams.get('partner'),
      url.searchParams.get('token'),
    );
    if (referer === null) {
      // The query is not echoed: it carries the trade token.
      throw new PlatformRequestNotAllowedError(
        method,
        `${url.origin}${url.pathname}`,
        'has no valid partner SteamID64 and trade token to build the trade offer page Referer from',
      );
    }
    headers.Referer = referer;
  }
  const inventoryOwner = INVENTORY_PATH.exec(url.pathname)?.[1];
  if (inventoryOwner !== undefined) {
    headers.Referer = `${url.origin}/profiles/${inventoryOwner}/inventory`;
  }
  // T172q — Accept-Language: en-US (steamRequestHeaders.ts; 2026-12-18 the
  // server IP got RATE_LIMITED here while it sent undici's `*`).
  return withSteamRequestHeaders(headers);
}

/** Throws unless `method url` is on the allowlist; returns the parsed URL. */
export function assertPlatformRequestAllowed(
  method: string,
  url: string,
  allowlist: readonly AllowedPlatformRequest[] = PLATFORM_REQUEST_ALLOWLIST,
): URL {
  let parsed: URL;
  try {
    parsed = new URL(url);
  } catch {
    throw new PlatformRequestNotAllowedError(method, '(not a URL)');
  }
  const allowed = allowlist.some(
    (entry) =>
      entry.method === method &&
      entry.origin === parsed.origin &&
      (typeof entry.path === 'string'
        ? entry.path === parsed.pathname
        : entry.path.test(parsed.pathname)),
  );
  if (!allowed || parsed.username !== '' || parsed.password !== '') {
    // The query is not echoed: it carries the trade token.
    throw new PlatformRequestNotAllowedError(method, `${parsed.origin}${parsed.pathname}`);
  }
  return parsed;
}

export interface PlatformHttpResponse {
  readonly status: number;
  /** `Location` of a redirect (redirects are not followed). */
  readonly location: string | null;
  readonly contentType: string;
  readonly body: string;
}

export interface PlatformHttpClientOptions {
  fetchImpl?: typeof fetch;
  timeoutMs?: number;
  allowlist?: readonly AllowedPlatformRequest[];
}

/** Per-request ceiling; keeps one read inside the backend's 30 s client timeout. */
export const PLATFORM_REQUEST_TIMEOUT_MS = 8_000;

export class PlatformHttpClient {
  private readonly fetchImpl: typeof fetch;
  private readonly timeoutMs: number;
  private readonly allowlist: readonly AllowedPlatformRequest[];

  constructor(options: PlatformHttpClientOptions = {}) {
    this.fetchImpl = options.fetchImpl ?? fetch;
    this.timeoutMs = options.timeoutMs ?? PLATFORM_REQUEST_TIMEOUT_MS;
    this.allowlist = options.allowlist ?? PLATFORM_REQUEST_ALLOWLIST;
  }

  async request(
    method: string,
    url: string,
    cookies: PlatformCookies,
    signal?: AbortSignal,
  ): Promise<PlatformHttpResponse> {
    const parsed = assertPlatformRequestAllowed(method, url, this.allowlist);
    const headers = requestHeaders(method, parsed, cookies);
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), this.timeoutMs);
    try {
      const response = await this.fetchImpl(parsed.toString(), {
        method,
        // A login redirect is a session-less answer, not something to follow.
        redirect: 'manual',
        signal: signal ? AbortSignal.any([controller.signal, signal]) : controller.signal,
        headers,
      });
      return {
        status: response.status,
        location: response.headers.get('location'),
        contentType: response.headers.get('content-type') ?? '',
        body: await response.text(),
      };
    } finally {
      clearTimeout(timer);
    }
  }
}
