import { randomBytes } from 'node:crypto';
import { EAuthTokenPlatformType, LoginSession } from 'steam-session';
import { logger as defaultLogger, type Logger } from '../logger.js';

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
 *   <item>A failed refresh is retried after 1 → 2 → 4 → … → 30 min. Three
 *   consecutive failures → state `down`: the cookies are dropped and every read
 *   answers PLATFORM_SESSION_DOWN until a retry succeeds.</item>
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

/** The production cookie source: a WebBrowser LoginSession fed the stored refresh token. */
export const steamSessionWebCookies: WebCookieSource = async (refreshToken) => {
  const session = new LoginSession(EAuthTokenPlatformType.WebBrowser);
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
/** Consecutive failures that mark the session `down`. */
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
  cookieSource?: WebCookieSource;
  now?: () => number;
  schedule?: Scheduler;
  makeSessionId?: () => string;
  /** Called on every state change (index.ts → the session_up gauge). */
  onStateChange?: (state: PlatformSessionState) => void;
  log?: Logger;
}

export class PlatformSession {
  private readonly refreshToken: string | null;
  private readonly tokenExpiresAtMs: number | null;
  private readonly cookieSource: WebCookieSource;
  private readonly now: () => number;
  private readonly schedule: Scheduler;
  private readonly makeSessionId: () => string;
  private readonly onStateChange?: (state: PlatformSessionState) => void;
  private readonly log: Logger;

  private currentState: PlatformSessionState;
  private reason: string;
  private active: ActiveCookies | null = null;
  private failures = 0;
  private cancelTimer: CancelTimer | null = null;
  private inFlight: Promise<boolean> | null = null;
  private stopped = false;

  constructor(options: PlatformSessionOptions) {
    this.refreshToken = options.refreshToken;
    this.tokenExpiresAtMs = options.refreshTokenExpiresAt?.getTime() ?? null;
    this.cookieSource = options.cookieSource ?? steamSessionWebCookies;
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
    if (this.currentState !== 'up' || this.active === null) return null;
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
   */
  async refreshAfterRejection(): Promise<boolean> {
    if (this.currentState === 'not_configured' || this.refreshToken === null) return false;
    return this.refresh();
  }

  /**
   * The request was repeated with fresh cookies and Steam still answered
   * session-less: counts as a failed refresh (three in a row → `down`).
   */
  recordRejectedAfterRefresh(): void {
    this.recordFailure('Steam rejected freshly issued session cookies');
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
      const raw = await this.cookieSource(this.refreshToken);
      const cookies = selectCommunityCookies(raw, this.makeSessionId);
      this.active = cookies;
      this.failures = 0;
      this.setState('up', 'session up');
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
      this.recordFailure(describeError(err));
      return false;
    }
  }

  private recordFailure(reason: string): void {
    if (this.stopped) return;
    this.failures += 1;
    const delay = retryDelayMs(this.failures);
    if (this.failures >= FAILURES_UNTIL_DOWN) {
      this.active = null;
      this.setState('down', `${this.failures} consecutive failures: ${reason}`);
    } else if (this.currentState !== 'up') {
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
