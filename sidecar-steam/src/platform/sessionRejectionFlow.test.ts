import { afterAll, beforeAll, describe, expect, it, vi } from 'vitest';
import client from 'prom-client';
import type { Logger } from '../logger.js';
import type { PlatformHttpResponse } from './PlatformHttpClient.js';
import { PartnerInventoryFetcher, type PartnerQueue } from './PartnerInventoryFetcher.js';
import { PlatformSession, type Scheduler } from './PlatformSession.js';

// The prom-client registry is process-wide (platformMetrics.test.ts): start
// from an empty one, import metrics.ts fresh, leave it empty again.
type Metrics = typeof import('../metrics.js');
let metrics: Metrics;
beforeAll(async () => {
  client.register.clear();
  metrics = await import('../metrics.js');
});
afterAll(() => client.register.clear());

/**
 * T172g doğrulama tur 1, bulgu S3-1 — the REAL PartnerInventoryFetcher with the
 * REAL PlatformSession (only the cookie source, the clock, the timers, the
 * queue pass-through and the HTTP answers are fakes). Steam answers every
 * request with a login redirect although getWebCookies keeps succeeding — the
 * shape that used to keep the session `up` forever (each read: refresh
 * succeeds → failures = 0 → repeat rejected → 1). Now the session goes
 * `down`, health `degraded`, `skinora_steam_platform_session_up` 0, and
 * getWebCookies is backed off instead of called on every read.
 */
const MINUTE = 60_000;
const HOUR = 60 * MINUTE;
const T0 = Date.parse('2026-12-09T00:00:00Z');
const BUYER = '76561199053273410';
const TOKEN = 'AbC-12_x';
const REFRESH_TOKEN = 'eyJmYWtlIjoicmVmcmVzaCJ9.eyJmYWtlIjoicGF5bG9hZCJ9.ZmFrZXNpZw';

function webCookies(expMs: number): string[] {
  const part = (v: unknown) => Buffer.from(JSON.stringify(v)).toString('base64url');
  const jwt = `${part({ typ: 'JWT' })}.${part({ exp: Math.floor(expMs / 1000) })}.c2ln`;
  const secure = encodeURIComponent(`76561198592067949||${jwt}`);
  return [
    `steamLoginSecure=${secure}; Path=/; Secure; HttpOnly; Domain=steamcommunity.com`,
    `sessionid=aabbccddeeff001122334455; Path=/; Secure; Domain=steamcommunity.com`,
  ];
}

const LOGIN_REDIRECT: PlatformHttpResponse = {
  status: 302,
  location: 'https://steamcommunity.com/login/home/?goto=tradeoffer%2Fnew%2Fpartnerinventory',
  contentType: 'text/html',
  body: '',
};
const EMPTY_PAGE: PlatformHttpResponse = {
  status: 200,
  location: null,
  contentType: 'application/json; charset=utf-8',
  body: JSON.stringify({ success: true, rgInventory: [], rgDescriptions: [], more: false }),
};

const silentLog = {
  info: vi.fn(),
  warn: vi.fn(),
  error: vi.fn(),
  debug: vi.fn(),
} as unknown as Logger;

async function sessionUpGauge(): Promise<string | undefined> {
  return (await client.register.metrics())
    .split('\n')
    .find((line) => line.startsWith('skinora_steam_platform_session_up '));
}

describe('platform session — Steam keeps rejecting fresh cookies (real fetcher + real session)', () => {
  it('goes down (health degraded, session_up 0) without a getWebCookies per read; an accepted page brings it back', async () => {
    let now = T0;
    const schedule: Scheduler = () => () => {};
    const getWebCookies = vi.fn(async () => webCookies(now + 24 * HOUR));
    const session = new PlatformSession({
      refreshToken: REFRESH_TOKEN,
      refreshTokenExpiresAt: new Date(T0 + 200 * 24 * HOUR),
      cookieSource: getWebCookies,
      now: () => now,
      schedule,
      // index.ts wiring.
      onStateChange: (state) => metrics.platformSessionUp.set(state === 'up' ? 1 : 0),
      log: silentLog,
    });
    let steamAnswer: PlatformHttpResponse = LOGIN_REDIRECT;
    const http = { request: vi.fn(async () => steamAnswer) };
    const queue: PartnerQueue = {
      run: (fn) => fn(),
      recordRateLimited: () => {},
      recordAccepted: () => {},
    };
    const fetcher = new PartnerInventoryFetcher({
      session,
      queue,
      http,
      now: () => now,
      log: silentLog,
    });

    session.start();
    await new Promise<void>((r) => setImmediate(r));
    expect(session.state).toBe('up');
    expect(await sessionUpGauge()).toBe('skinora_steam_platform_session_up 1');
    expect(getWebCookies).toHaveBeenCalledTimes(1);

    // Six reads, one a minute (the validator's measurement: 6 reads).
    const results = [];
    for (let i = 0; i < 6; i++) {
      results.push(await fetcher.read(BUYER, TOKEN));
      now += MINUTE;
    }
    expect(
      results.every((r) => r.result === 'UNREADABLE' && r.code === 'PLATFORM_SESSION_DOWN'),
    ).toBe(true);
    // Refreshes at 0, 1 and 3 min (back-off 1 → 2 min), not one per read.
    expect(getWebCookies).toHaveBeenCalledTimes(1 + 3);
    // 2 + 2 + 1 (inside the back-off: no refresh, no repeat) + 2 + 0 + 0 (down: no request).
    expect(http.request).toHaveBeenCalledTimes(7);
    expect(session.state).toBe('down');
    expect(session.healthCheck().status).toBe('degraded');
    expect(await sessionUpGauge()).toBe('skinora_steam_platform_session_up 0');

    // The 4 min back-off (third rejection at 3 min) ends at 7 min: one probe, rejected again.
    now = T0 + 7 * MINUTE;
    expect((await fetcher.read(BUYER, TOKEN)).result).toBe('UNREADABLE');
    expect(getWebCookies).toHaveBeenCalledTimes(5);
    expect(http.request).toHaveBeenCalledTimes(9);
    expect(session.state).toBe('down');
    expect(await sessionUpGauge()).toBe('skinora_steam_platform_session_up 0');

    // Steam accepts again: the next probe (after 8 min) reads and the session is up.
    steamAnswer = EMPTY_PAGE;
    now += 7 * MINUTE;
    expect((await fetcher.read(BUYER, TOKEN)).result).toBe('UNREADABLE');
    expect(http.request).toHaveBeenCalledTimes(9);
    now += MINUTE;
    expect((await fetcher.read(BUYER, TOKEN)).result).toBe('READ');
    expect(session.state).toBe('up');
    expect(session.healthCheck().status).toBe('healthy');
    expect(await sessionUpGauge()).toBe('skinora_steam_platform_session_up 1');
    expect(getWebCookies).toHaveBeenCalledTimes(5);
  });
});
