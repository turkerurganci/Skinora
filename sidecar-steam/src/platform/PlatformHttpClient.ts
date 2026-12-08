import type { PlatformCookies } from './PlatformSession.js';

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
 * list: the 2026-12-08 measurement C read the endpoint directly, without a page
 * load or Referer (contract §3).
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
  readonly path: string;
}

export const PLATFORM_REQUEST_ALLOWLIST: readonly AllowedPlatformRequest[] = Object.freeze([
  Object.freeze({
    method: 'GET',
    origin: 'https://steamcommunity.com',
    path: '/tradeoffer/new/partnerinventory/',
  } as const),
]);

export class PlatformRequestNotAllowedError extends Error {
  constructor(method: string, path: string) {
    super(
      `Platform session request refused: ${method} ${path} is not on the read-only allowlist ` +
        `(the platform account only reads partner inventories — 08 §2.4).`,
    );
    this.name = 'PlatformRequestNotAllowedError';
  }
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
      entry.method === method && entry.origin === parsed.origin && entry.path === parsed.pathname,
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
  ): Promise<PlatformHttpResponse> {
    const parsed = assertPlatformRequestAllowed(method, url, this.allowlist);
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), this.timeoutMs);
    try {
      const response = await this.fetchImpl(parsed.toString(), {
        method,
        // A login redirect is a session-less answer, not something to follow.
        redirect: 'manual',
        signal: controller.signal,
        headers: {
          Accept: 'application/json, text/javascript, */*; q=0.01',
          Cookie: `sessionid=${cookies.sessionId}; steamLoginSecure=${cookies.steamLoginSecure}`,
        },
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
