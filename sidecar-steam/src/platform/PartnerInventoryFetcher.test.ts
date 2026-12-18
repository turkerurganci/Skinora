import { describe, expect, it, vi } from 'vitest';
import type { Logger } from '../logger.js';
import { PlatformRateLimitedError } from './PlatformAccountQueue.js';
import type { PlatformHttpResponse } from './PlatformHttpClient.js';
import { PlatformHttpClient, PlatformRequestNotAllowedError } from './PlatformHttpClient.js';
import {
  INVALID_LINK_MARKER,
  MAX_PARTNER_PAGES,
  PartnerInventoryFetcher,
  type PartnerQueue,
  type PartnerReadMetric,
  type PartnerSession,
} from './PartnerInventoryFetcher.js';

/**
 * T172g — contract `T172g_SIDECAR_SOZLESME` §2–§3, plan §7 (PartnerInventoryFetcher):
 * URL and query, cookies, READ / INVALID_LINK / UNREADABLE, the measured
 * "empty rgInventory + filled rgAssetProperties" context 16, one refresh +
 * one repeat on a session-less answer, no repeat on 429. No real Steam.
 */
const BUYER = '76561199053273410';
const TOKEN = 'AbC-12_x';
const COOKIES = { sessionId: 'aabbccddeeff001122334455', steamLoginSecure: 'fake%7C%7Cjwt' };
const CERT = '0111AA919990CD00191F210329003105399085B9F102419B0469828181810D711948930B75';

/** Measured 2026-12-08 (b32 measurement 3, C item 2): context 16, the S18 Tec-9. */
const MEASURED_CONTEXT_16 = {
  success: true,
  rgInventory: [],
  rgCurrency: [],
  rgDescriptions: [],
  more: false,
  more_start: false,
  rgAssetProperties: {
    '54796879915': [
      { propertyid: 1, int_value: '666', name: 'Pattern Template' },
      { propertyid: 2, float_value: '0.138680', name: 'Wear Rating' },
      { propertyid: 6, string_value: CERT, name: 'Item Certificate' },
    ],
  },
};
/** Measured: context 2 empty. */
const MEASURED_CONTEXT_2 = { success: true, rgInventory: [], rgDescriptions: [], more: false };

function json(body: unknown, status = 200): PlatformHttpResponse {
  return {
    status,
    location: null,
    contentType: 'application/json; charset=utf-8',
    body: JSON.stringify(body),
  };
}
function html(body: string, status = 200): PlatformHttpResponse {
  return { status, location: null, contentType: 'text/html; charset=UTF-8', body };
}

type Responder = (url: URL, call: number) => PlatformHttpResponse | Promise<PlatformHttpResponse>;

function setup(responder: Responder, sessionOverrides: Partial<PartnerSession> = {}) {
  const calls: URL[] = [];
  const http = {
    request: vi.fn(async (method: string, url: string, cookies: typeof COOKIES) => {
      expect(method).toBe('GET');
      expect(cookies).toEqual(COOKIES);
      const u = new URL(url);
      calls.push(u);
      return responder(u, calls.length);
    }),
  };
  const run = vi.fn((fn: () => Promise<unknown>, _notAfter: number) => fn());
  const queue = {
    run: run as unknown as PartnerQueue['run'] & typeof run,
    recordRateLimited: vi.fn(),
    recordAccepted: vi.fn(),
  };
  const session = {
    state: 'up' as const,
    cookies: vi.fn(() => COOKIES),
    refreshAfterRejection: vi.fn(async () => true),
    recordRejectedAfterRefresh: vi.fn(),
    recordPageAccepted: vi.fn(),
    ...sessionOverrides,
  } as PartnerSession & {
    cookies: ReturnType<typeof vi.fn>;
    refreshAfterRejection: ReturnType<typeof vi.fn>;
    recordRejectedAfterRefresh: ReturnType<typeof vi.fn>;
    recordPageAccepted: ReturnType<typeof vi.fn>;
  };
  const metrics: PartnerReadMetric[] = [];
  const logs: unknown[] = [];
  const log = {
    info: vi.fn((...a: unknown[]) => logs.push(a)),
    warn: vi.fn((...a: unknown[]) => logs.push(a)),
    error: vi.fn((...a: unknown[]) => logs.push(a)),
    debug: vi.fn(),
  } as unknown as Logger;
  const fetcher = new PartnerInventoryFetcher({
    session,
    queue,
    http,
    onOutcome: (m) => metrics.push(m),
    log,
  });
  return { fetcher, http, queue, session, calls, metrics, logs };
}

const byContext =
  (c16: PlatformHttpResponse, c2: PlatformHttpResponse): Responder =>
  (url) =>
    url.searchParams.get('contextid') === '16' ? c16 : c2;

describe('PartnerInventoryFetcher (T172g)', () => {
  it('reads context 16 then 2 with the contract URL (GET, sessionid, partner, appid, contextid, token)', async () => {
    const t = setup(byContext(json(MEASURED_CONTEXT_16), json(MEASURED_CONTEXT_2)));
    await t.fetcher.read(BUYER, TOKEN);
    expect(t.calls.map((u) => `${u.origin}${u.pathname}`)).toEqual([
      'https://steamcommunity.com/tradeoffer/new/partnerinventory/',
      'https://steamcommunity.com/tradeoffer/new/partnerinventory/',
    ]);
    expect(t.calls.map((u) => Object.fromEntries(u.searchParams))).toEqual([
      { sessionid: COOKIES.sessionId, partner: BUYER, appid: '730', contextid: '16', token: TOKEN },
      { sessionid: COOKIES.sessionId, partner: BUYER, appid: '730', contextid: '2', token: TOKEN },
    ]);
    expect(t.queue.run).toHaveBeenCalledTimes(2);
  });

  it('the measured answer → READ: empty rgInventory + filled rgAssetProperties is an asset', async () => {
    const t = setup(byContext(json(MEASURED_CONTEXT_16), json(MEASURED_CONTEXT_2)));
    expect(await t.fetcher.read(BUYER, TOKEN)).toEqual({
      result: 'READ',
      contexts: [
        {
          contextId: 16,
          assets: [
            {
              assetId: '54796879915',
              assetProperties: [
                {
                  propertyId: 1,
                  name: 'Pattern Template',
                  intValue: '666',
                  floatValue: null,
                  stringValue: null,
                },
                {
                  propertyId: 2,
                  name: 'Wear Rating',
                  intValue: null,
                  floatValue: '0.138680',
                  stringValue: null,
                },
                {
                  propertyId: 6,
                  name: 'Item Certificate',
                  intValue: null,
                  floatValue: null,
                  stringValue: CERT,
                },
              ],
            },
          ],
        },
        { contextId: 2, assets: [] },
      ],
    });
    expect(t.metrics).toEqual(['read']);
  });

  it('assets = rgInventory keys ∪ rgAssetProperties keys; the {asset_properties} wrapper is accepted', async () => {
    const c2 = {
      success: true,
      rgInventory: { '111': { id: '111', classid: '1', instanceid: '0' }, '222': { id: '222' } },
      rgAssetProperties: {
        '222': { asset_properties: [{ propertyid: '6', string_value: CERT }] },
        '333': [{ propertyid: 1, int_value: 12 }],
      },
    };
    const t = setup(byContext(json(MEASURED_CONTEXT_2), json(c2)));
    const out = await t.fetcher.read(BUYER, TOKEN);
    expect(out.result).toBe('READ');
    if (out.result !== 'READ') return;
    expect(out.contexts[1]).toEqual({
      contextId: 2,
      assets: [
        { assetId: '111', assetProperties: [] },
        {
          assetId: '222',
          assetProperties: [
            { propertyId: 6, name: '', intValue: null, floatValue: null, stringValue: CERT },
          ],
        },
        {
          assetId: '333',
          assetProperties: [
            { propertyId: 1, name: '', intValue: '12', floatValue: null, stringValue: null },
          ],
        },
      ],
    });
  });

  it.each([
    ['a property list that is a string', { '1': 'x' }],
    ['a property without propertyid', { '1': [{ int_value: 1 }] }],
    ['a wrapper without a list', { '1': { something: [] } }],
    ['a non-numeric asset key', { abc: [] }],
    ['an object value', { '1': [{ propertyid: 1, int_value: { a: 1 } }] }],
  ])(
    'an unrecognised rgAssetProperties shape (%s) → UNREADABLE, never a guessed READ',
    async (_l, props) => {
      const t = setup(
        byContext(
          json({ ...MEASURED_CONTEXT_16, rgAssetProperties: props }),
          json(MEASURED_CONTEXT_2),
        ),
      );
      expect(await t.fetcher.read(BUYER, TOKEN)).toMatchObject({
        result: 'UNREADABLE',
        code: 'STEAM_UNAVAILABLE',
      });
    },
  );

  it('pages with more/more_start (start=) and counts every page in the queue', async () => {
    const t = setup((url) => {
      if (url.searchParams.get('contextid') === '2') return json(MEASURED_CONTEXT_2);
      const start = url.searchParams.get('start');
      if (start === null) {
        return json({ success: true, rgInventory: { '1': {} }, more: true, more_start: 100 });
      }
      expect(start).toBe('100');
      return json({ success: true, rgInventory: { '2': {} }, more: false });
    });
    const out = await t.fetcher.read(BUYER, TOKEN);
    expect(out.result === 'READ' && out.contexts[0].assets.map((a) => a.assetId)).toEqual([
      '1',
      '2',
    ]);
    expect(t.queue.run).toHaveBeenCalledTimes(3);
  });

  it(`more than ${MAX_PARTNER_PAGES} pages → UNREADABLE`, async () => {
    const t = setup(() => json({ success: true, rgInventory: [], more: true, more_start: 5 }));
    expect(await t.fetcher.read(BUYER, TOKEN)).toMatchObject({ result: 'UNREADABLE' });
    expect(t.calls).toHaveLength(MAX_PARTNER_PAGES);
  });

  it('a partial read is NOT READ: context 16 read, context 2 fails → UNREADABLE', async () => {
    const t = setup(byContext(json(MEASURED_CONTEXT_16), json({}, 502)));
    const out = await t.fetcher.read(BUYER, TOKEN);
    expect(out).toEqual({
      result: 'UNREADABLE',
      code: 'STEAM_UNAVAILABLE',
      error: 'Steam answered HTTP 502',
    });
    expect(t.metrics).toEqual(['unreadable']);
  });

  it('the measured "friends only" text → INVALID_LINK (422 shape)', async () => {
    const page = html(
      `<div class="error_page_content">${INVALID_LINK_MARKER}. turkerurganci is not on your Steam friends list.</div>`,
    );
    const t = setup(() => page);
    expect(await t.fetcher.read(BUYER, TOKEN)).toEqual({
      result: 'INVALID_LINK',
      code: 'TRADE_LINK_INVALID',
      error: "Steam refused the buyer's trade link (the link was renewed or is wrong).",
    });
    expect(t.metrics).toEqual(['invalid_link']);
    expect(t.session.refreshAfterRejection).not.toHaveBeenCalled();
  });

  it('the marker inside a successful JSON page (e.g. a name tag) is item data, not INVALID_LINK', async () => {
    const c16 = {
      ...MEASURED_CONTEXT_16,
      rgDescriptions: { '1_0': { fraudwarnings: [`Name Tag: ''${INVALID_LINK_MARKER}''`] } },
    };
    const t = setup(byContext(json(c16), json(MEASURED_CONTEXT_2)));
    expect((await t.fetcher.read(BUYER, TOKEN)).result).toBe('READ');
  });

  it.each([
    ['a 500', json({}, 500)],
    ['a 404', json({}, 404)],
    [
      'broken JSON',
      { status: 200, location: null, contentType: 'application/json', body: '{"suc' },
    ],
    ['success false', json({ success: false, Error: 'x' })],
    ['success 1 (not the measured true)', json({ success: 1, rgInventory: [] })],
    ['no rgInventory', json({ success: true })],
    ['rgInventory null', json({ success: true, rgInventory: null })],
    ['a JSON array', json([1, 2])],
  ])('%s → UNREADABLE STEAM_UNAVAILABLE', async (_label, response) => {
    const t = setup(() => response);
    expect(await t.fetcher.read(BUYER, TOKEN)).toMatchObject({
      result: 'UNREADABLE',
      code: 'STEAM_UNAVAILABLE',
    });
    expect(t.metrics).toEqual(['unreadable']);
  });

  it('a network error → UNREADABLE STEAM_UNAVAILABLE', async () => {
    const t = setup(() => Promise.reject(new TypeError('fetch failed')));
    expect(await t.fetcher.read(BUYER, TOKEN)).toMatchObject({
      result: 'UNREADABLE',
      code: 'STEAM_UNAVAILABLE',
    });
  });

  it('429 → RATE_LIMITED, the account cools down, the request is NOT repeated', async () => {
    const t = setup(() => json({}, 429));
    expect(await t.fetcher.read(BUYER, TOKEN)).toMatchObject({
      result: 'UNREADABLE',
      code: 'RATE_LIMITED',
    });
    expect(t.calls).toHaveLength(1);
    expect(t.queue.recordRateLimited).toHaveBeenCalledTimes(1);
    expect(t.metrics).toEqual(['rate_limited']);
  });

  it('a queue refusal (cool-down / >20 s) → RATE_LIMITED without a Steam call', async () => {
    const t = setup(() => json(MEASURED_CONTEXT_2));
    t.queue.run.mockImplementation(() => {
      throw new PlatformRateLimitedError('cooling down');
    });
    expect(await t.fetcher.read(BUYER, TOKEN)).toMatchObject({
      result: 'UNREADABLE',
      code: 'RATE_LIMITED',
    });
    expect(t.calls).toHaveLength(0);
  });

  it('every read gets ONE deadline 20 s from its start (backend timeout 30 s)', async () => {
    const t = setup(byContext(json(MEASURED_CONTEXT_16), json(MEASURED_CONTEXT_2)));
    const before = Date.now();
    await t.fetcher.read(BUYER, TOKEN);
    const deadlines = t.queue.run.mock.calls.map((c) => c[1] as number);
    expect(new Set(deadlines).size).toBe(1);
    expect(deadlines[0] - before).toBeGreaterThanOrEqual(19_900);
    expect(deadlines[0] - before).toBeLessThanOrEqual(20_100);
  });

  it.each([
    [
      'a login redirect',
      {
        status: 302,
        location: 'https://steamcommunity.com/login/home/',
        contentType: '',
        body: '',
      },
    ],
    ['401', json({}, 401)],
    ['403', json(null, 403)],
    ['HTML instead of JSON', html('<!DOCTYPE html><html><title>Sign In</title></html>')],
  ])('%s → one refresh, the request repeated once, then READ', async (_label, sessionless) => {
    const t = setup((url, call) =>
      call === 1
        ? sessionless
        : byContext(json(MEASURED_CONTEXT_16), json(MEASURED_CONTEXT_2))(url, call),
    );
    expect((await t.fetcher.read(BUYER, TOKEN)).result).toBe('READ');
    expect(t.session.refreshAfterRejection).toHaveBeenCalledTimes(1);
    expect(t.calls.map((u) => u.searchParams.get('contextid'))).toEqual(['16', '16', '2']);
    // Each accepted page ends a rejection streak (PlatformSession.recordPageAccepted).
    expect(t.session.recordPageAccepted).toHaveBeenCalledTimes(2);
  });

  it('still session-less after the refresh → PLATFORM_SESSION_DOWN, counted against the session, no third try', async () => {
    const t = setup(() => json({}, 401));
    expect(await t.fetcher.read(BUYER, TOKEN)).toMatchObject({
      result: 'UNREADABLE',
      code: 'PLATFORM_SESSION_DOWN',
    });
    expect(t.calls).toHaveLength(2);
    expect(t.session.refreshAfterRejection).toHaveBeenCalledTimes(1);
    expect(t.session.recordRejectedAfterRefresh).toHaveBeenCalledTimes(1);
    expect(t.session.recordPageAccepted).not.toHaveBeenCalled();
  });

  it('the refresh itself fails → PLATFORM_SESSION_DOWN, no repeat', async () => {
    const t = setup(() => json({}, 401), { refreshAfterRejection: vi.fn(async () => false) });
    expect(await t.fetcher.read(BUYER, TOKEN)).toMatchObject({ code: 'PLATFORM_SESSION_DOWN' });
    expect(t.calls).toHaveLength(1);
  });

  it('session down (no cookies) → PLATFORM_SESSION_DOWN without a Steam call', async () => {
    const t = setup(() => json(MEASURED_CONTEXT_2), { state: 'down', cookies: vi.fn(() => null) });
    expect(await t.fetcher.read(BUYER, TOKEN)).toMatchObject({ code: 'PLATFORM_SESSION_DOWN' });
    expect(t.calls).toHaveLength(0);
  });

  it('not configured → PLATFORM_SESSION_NOT_CONFIGURED without a Steam call', async () => {
    const t = setup(() => json(MEASURED_CONTEXT_2), {
      state: 'not_configured',
      cookies: vi.fn(() => null),
    });
    expect(await t.fetcher.read(BUYER, TOKEN)).toMatchObject({
      result: 'UNREADABLE',
      code: 'PLATFORM_SESSION_NOT_CONFIGURED',
    });
    expect(t.calls).toHaveLength(0);
    expect(t.metrics).toEqual(['unreadable']);
  });

  it('an allowlist refusal is a programming error — it propagates, it is not "Steam unavailable"', async () => {
    const t = setup(() => {
      throw new PlatformRequestNotAllowedError(
        'POST',
        'https://steamcommunity.com/tradeoffer/new/send',
      );
    });
    await expect(t.fetcher.read(BUYER, TOKEN)).rejects.toBeInstanceOf(
      PlatformRequestNotAllowedError,
    );
  });

  it('T172h: the measured Referer-less 401 body is read as a lost session (refresh, one repeat, rejected set)', async () => {
    // 2026-12-09: Steam gives this same answer to a session-less request and to
    // a request without the trade offer page Referer.
    const measured401: PlatformHttpResponse = {
      status: 401,
      location: null,
      contentType: 'application/json; charset=utf-8',
      body: '{"success":false,"error":"missing required parameter"}',
    };
    const t = setup(() => measured401);
    expect(await t.fetcher.read(BUYER, TOKEN)).toEqual({
      result: 'UNREADABLE',
      code: 'PLATFORM_SESSION_DOWN',
      error: 'Steam answered as if the platform account were not logged in.',
    });
    expect(t.session.refreshAfterRejection).toHaveBeenCalledTimes(1);
    expect(t.session.recordRejectedAfterRefresh).toHaveBeenCalledTimes(1);
    expect(t.calls).toHaveLength(2);
  });

  it('logs partner, contexts, result and duration — never the token or a cookie', async () => {
    const t = setup(byContext(json(MEASURED_CONTEXT_16), json(MEASURED_CONTEXT_2)));
    await t.fetcher.read(BUYER, TOKEN);
    const t2 = setup(() => json({}, 429));
    await t2.fetcher.read(BUYER, TOKEN);
    const text = JSON.stringify([...t.logs, ...t2.logs]);
    expect(text).toContain(BUYER);
    expect(text).toContain('durationMs');
    expect(text).not.toContain(TOKEN);
    expect(text).not.toContain(COOKIES.sessionId);
    expect(text).not.toContain(COOKIES.steamLoginSecure);
  });
});

/**
 * T172h — acceptance criteria (1) and (5): the REAL PlatformHttpClient under the
 * fetcher (only fetch is a fake). Every request Steam would see — both
 * contexts, every page, the repeat after a refresh — carries the trade offer
 * page Referer of the buyer being read; the page itself is never requested.
 */
describe('PartnerInventoryFetcher + PlatformHttpClient — Referer on every request (T172h)', () => {
  const REFERER = `https://steamcommunity.com/tradeoffer/new/?partner=1093007682&token=${TOKEN}`;

  function wire(answer: (url: URL, call: number) => PlatformHttpResponse) {
    const sent: { url: URL; headers: Record<string, string> }[] = [];
    const fetchImpl = vi.fn(async (input: string | URL | Request, init?: RequestInit) => {
      const url = new URL(String(input));
      sent.push({ url, headers: init?.headers as Record<string, string> });
      const a = answer(url, sent.length);
      return new Response(a.body, {
        status: a.status,
        headers: a.contentType === '' ? {} : { 'content-type': a.contentType },
      });
    });
    const session = {
      state: 'up' as const,
      cookies: () => COOKIES,
      refreshAfterRejection: vi.fn(async () => true),
      recordRejectedAfterRefresh: vi.fn(),
      recordPageAccepted: vi.fn(),
    };
    const fetcher = new PartnerInventoryFetcher({
      session,
      queue: { run: (fn) => fn(), recordRateLimited: () => {}, recordAccepted: () => {} },
      http: new PlatformHttpClient({ fetchImpl: fetchImpl as unknown as typeof fetch }),
      log: { info: vi.fn(), warn: vi.fn(), error: vi.fn(), debug: vi.fn() } as unknown as Logger,
    });
    return { fetcher, sent, session };
  }

  it('paged context 16, a 401 on page 2 + refresh + repeat, then context 2: all four requests carry the Referer', async () => {
    const t = wire((url, call) => {
      if (url.searchParams.get('contextid') === '2') return json(MEASURED_CONTEXT_2);
      if (call === 1) {
        return json({ success: true, rgInventory: { '1': {} }, more: true, more_start: 1 });
      }
      if (call === 2) return json({ success: false, error: 'missing required parameter' }, 401);
      return json({ success: true, rgInventory: { '2': {} }, more: false });
    });
    const out = await t.fetcher.read(BUYER, TOKEN);
    expect(out.result === 'READ' && out.contexts[0].assets.map((a) => a.assetId)).toEqual([
      '1',
      '2',
    ]);
    expect(t.session.refreshAfterRejection).toHaveBeenCalledTimes(1);
    expect(
      t.sent.map((s) => [s.url.searchParams.get('contextid'), s.url.searchParams.get('start')]),
    ).toEqual([
      ['16', null],
      ['16', '1'],
      ['16', '1'],
      ['2', null],
    ]);
    for (const s of t.sent) {
      expect(s.headers.Referer).toBe(REFERER);
      // T172q — and the language header, on every page and the repeat.
      expect(s.headers['Accept-Language']).toBe('en-US');
      expect(`${s.url.origin}${s.url.pathname}`).toBe(
        'https://steamcommunity.com/tradeoffer/new/partnerinventory/',
      );
    }
  });

  it('the Referer names the buyer being read, not a previous one', async () => {
    const t = wire(() => json(MEASURED_CONTEXT_2));
    await t.fetcher.read('76561197960265729', 'Zz9');
    expect(t.sent.map((s) => s.headers.Referer)).toEqual([
      'https://steamcommunity.com/tradeoffer/new/?partner=1&token=Zz9',
      'https://steamcommunity.com/tradeoffer/new/?partner=1&token=Zz9',
    ]);
  });
});
