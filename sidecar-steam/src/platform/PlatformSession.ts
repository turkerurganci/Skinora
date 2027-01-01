import { randomBytes } from 'node:crypto';
import { EAuthTokenPlatformType, LoginSession } from 'steam-session';
import { logger as defaultLogger, type Logger } from '../logger.js';
import { createSteamHttpsAgent } from '../steamRequestHeaders.js';

/**
 * T172g — the platform Steam account's web session (plan §1, owner decisions
 * K1 / K6).
 *
 * <para>
 * The account is unrelated to every trade and only ever READS a buyer's
 * partner inventory (`tradeoffer/new/partnerinventory`, 08 §2.4). Its only
 * long-lived credential is a WebBrowser refresh token (config/platformCredentials.ts).
 * From it, steam-session's `getWebCookies()` derives the web cookies
 * (`steamLoginSecure`, `sessionid`) — README "getWebCookies": set
 * `refreshToken`, call the method, no password or Steam Guard needed; works for
 * WebBrowser tokens. A WebBrowser token cannot renew itself (README
 * "renewRefreshToken": AccessDenied for WebBrowser), so when the TOKEN expires a
 * person logs in again (DEPLOY_RUNBOOK "Platform Steam hesabı"); the alarm
 * `steam-platform-token-expiring` gives 30 days' notice.
 * </para>
 *
 * <para><b>Lifecycle.</b></para>
 * <list>
 *   <item>Cookies are fetched at start and again at HALF of the
 *   `steamLoginSecure` JWT's remaining life (its lifetime is not documented —
 *   read from the cookie at run time).</item>
 *   <item>A session-less answer from Steam (login redirect, 401/403, HTML
 *   instead of JSON) triggers ONE refresh; the caller repeats its request
 *   once (PartnerInventoryFetcher).</item>
 *   <item>A failed refresh (`getWebCookies` throws) is retried after
 *   1 → 2 → 4 → … → 30 min. Three consecutive failures → state `down`: the
 *   cookies are dropped and every read answers PLATFORM_SESSION_DOWN until a
 *   retry succeeds.</item>
 *   <item>Steam rejecting FRESHLY issued cookies (the repeated request is
 *   session-less again) is a separate streak — a successful `getWebCookies`
 *   proves nothing here, so it does NOT end the streak; only a page Steam
 *   accepted does (`recordPageAccepted`). Each rejected cookie set counts once.
 *   After a rejection, the next rejection-triggered refresh waits
 *   1 → 2 → 4 → … → 30 min (no `getWebCookies` per read); inside that wait a
 *   session-less answer just fails the read. Three rejected sets in a row →
 *   state `down` (health `degraded`, `skinora_steam_platform_session_up` 0);
 *   cookies stay in memory (handed out ONLY as a probe, once the back-off
 *   ends — one read: old cookies → refresh → fresh cookies). A refresh while
 *   in this state does not bring the session `up`; an accepted page does.</item>
 *   <item>A login Steam does not answer is cut off after
 *   {@link PLATFORM_LOGIN_TIMEOUT_MS} and counts as a failed refresh (T226); its
 *   cookies are dropped, so the session leaves `up` at once. Without the limit
 *   one hanging login blocked each later refresh, and the gauge still said
 *   `up`.</item>
 *   <item>An expired refresh token is not retried (it cannot work): `down`
 *   until a new token is installed and the service restarted.</item>
 * </list>
 *
 * <para><b>Health</b> is `healthy` or `degraded` — NEVER `unhealthy` (plan §1):
 * an unhealthy Steam service makes the backend freeze EVERY transaction
 * timeout as a Steam outage, while a lost platform session only blinds the
 * buyer side, which already parks money rather than releasing it (08 §2.7).</para>
 *
 * <para><b>Never logged:</b> the refresh token, the cookies, `sessionid`.</para>
 */

export type PlatformSessionState = 'not_configured' | 'connecting' | 'up' | 'down';

/** Cookies sent with a partner-inventory request. Never log them. */
export interface PlatformCookies {
  readonly sessionId: string;
  readonly steamLoginSecure: string;
}

/** Turns the refresh token into Set-Cookie-style strings (steam-session `getWebCookies()`). */
export type WebCookieSource = (refreshToken: string) => Promise<string[]>;

/** Cancels a scheduled callback. */
export type CancelTimer = () => void;
export type Scheduler = (fn: () => void, delayMs: number) => CancelTimer;

/**
 * The production cookie source: a WebBrowser LoginSession fed the stored refresh token.
 * T172q — its agent puts Accept-Language: en-US on every request the library
 * sends (the library has no header option; steamRequestHeaders.ts).
 */
export const steamSessionWebCookies: WebCookieSource = async (refreshToken) => {
  const session = new LoginSession(EAuthTokenPlatformType.WebBrowser, {
    agent: createSteamHttpsAgent(),
  });
  session.refreshToken = refreshToken;
  return session.getWebCookies();
};

const defaultScheduler: Scheduler = (fn, delayMs) => {
  const timer = setTimeout(fn, delayMs);
  timer.unref();
  return () => clearTimeout(timer);
};

/** 12 random bytes as hex — what steam-session itself puts into `sessionid`. */
const randomSessionId = (): string => randomBytes(12).toString('hex');

const MINUTE_MS = 60_000;
/**
 * Consecutive failures that mark the session `down` — refresh failures and
 * rejected fresh cookie sets, each counted on its own.
 */
export const FAILURES_UNTIL_DOWN = 3;
/** Retry back-off ceiling (1 → 2 → 4 → 8 → 16 → 30 min). */
export const MAX_RETRY_DELAY_MS = 30 * MINUTE_MS;
/** When the cookie carries no readable expiry, refresh this often. */
export const UNKNOWN_COOKIE_REFRESH_MS = 60 * MINUTE_MS;
/** Never schedule a refresh sooner than this (a cookie about to expire). */
const MIN_REFRESH_DELAY_MS = 30_000;

/** Delay before retry number `failures` (1-based): 2^(n-1) minutes, at most 30. */
export function retryDelayMs(failures: number): number {
  return Math.min(2 ** Math.max(0, failures - 1) * MINUTE_MS, MAX_RETRY_DELAY_MS);
}

class LoginTimeoutError extends Error {
  constructor(ms: number) {
    super(`Steam did not answer the login within ${Math.round(ms / 1000)} s`);
    this.name = 'LoginTimeoutError';
  }
}

interface ActiveCookies extends PlatformCookies {
  /** The steamLoginSecure JWT's `exp`, or null when it could not be read. */
  readonly expiresAtMs: number | null;
}

/**
 * Picks the steamcommunity.com cookies out of `getWebCookies()`'s answer. The
 * WebBrowser path returns cookies for several Steam domains, each with a
 * `Domain=` attribute (steam-session `getWebCookies`); a cookie without one is
 * taken as ours (the MobileApp/SteamClient shape). `sessionid` missing → 12
 * random bytes hex.
 */
export function selectCommunityCookies(
  raw: readonly string[],
  makeSessionId: () => string = randomSessionId,
): ActiveCookies {
  let steamLoginSecure: string | null = null;
  let sessionId: string | null = null;
  for (const cookie of raw) {
    const [pair, ...attributes] = cookie.split(';').map((s) => s.trim());
    const eq = pair.indexOf('=');
    if (eq <= 0) continue;
    const name = pair.slice(0, eq);
    const value = pair.slice(eq + 1);
    const domain = attributes
      .find((a) => a.toLowerCase().startsWith('domain='))
      ?.slice('domain='.length)
      .replace(/^\./, '')
      .toLowerCase();
    if (domain !== undefined && domain !== 'steamcommunity.com') continue;
    if (name === 'steamLoginSecure' && value !== '') steamLoginSecure = value;
    if (name === 'sessionid' && /^[A-Za-z0-9]+$/.test(value)) sessionId = value;
  }
  if (steamLoginSecure === null) {
    throw new Error('Steam returned no steamLoginSecure cookie for steamcommunity.com');
  }
  return {
    steamLoginSecure,
    sessionId: sessionId ?? makeSessionId(),
    expiresAtMs: cookieExpiryMs(steamLoginSecure),
  };
}

/** `steamLoginSecure` = urlencode(`<steamid>||<access JWT>`); returns the JWT's exp in ms. */
export function cookieExpiryMs(steamLoginSecure: string): number | null {
  try {
    const decoded = decodeURIComponent(steamLoginSecure);
    const jwt = decoded.split('||')[1];
    if (!jwt) return null;
    const payload = JSON.parse(
      Buffer.from(jwt.split('.')[1] ?? '', 'base64url').toString('utf8'),
    ) as { exp?: unknown };
    return typeof payload.exp === 'number' && Number.isFinite(payload.exp)
      ? payload.exp * 1000
      : null;
  } catch {
    return null;
  }
}

export interface PlatformSessionOptions {
  /** null = no token installed (K6: `not_configured`). */
  refreshToken: string | null;
  /** The refresh token's `exp`; null when not configured. */
  refreshTokenExpiresAt: Date | null;
  /**
   * Set when the installed token failed its format check
   * (`CREDENTIAL_INVALID`): the session starts — and stays — `down`.
   */
  invalidReason?: string;
  /**
   * Longest one login may take. A login past it counts as failed, the cookies
   * are dropped (state no longer `up`) and its late answer is ignored. Default
   * none; the platform account gets its limit in
   * {@link createPlatformAccountSession}.
   */
  loginTimeoutMs?: number;
  cookieSource?: WebCookieSource;
  now?: () => number;
  schedule?: Scheduler;
  makeSessionId?: () => string;
  /** Called on every state change (index.ts → the session_up gauge). */
  onStateChange?: (state: PlatformSessionState) => void;
  log?: Logger;
}

/**
 * T226 — longest login of the platform account. A login is a handful of HTTPS
 * requests and takes seconds; past this Steam is taken as not answering.
 */
export const PLATFORM_LOGIN_TIMEOUT_MS = 30_000;

/** The platform account's session: PlatformSession with a limit on each login. */
export function createPlatformAccountSession(
  options: Omit<PlatformSessionOptions, 'loginTimeoutMs'>,
): PlatformSession {
  return new PlatformSession({ ...options, loginTimeoutMs: PLATFORM_LOGIN_TIMEOUT_MS });
}

export class PlatformSession {
  private readonly refreshToken: string | null;
  private readonly tokenExpiresAtMs: number | null;
  private readonly cookieSource: WebCookieSource;
  private readonly loginTimeoutMs: number | null;
  private readonly now: () => number;
  private readonly schedule: Scheduler;
  private readonly makeSessionId: () => string;
  private readonly onStateChange?: (state: PlatformSessionState) => void;
  private readonly log: Logger;

  private currentState: PlatformSessionState;
  private reason: string;
  private active: ActiveCookies | null = null;
  private failures = 0;
  /** Fresh cookie sets Steam rejected since the last accepted page. */
  private rejectedCookieSets = 0;
  /** Until this moment (epoch ms) a session-less answer starts no refresh. */
  private rejectionRetryAtMs: number | null = null;
  /** The cookie set last counted as rejected (one set counts once). */
  private lastRejectedCookies: ActiveCookies | null = null;
  private cancelTimer: CancelTimer | null = null;
  private inFlight: Promise<boolean> | null = null;
  private stopped = false;

  constructor(options: PlatformSessionOptions) {
    this.refreshToken = options.refreshToken;
    this.tokenExpiresAtMs = options.refreshTokenExpiresAt?.getTime() ?? null;
    this.cookieSource = options.cookieSource ?? steamSessionWebCookies;
    this.loginTimeoutMs = options.loginTimeoutMs ?? null;
    this.now = options.now ?? Date.now;
    this.schedule = options.schedule ?? defaultScheduler;
    this.makeSessionId = options.makeSessionId ?? randomSessionId;
    this.onStateChange = options.onStateChange;
    this.log = options.log ?? defaultLogger;
    if (options.invalidReason !== undefined) {
      this.currentState = 'down';
      this.reason = options.invalidReason;
    } else if (this.refreshToken === null) {
      this.currentState = 'not_configured';
      this.reason = 'no platform refresh token installed';
    } else {
      this.currentState = 'connecting';
      this.reason = 'first login pending';
    }
    this.onStateChange?.(this.currentState);
  }

  get state(): PlatformSessionState {
    return this.currentState;
  }

  /** Seconds until the refresh token expires (negative once expired); null when not configured. */
  refreshTokenExpiresInSeconds(): number | null {
    return this.tokenExpiresAtMs === null ? null : (this.tokenExpiresAtMs - this.now()) / 1000;
  }

  /** Fetches the first cookies. Fire and forget — the state reports the outcome. */
  start(): void {
    if (this.currentState !== 'connecting') return;
    void this.refresh();
  }

  stop(): void {
    this.stopped = true;
    this.cancelTimer?.();
    this.cancelTimer = null;
  }

  /**
   * The cookies to send, or null when there is no usable session. An expired
   * cookie is not handed out; a refresh is started instead.
   */
  cookies(): PlatformCookies | null {
    if (this.active === null) return null;
    // `down` because Steam kept rejecting fresh cookies: one probe read per
    // back-off window, so the session can come back when Steam accepts again.
    const probe =
      this.currentState === 'down' && this.isRejectionDown() && this.rejectionWaitOver();
    if (this.currentState !== 'up' && !probe) return null;
    if (this.active.expiresAtMs !== null && this.now() >= this.active.expiresAtMs) {
      void this.refresh();
      return null;
    }
    return { sessionId: this.active.sessionId, steamLoginSecure: this.active.steamLoginSecure };
  }

  /**
   * Steam answered a request as if it were not logged in. Refresh now (one
   * refresh shared by every caller that sees the same answer); true when a
   * fresh session is in hand and the caller may repeat its request ONCE.
   * After a rejected fresh cookie set the next refresh waits out the back-off:
   * until then false, without asking Steam for cookies.
   */
  async refreshAfterRejection(): Promise<boolean> {
    if (this.currentState === 'not_configured' || this.refreshToken === null) return false;
    if (!this.rejectionWaitOver()) return false;
    return this.refresh();
  }

  /**
   * The request was repeated with fresh cookies and Steam still answered
   * session-less. Counted once per cookie set; three sets in a row → `down`.
   * Only {@link recordPageAccepted} ends the streak — a successful
   * `getWebCookies` does not (Steam hands out cookies it then rejects).
   */
  recordRejectedAfterRefresh(): void {
    if (this.stopped) return;
    if (this.active !== null && this.active === this.lastRejectedCookies) return;
    this.lastRejectedCookies = this.active;
    this.rejectedCookieSets += 1;
    const delay = retryDelayMs(this.rejectedCookieSets);
    this.rejectionRetryAtMs = this.now() + delay;
    if (this.isRejectionDown()) {
      this.setState(
        'down',
        `Steam rejected ${this.rejectedCookieSets} freshly issued cookie sets in a row`,
      );
    }
    this.log.warn(
      {
        event: 'PLATFORM_SESSION_COOKIES_REJECTED',
        consecutiveRejections: this.rejectedCookieSets,
        state: this.currentState,
        nextRefreshAllowedInSeconds: Math.round(delay / 1000),
      },
      'Steam rejected freshly issued platform session cookies',
    );
  }

  /** Steam answered a page with the session: the rejection streak is over. */
  recordPageAccepted(): void {
    if (this.rejectedCookieSets === 0) return;
    const wasDown = this.isRejectionDown();
    this.rejectedCookieSets = 0;
    this.rejectionRetryAtMs = null;
    this.lastRejectedCookies = null;
    if (wasDown && this.currentState === 'down' && this.active !== null) {
      this.setState('up', 'Steam accepted the session again');
      this.log.info(
        { event: 'PLATFORM_SESSION_ACCEPTED_AGAIN' },
        'Steam accepted the platform session again',
      );
    }
  }

  /** `/health` check — `healthy` only with a live session, otherwise `degraded`; never `unhealthy`. */
  healthCheck(): { status: 'healthy' | 'degraded'; message: string } {
    switch (this.currentState) {
      case 'up':
        return { status: 'healthy', message: 'platform session up' };
      case 'not_configured':
        return {
          status: 'degraded',
          message: 'platform session not configured — partner inventory reads answer 503',
        };
      case 'connecting':
        return { status: 'degraded', message: `platform session connecting: ${this.reason}` };
      case 'down':
        return { status: 'degraded', message: `platform session down: ${this.reason}` };
    }
  }

  private refresh(): Promise<boolean> {
    if (this.inFlight) return this.inFlight;
    this.inFlight = this.doRefresh().finally(() => {
      this.inFlight = null;
    });
    return this.inFlight;
  }

  private async doRefresh(): Promise<boolean> {
    if (this.refreshToken === null || this.stopped) return false;
    this.clearTimer();
    if (this.tokenExpiresAtMs !== null && this.now() >= this.tokenExpiresAtMs) {
      // An expired refresh token cannot work: no retry loop, a person must log in again.
      this.active = null;
      this.setState('down', 'refresh token expired — log in again (DEPLOY_RUNBOOK)');
      this.log.error(
        { event: 'PLATFORM_REFRESH_TOKEN_EXPIRED' },
        'Platform Steam refresh token expired — partner inventory reads stop until a new token is installed',
      );
      return false;
    }
    const startedAt = this.now();
    try {
      const raw = await this.fetchCookies(this.refreshToken);
      const cookies = selectCommunityCookies(raw, this.makeSessionId);
      this.active = cookies;
      this.failures = 0;
      if (this.isRejectionDown()) {
        // New cookies are not proof: Steam rejected the last ones too. Stay
        // `down` until a page is accepted (recordPageAccepted).
        this.setState(
          'down',
          `cookies renewed; Steam rejected the last ${this.rejectedCookieSets} sets — waiting for an accepted page`,
        );
      } else {
        this.setState('up', 'session up');
      }
      const delay = this.nextRefreshDelayMs(cookies.expiresAtMs);
      this.scheduleRefresh(delay);
      this.log.info(
        {
          event: 'PLATFORM_SESSION_REFRESHED',
          durationMs: this.now() - startedAt,
          cookieExpiresAt:
            cookies.expiresAtMs === null ? null : new Date(cookies.expiresAtMs).toISOString(),
          nextRefreshInSeconds: Math.round(delay / 1000),
        },
        'Platform Steam session refreshed (cookies are never logged)',
      );
      return true;
    } catch (err) {
      // Steam's login does not answer: do not go on showing a live session.
      if (err instanceof LoginTimeoutError) this.active = null;
      this.recordFailure(describeError(err));
      return false;
    }
  }

  /** One login, cut off after `loginTimeoutMs` when there is a limit. */
  private fetchCookies(refreshToken: string): Promise<string[]> {
    const answer = this.cookieSource(refreshToken);
    const limit = this.loginTimeoutMs;
    if (limit === null) return answer;
    return new Promise((resolve, reject) => {
      const cancel = this.schedule(() => reject(new LoginTimeoutError(limit)), limit);
      answer.then(resolve, reject).finally(cancel);
    });
  }

  private recordFailure(reason: string): void {
    if (this.stopped) return;
    this.failures += 1;
    const delay = retryDelayMs(this.failures);
    if (this.failures >= FAILURES_UNTIL_DOWN) {
      this.active = null;
      this.setState('down', `${this.failures} consecutive failures: ${reason}`);
    } else if ((this.currentState !== 'up' || this.active === null) && !this.isRejectionDown()) {
      this.setState('connecting', `attempt ${this.failures} failed: ${reason}`);
    }
    this.log.warn(
      {
        event: 'PLATFORM_SESSION_REFRESH_FAILED',
        consecutiveFailures: this.failures,
        state: this.currentState,
        retryInSeconds: Math.round(delay / 1000),
        reason,
      },
      'Platform Steam session refresh failed',
    );
    this.scheduleRefresh(delay);
  }

  private nextRefreshDelayMs(cookieExpiresAtMs: number | null): number {
    const now = this.now();
    let delay =
      cookieExpiresAtMs === null
        ? UNKNOWN_COOKIE_REFRESH_MS
        : Math.floor((cookieExpiresAtMs - now) / 2);
    if (this.tokenExpiresAtMs !== null) delay = Math.min(delay, this.tokenExpiresAtMs - now);
    return Math.max(delay, MIN_REFRESH_DELAY_MS);
  }

  private scheduleRefresh(delayMs: number): void {
    this.clearTimer();
    if (this.stopped) return;
    this.cancelTimer = this.schedule(() => {
      this.cancelTimer = null;
      void this.refresh();
    }, delayMs);
  }

  private isRejectionDown(): boolean {
    return this.rejectedCookieSets >= FAILURES_UNTIL_DOWN;
  }

  private rejectionWaitOver(): boolean {
    return this.rejectionRetryAtMs === null || this.now() >= this.rejectionRetryAtMs;
  }

  private clearTimer(): void {
    this.cancelTimer?.();
    this.cancelTimer = null;
  }

  private setState(state: PlatformSessionState, reason: string): void {
    this.reason = reason;
    if (state === this.currentState) return;
    this.currentState = state;
    this.onStateChange?.(state);
  }
}

/**
 * The failure as a loggable string: steam-session rejects with an EResult name
 * (`AccessDenied`) or an HTTP / format message — never the token. Capped so an
 * unexpected long message cannot carry a response body into the log.
 */
function describeError(err: unknown): string {
  const message = err instanceof Error ? err.message : String(err);
  const eresult = (err as { eresult?: unknown })?.eresult;
  const text = typeof eresult === 'number' ? `${message} (eresult ${eresult})` : message;
  // Belt and braces: anything shaped like a JWT is masked before it is logged.
  return text.replace(/eyJ[A-Za-z0-9_-]+(?:\.[A-Za-z0-9_-]*)*/g, '***').slice(0, 200);
}
