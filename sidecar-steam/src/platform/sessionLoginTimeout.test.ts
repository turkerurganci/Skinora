import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { afterAll, afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import client from 'prom-client';
import type { Logger } from '../logger.js';
import type { PlatformHttpResponse } from './PlatformHttpClient.js';
import { PLATFORM_MAX_QUEUE_WAIT_MS } from './PlatformAccountQueue.js';
import { PartnerInventoryFetcher, type PartnerQueue } from './PartnerInventoryFetcher.js';
import { createPlatformAccountSession, PLATFORM_LOGIN_TIMEOUT_MS } from './PlatformSession.js';

/**
 * T226 (`PlatformLoginHasNoTimeout`) — Steam takes the login and never answers.
 * The REAL fetcher, the REAL session as index.ts builds it and the real gauge;
 * only Steam and the clock are fakes. Before the limit the first hanging login
 * held every later one: the gauge stayed 1, the alarm
 * `steam-platform-session-down` never fired and the read that had asked for the
 * refresh never came back.
 */
type Metrics = typeof import('../metrics.js');
let metrics: Metrics;
beforeAll(async () => {
  client.register.clear();
  metrics = await import('../metrics.js');
});
afterAll(() => client.register.clear());

const MINUTE = 60_000;
const HOUR = 60 * MINUTE;
const BACKEND_TIMEOUT_MS = 30_000;
const BUYER = '76561199053273410';
const TOKEN = 'AbC-12_x';
const REFRESH_TOKEN = 'eyJmYWtlIjoicmVmcmVzaCJ9.eyJmYWtlIjoicGF5bG9hZCJ9.ZmFrZXNpZw';

function webCookies(): string[] {
  const part = (v: unknown) => Buffer.from(JSON.stringify(v)).toString('base64url');
  const exp = Math.floor((Date.now() + 24 * HOUR) / 1000);
  const secure = encodeURIComponent(
    `76561198592067949||${part({ typ: 'JWT' })}.${part({ exp })}.c2ln`,
  );
  return [
    `steamLoginSecure=${secure}; Path=/; Secure; HttpOnly; Domain=steamcommunity.com`,
    `sessionid=aabbccddeeff001122334455; Path=/; Secure; Domain=steamcommunity.com`,
  ];
}

const LOGIN_REDIRECT: PlatformHttpResponse = {
  status: 302,
  location: 'https://steamcommunity.com/login/home/',
  contentType: 'text/html',
  body: '',
};
const EMPTY_PAGE: PlatformHttpResponse = {
  status: 200,
  location: null,
  contentType: 'application/json; charset=utf-8',
  body: JSON.stringify({ success: true, rgInventory: [], more: false }),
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

/** A live session whose next logins hang until `answerLogins`. */
async function liveThenHanging() {
  let hanging = false;
  const logins = vi.fn(() =>
    hanging ? new Promise<string[]>(() => {}) : Promise.resolve(webCookies()),
  );
  const session = createPlatformAccountSession({
    refreshToken: REFRESH_TOKEN,
    refreshTokenExpiresAt: new Date(Date.now() + 200 * 24 * HOUR),
    cookieSource: logins,
    // index.ts wiring.
    onStateChange: (state) => metrics.platformSessionUp.set(state === 'up' ? 1 : 0),
    log: silentLog,
  });
  let steamAnswer = LOGIN_REDIRECT;
  const queue: PartnerQueue = {
    run: (fn) => fn(),
    recordRateLimited: () => {},
    recordAccepted: () => {},
  };
  const fetcher = new PartnerInventoryFetcher({
    session,
    queue,
    http: { request: async () => steamAnswer },
    log: silentLog,
  });
  session.start();
  await vi.advanceTimersByTimeAsync(0);
  expect(await sessionUpGauge()).toBe('skinora_steam_platform_session_up 1');
  hanging = true;
  return {
    session,
    fetcher,
    logins,
    steamRecovers: () => {
      hanging = false;
      steamAnswer = EMPTY_PAGE;
    },
  };
}

describe('platform session — Steam does not answer the login (T226)', () => {
  beforeEach(() => {
    vi.useFakeTimers();
  });
  afterEach(() => {
    vi.useRealTimers();
  });

  it('the read that asked for the refresh ends as unreadable before the backend stops listening', async () => {
    const t = await liveThenHanging();
    const startedAt = Date.now();
    const answer = vi.fn();
    void t.fetcher.read(BUYER, TOKEN).then((r) => answer(r, Date.now() - startedAt));

    await vi.advanceTimersByTimeAsync(BACKEND_TIMEOUT_MS - 1);

    expect(answer).toHaveBeenCalledWith(
      expect.objectContaining({ result: 'UNREADABLE', code: 'PLATFORM_SESSION_DOWN' }),
      PLATFORM_MAX_QUEUE_WAIT_MS,
    );
    t.session.stop();
  });

  it('the gauge falls with the first unanswered login and stays at 0 through the retries, past the alarm wait', async () => {
    const t = await liveThenHanging();
    void t.fetcher.read(BUYER, TOKEN);

    await vi.advanceTimersByTimeAsync(PLATFORM_LOGIN_TIMEOUT_MS);

    for (let waited = 0; waited <= 20 * MINUTE; waited += 15_000) {
      expect(await sessionUpGauge()).toBe('skinora_steam_platform_session_up 0');
      await vi.advanceTimersByTimeAsync(15_000);
    }
    expect(t.session.state).toBe('down');
    expect(t.logins.mock.calls.length).toBeGreaterThan(3);
    t.session.stop();
  });

  it('a read while the login hangs is unreadable at once', async () => {
    const t = await liveThenHanging();
    void t.fetcher.read(BUYER, TOKEN);
    await vi.advanceTimersByTimeAsync(PLATFORM_LOGIN_TIMEOUT_MS + MINUTE + 1_000);

    expect(await t.fetcher.read(BUYER, TOKEN)).toMatchObject({
      result: 'UNREADABLE',
      code: 'PLATFORM_SESSION_DOWN',
    });
    t.session.stop();
  });

  it('comes back by itself once Steam answers again', async () => {
    const t = await liveThenHanging();
    void t.fetcher.read(BUYER, TOKEN);
    await vi.advanceTimersByTimeAsync(5 * MINUTE);
    t.steamRecovers();
    await vi.advanceTimersByTimeAsync(31 * MINUTE);

    expect(await sessionUpGauge()).toBe('skinora_steam_platform_session_up 1');
    expect(await t.fetcher.read(BUYER, TOKEN)).toMatchObject({ result: 'READ' });
    t.session.stop();
  });

  it('index.ts builds the account session with the limit', () => {
    const wiring = readFileSync(join(__dirname, '..', 'index.ts'), 'utf8');
    expect(wiring).toContain('createPlatformAccountSession({');
    expect(wiring).not.toContain('new PlatformSession(');
  });
});
