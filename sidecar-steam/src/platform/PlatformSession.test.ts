import { describe, expect, it, vi } from 'vitest';
import type { Logger } from '../logger.js';
import {
  FAILURES_UNTIL_DOWN,
  PlatformSession,
  cookieExpiryMs,
  retryDelayMs,
  selectCommunityCookies,
  type PlatformSessionState,
  type Scheduler,
  type WebCookieSource,
} from './PlatformSession.js';

/**
 * T172g — plan §1 "Yenileme" / "Düşme / alarm / sağlık" and §7 sidecar unit
 * list (PlatformSession). No real Steam: the cookie source is a fake, time and
 * timers are driven by hand. Every token / cookie here is made up.
 */
const MINUTE = 60_000;
const HOUR = 60 * MINUTE;
const T0 = Date.parse('2026-12-09T00:00:00Z');
const PLATFORM_STEAM_ID = '76561198592067949';
const REFRESH_TOKEN = 'eyJmYWtlIjoicmVmcmVzaCJ9.eyJmYWtlIjoicGF5bG9hZCJ9.ZmFrZXNpZw';
const TOKEN_EXPIRES = new Date(T0 + 200 * 24 * HOUR);

function jwt(payload: Record<string, unknown>): string {
  const part = (v: unknown) => Buffer.from(JSON.stringify(v)).toString('base64url');
  return `${part({ typ: 'JWT' })}.${part(payload)}.c2ln`;
}

function loginSecure(expMs: number): string {
  return encodeURIComponent(`${PLATFORM_STEAM_ID}||${jwt({ exp: Math.floor(expMs / 1000) })}`);
}

/** Cookies shaped like steam-session's WebBrowser getWebCookies() answer. */
function webCookies(expMs: number, sessionId: string | null = 'aabbccddeeff001122334455') {
  const cookies = [
    `steamLoginSecure=${loginSecure(expMs)}; Path=/; Secure; HttpOnly; SameSite=None; Domain=steamcommunity.com`,
    `steamLoginSecure=${loginSecure(expMs)}; Path=/; Secure; HttpOnly; SameSite=None; Domain=store.steampowered.com`,
    `steamRefresh_steam=${REFRESH_TOKEN}; Path=/; Domain=login.steampowered.com`,
  ];
  if (sessionId !== null) {
    cookies.push(
      `sessionid=ffffffffffffffffffffffff; Path=/; Secure; Domain=store.steampowered.com`,
    );
    cookies.push(
      `sessionid=${sessionId}; Path=/; Secure; SameSite=None; Domain=steamcommunity.com`,
    );
  }
  return cookies;
}

interface Timer {
  fn: () => void;
  delay: number;
  cancelled: boolean;
  fired: boolean;
}

function harness(
  options: {
    source?: WebCookieSource;
    refreshToken?: string | null;
    tokenExpiresAt?: Date | null;
    invalidReason?: string;
    loginTimeoutMs?: number;
  } = {},
) {
  let now = T0;
  const timers: Timer[] = [];
  const schedule: Scheduler = (fn, delay) => {
    const t: Timer = { fn, delay, cancelled: false, fired: false };
    timers.push(t);
    return () => {
      t.cancelled = true;
    };
  };
  const states: PlatformSessionState[] = [];
  const logs: unknown[] = [];
  const log = {
    info: vi.fn((...a: unknown[]) => logs.push(a)),
    warn: vi.fn((...a: unknown[]) => logs.push(a)),
    error: vi.fn((...a: unknown[]) => logs.push(a)),
    debug: vi.fn(),
  } as unknown as Logger;
  const source = vi.fn(options.source ?? (async () => webCookies(now + 24 * HOUR)));
  const session = new PlatformSession({
    refreshToken: options.refreshToken === undefined ? REFRESH_TOKEN : options.refreshToken,
    refreshTokenExpiresAt:
      options.tokenExpiresAt === undefined ? TOKEN_EXPIRES : options.tokenExpiresAt,
    invalidReason: options.invalidReason,
    loginTimeoutMs: options.loginTimeoutMs,
    cookieSource: source,
    now: () => now,
    schedule,
    onStateChange: (s) => states.push(s),
    log,
  });
  const pending = () => timers.filter((t) => !t.cancelled && !t.fired);
  return {
    session,
    source,
    states,
    logs,
    pending,
    advance: (ms: number) => {
      now += ms;
    },
    /** Fires the single pending timer and lets the refresh settle. */
    fire: async () => {
      const [t] = pending();
      expect(t, 'a refresh timer is scheduled').toBeDefined();
      t.fired = true;
      t.fn();
      await flush();
    },
    get now() {
      return now;
    },
  };
}

const flush = () => new Promise<void>((r) => setImmediate(r));

/** `n` reads in the fetcher's order, each after the previous back-off: refresh → repeat rejected. */
async function rejectFreshCookieSets(h: ReturnType<typeof harness>, n: number): Promise<void> {
  for (let i = 0; i < n; i++) {
    if (i > 0) h.advance(retryDelayMs(i));
    expect(await h.session.refreshAfterRejection()).toBe(true);
    h.session.recordRejectedAfterRefresh();
  }
}

describe('PlatformSession (T172g)', () => {
  it('without a token: not_configured, no Steam call, health degraded (never unhealthy)', async () => {
    const h = harness({ refreshToken: null, tokenExpiresAt: null });
    h.session.start();
    await flush();
    expect(h.session.state).toBe('not_configured');
    expect(h.source).not.toHaveBeenCalled();
    expect(h.session.cookies()).toBeNull();
    expect(h.session.healthCheck().status).toBe('degraded');
    expect(h.states).toEqual(['not_configured']);
    expect(h.session.refreshTokenExpiresInSeconds()).toBeNull();
    expect(await h.session.refreshAfterRejection()).toBe(false);
  });

  it('an invalid token: down from the start, no Steam call', async () => {
    const h = harness({ invalidReason: 'CREDENTIAL_INVALID: expired' });
    h.session.start();
    await flush();
    expect(h.session.state).toBe('down');
    expect(h.source).not.toHaveBeenCalled();
    expect(h.session.healthCheck()).toEqual({
      status: 'degraded',
      message: 'platform session down: CREDENTIAL_INVALID: expired',
    });
  });

  it('start → up with the steamcommunity.com cookies only', async () => {
    const h = harness();
    h.session.start();
    await flush();
    expect(h.source).toHaveBeenCalledWith(REFRESH_TOKEN);
    expect(h.session.state).toBe('up');
    expect(h.states).toEqual(['connecting', 'up']);
    expect(h.session.cookies()).toEqual({
      sessionId: 'aabbccddeeff001122334455',
      steamLoginSecure: loginSecure(T0 + 24 * HOUR),
    });
    expect(h.session.healthCheck().status).toBe('healthy');
  });

  it('no sessionid cookie → 12 random bytes as hex', async () => {
    const h = harness({ source: async () => webCookies(T0 + 24 * HOUR, null) });
    h.session.start();
    await flush();
    expect(h.session.cookies()?.sessionId).toMatch(/^[0-9a-f]{24}$/);
  });

  it('refreshes at HALF of the cookie life', async () => {
    const h = harness();
    h.session.start();
    await flush();
    expect(h.pending().map((t) => t.delay)).toEqual([12 * HOUR]);
    h.advance(12 * HOUR);
    await h.fire();
    expect(h.source).toHaveBeenCalledTimes(2);
    expect(h.session.state).toBe('up');
    expect(h.pending().map((t) => t.delay)).toEqual([12 * HOUR]);
  });

  it('never schedules a refresh past the refresh token expiry', async () => {
    const h = harness({ tokenExpiresAt: new Date(T0 + 2 * HOUR) });
    h.session.start();
    await flush();
    expect(h.pending().map((t) => t.delay)).toEqual([2 * HOUR]);
  });

  it('retries 1 → 2 → 4 min, three consecutive failures → down; a later success → up', async () => {
    let fail = true;
    const h = harness({
      source: async () => {
        if (fail) throw Object.assign(new Error('AccessDenied'), { eresult: 15 });
        return webCookies(T0 + 24 * HOUR);
      },
    });
    h.session.start();
    await flush();
    expect(h.session.state).toBe('connecting');
    expect(h.pending().map((t) => t.delay)).toEqual([1 * MINUTE]);
    await h.fire();
    expect(h.session.state).toBe('connecting');
    expect(h.pending().map((t) => t.delay)).toEqual([2 * MINUTE]);
    await h.fire();
    expect(FAILURES_UNTIL_DOWN).toBe(3);
    expect(h.session.state).toBe('down');
    expect(h.session.cookies()).toBeNull();
    expect(h.session.healthCheck().status).toBe('degraded');
    expect(h.pending().map((t) => t.delay)).toEqual([4 * MINUTE]);
    fail = false;
    await h.fire();
    expect(h.session.state).toBe('up');
    expect(h.states).toEqual(['connecting', 'down', 'up']);
  });

  it('back-off is 2^(n-1) minutes, capped at 30', () => {
    expect([1, 2, 3, 4, 5, 6, 7, 20].map((n) => retryDelayMs(n) / MINUTE)).toEqual([
      1, 2, 4, 8, 16, 30, 30, 30,
    ]);
  });

  it('a failed refresh while up keeps the still-valid cookies until the third failure', async () => {
    let fail = false;
    const h = harness({
      source: async () => {
        if (fail) throw new Error('HTTP error 502');
        return webCookies(h.now + 24 * HOUR);
      },
    });
    h.session.start();
    await flush();
    fail = true;
    h.advance(12 * HOUR);
    await h.fire();
    expect(h.session.state).toBe('up');
    expect(h.session.cookies()).not.toBeNull();
    await h.fire();
    await h.fire();
    expect(h.session.state).toBe('down');
    expect(h.session.cookies()).toBeNull();
  });

  it('a session-less answer: one shared refresh for every caller', async () => {
    let release: (v: string[]) => void = () => {};
    const h = harness();
    h.session.start();
    await flush();
    h.source.mockImplementationOnce(
      () =>
        new Promise<string[]>((r) => {
          release = r;
        }),
    );
    const a = h.session.refreshAfterRejection();
    const b = h.session.refreshAfterRejection();
    release(webCookies(T0 + 24 * HOUR));
    expect(await Promise.all([a, b])).toEqual([true, true]);
    expect(h.source).toHaveBeenCalledTimes(2);
  });

  it('fresh cookies rejected: a successful getWebCookies does not end the streak; three sets → down', async () => {
    const h = harness();
    h.session.start();
    await flush();
    // The fetcher's real order per read: session-less → refreshAfterRejection
    // (getWebCookies succeeds) → repeat → session-less again → recordRejectedAfterRefresh.
    expect(await h.session.refreshAfterRejection()).toBe(true);
    h.session.recordRejectedAfterRefresh();
    expect(h.session.state).toBe('up');
    // The same cookie set rejected again (a concurrent read) counts once.
    h.session.recordRejectedAfterRefresh();

    // Inside the 1 min back-off: no refresh, no getWebCookies.
    expect(await h.session.refreshAfterRejection()).toBe(false);
    expect(h.source).toHaveBeenCalledTimes(2);

    h.advance(1 * MINUTE);
    expect(await h.session.refreshAfterRejection()).toBe(true);
    h.session.recordRejectedAfterRefresh();
    expect(h.session.state).toBe('up');
    h.advance(1 * MINUTE);
    expect(await h.session.refreshAfterRejection()).toBe(false); // back-off now 2 min
    h.advance(1 * MINUTE);
    expect(await h.session.refreshAfterRejection()).toBe(true);
    h.session.recordRejectedAfterRefresh();
    expect(h.session.state).toBe('down');
    expect(h.session.healthCheck().status).toBe('degraded');
    expect(h.states).toEqual(['connecting', 'up', 'down']);
    expect(h.source).toHaveBeenCalledTimes(4);
    // Down and inside the 4 min back-off: no cookies, no refresh.
    expect(h.session.cookies()).toBeNull();
    expect(await h.session.refreshAfterRejection()).toBe(false);
    expect(h.source).toHaveBeenCalledTimes(4);
  });

  it('rejection-down: the scheduled refresh keeps it down; a probe after the back-off; an accepted page → up', async () => {
    const h = harness();
    h.session.start();
    await flush();
    await rejectFreshCookieSets(h, FAILURES_UNTIL_DOWN);
    expect(h.session.state).toBe('down');
    // Back-off of the third rejection (4 min) not over yet.
    expect(h.session.cookies()).toBeNull();
    h.advance(4 * MINUTE);
    // Half-life refresh fires: new cookies, but no proof → still down.
    await h.fire();
    expect(h.session.state).toBe('down');
    // Probe allowed: cookies handed out although the state is down.
    expect(h.session.cookies()).not.toBeNull();
    expect(h.session.healthCheck().status).toBe('degraded');
    h.session.recordPageAccepted();
    expect(h.session.state).toBe('up');
    expect(h.session.healthCheck().status).toBe('healthy');
    expect(h.states).toEqual(['connecting', 'up', 'down', 'up']);
    // Streak over: the next rejection refreshes at once again.
    expect(await h.session.refreshAfterRejection()).toBe(true);
  });

  it('a refresh failure while rejection-down does not turn the state into connecting', async () => {
    let fail = false;
    const h = harness({
      source: async () => {
        if (fail) throw new Error('HTTP error 502');
        return webCookies(h.now + 24 * HOUR);
      },
    });
    h.session.start();
    await flush();
    await rejectFreshCookieSets(h, FAILURES_UNTIL_DOWN);
    fail = true;
    await h.fire();
    expect(h.session.state).toBe('down');
    expect(h.states).toEqual(['connecting', 'up', 'down']);
  });

  it('an expired cookie is not handed out; a refresh starts instead', async () => {
    const h = harness();
    h.session.start();
    await flush();
    h.advance(24 * HOUR);
    expect(h.session.cookies()).toBeNull();
    await flush();
    expect(h.source).toHaveBeenCalledTimes(2);
  });

  it('an expired REFRESH token: down, no Steam call, no retry loop', async () => {
    const h = harness({ tokenExpiresAt: new Date(T0 + HOUR) });
    h.session.start();
    await flush();
    h.advance(HOUR);
    await h.fire();
    expect(h.session.state).toBe('down');
    expect(h.source).toHaveBeenCalledTimes(1);
    expect(h.pending()).toEqual([]);
    expect(h.session.refreshTokenExpiresInSeconds()).toBe(0);
  });

  it('reports the refresh token expiry in seconds', () => {
    const h = harness();
    expect(h.session.refreshTokenExpiresInSeconds()).toBe(200 * 24 * 3600);
  });

  it('never logs the refresh token or a cookie value', async () => {
    let calls = 0;
    const h = harness({
      source: async () => {
        calls += 1;
        if (calls === 2) throw new Error(`refused ${REFRESH_TOKEN}`);
        return webCookies(T0 + 24 * HOUR);
      },
    });
    h.session.start();
    await flush();
    h.advance(12 * HOUR);
    await h.fire();
    const text = JSON.stringify(h.logs);
    expect(h.logs.length).toBeGreaterThanOrEqual(2);
    expect(text).not.toContain(REFRESH_TOKEN);
    expect(text).not.toContain('eyJ');
    expect(text).not.toContain('aabbccddeeff001122334455');
    expect(text).not.toContain(PLATFORM_STEAM_ID + '%7C%7C');
  });

  it('health is healthy or degraded in every state — never unhealthy', async () => {
    const states = [
      harness({ refreshToken: null, tokenExpiresAt: null }),
      harness({ invalidReason: 'x' }),
      harness(),
    ];
    for (const h of states) {
      expect(['healthy', 'degraded']).toContain(h.session.healthCheck().status);
      h.session.start();
      await flush();
      expect(['healthy', 'degraded']).toContain(h.session.healthCheck().status);
    }
  });
});

describe('login time limit', () => {
  it('with a limit three timed-out logins in a row bring the session down, on the usual back-off', async () => {
    const h = harness({ source: () => new Promise(() => {}), loginTimeoutMs: 30_000 });
    h.session.start();
    for (const retry of [1, 2, 4]) {
      await flush();
      expect(h.pending().map((t) => t.delay)).toEqual([30_000]);
      await h.fire();
      expect(h.pending().map((t) => t.delay)).toEqual([retry * MINUTE]);
      if (retry < 4) await h.fire();
    }
    expect(h.session.state).toBe('down');
  });

  it('a login within the limit leaves no timer of its own', async () => {
    const h = harness({ loginTimeoutMs: 30_000 });
    h.session.start();
    await flush();
    expect(h.session.state).toBe('up');
    expect(h.pending()).toHaveLength(1);
  });

  it('a live session leaves "up" with the first unanswered login, and its late answer changes nothing (T226)', async () => {
    let logins = 0;
    let answerLate: (cookies: string[]) => void = () => {};
    const h = harness({
      source: () =>
        ++logins === 1
          ? Promise.resolve(webCookies(T0 + 24 * HOUR))
          : new Promise((resolve) => {
              answerLate = resolve;
            }),
      loginTimeoutMs: 30_000,
    });
    h.session.start();
    await flush();
    const refreshed = h.session.refreshAfterRejection();
    await flush();
    await h.fire();
    expect(await refreshed).toBe(false);
    expect(h.states).toEqual(['connecting', 'up', 'connecting']);

    answerLate(webCookies(T0 + 24 * HOUR));
    await flush();
    expect(h.session.state).toBe('connecting');
    expect(h.session.cookies()).toBeNull();
  });
});

describe('selectCommunityCookies / cookieExpiryMs', () => {
  it('refuses an answer without a steamcommunity.com steamLoginSecure', () => {
    expect(() =>
      selectCommunityCookies(['steamLoginSecure=x; Domain=store.steampowered.com']),
    ).toThrow(/steamLoginSecure/);
  });

  it('takes a domain-less cookie as steamcommunity.com (MobileApp shape)', () => {
    const c = selectCommunityCookies([
      `steamLoginSecure=${loginSecure(T0)}`,
      'sessionid=0123456789abcdef01234567',
    ]);
    expect(c.sessionId).toBe('0123456789abcdef01234567');
    expect(c.expiresAtMs).toBe(T0);
  });

  it('an unreadable cookie expiry is null (refresh falls back to hourly)', () => {
    expect(cookieExpiryMs('not-a-cookie')).toBeNull();
  });
});
