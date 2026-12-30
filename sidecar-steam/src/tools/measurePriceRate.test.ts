import { EventEmitter } from 'node:events';
import { existsSync, mkdtempSync, readFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { afterAll, afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { MAX_CONSECUTIVE_FAILURES, PROBE_INTERVAL_MS } from './measureInventoryRate.js';
import {
  ITEM_NAMES,
  MAX_REQUESTS,
  MAX_TOTAL_MINUTES,
  describeSummary,
  measure,
  parseArgs,
  run,
  type Endpoint,
  type PriceMeasureSummary,
  type PriceRequestRecord,
} from './measurePriceRate.js';

/**
 * T188 — the Ö2/Ö3 measurement tool against a scripted Steam and a fake clock
 * (08 §11.10). Nothing here reaches Steam; importing the tool starts nothing.
 */
const STEAM_ID = '76561198000000001';
const dir = mkdtempSync(join(tmpdir(), 'measure-price-'));
afterAll(() => rmSync(dir, { recursive: true, force: true }));

type Answer = { status: number; body: string } | Error;
const price: Answer = { status: 200, body: '{"success":true,"median_price":"$13.10"}' };
const inventory: Answer = {
  status: 200,
  body: '{"success":1,"total_inventory_count":1,"assets":[{"assetid":"1","classid":"1"}],"descriptions":[{"classid":"1","instanceid":"0"}]}',
};
const blocked: Answer = { status: 429, body: 'null' };
const normal = (endpoint: Endpoint): Answer => (endpoint === 'price' ? price : inventory);

/** `n`: how often that endpoint was asked. */
function scripted(answer: (endpoint: Endpoint, n: number) => Answer) {
  const asked: { url: string; at: number; headers: unknown }[] = [];
  const counts = { price: 0, inventory: 0 };
  const fetchImpl = vi.fn((url: string, init?: RequestInit) => {
    asked.push({ url, at: Date.now(), headers: init?.headers });
    const endpoint: Endpoint = url.includes('/market/priceoverview/') ? 'price' : 'inventory';
    counts[endpoint] += 1;
    const next = answer(endpoint, counts[endpoint]);
    return next instanceof Error
      ? Promise.reject(next)
      : Promise.resolve(new Response(next.body, { status: next.status }));
  });
  return { asked, fetchImpl: fetchImpl as unknown as typeof fetch };
}

const args = (...extra: string[]) =>
  parseArgs(['--steam-id', STEAM_ID, '--out', join(dir, 'unused.jsonl'), ...extra]);

async function play(answer: (endpoint: Endpoint, n: number) => Answer, ...extra: string[]) {
  const steam = scripted(answer);
  const records: PriceRequestRecord[] = [];
  let summary: PriceMeasureSummary | undefined;
  void measure(args(...extra), {
    fetchImpl: steam.fetchImpl,
    record: (line) => records.push(line),
  }).then((result) => (summary = result));
  // Longer than any run may take: a tool that ignored its limits would send more.
  await vi.advanceTimersByTimeAsync((MAX_TOTAL_MINUTES + 60) * 60_000);
  if (!summary) throw new Error('the measurement did not end');
  return { records, summary, asked: steam.asked };
}

describe('measurePriceRate arguments', () => {
  it('takes Ö3 as the default plan, one rate for the inventory; limits can only be lowered', () => {
    expect(args()).toMatchObject({
      push: 'price',
      rates: [5, 10, 20],
      minutesPerRate: 60,
      maxRequests: MAX_REQUESTS,
      maxMinutes: MAX_TOTAL_MINUTES,
      confirmLive: false,
    });
    expect(args('--push', 'inventory').rates).toEqual([14]);
    expect(() => args('--max-requests', String(MAX_REQUESTS + 1))).toThrow(/1 to 2300/);
    expect(() => args('--minutes-per-rate', '61')).toThrow(/1 to 60/);
  });

  it.each([
    [['--rates', '21']],
    [['--rates', '10,5']],
    [['--push', 'market']],
    [['--push']],
    [['--force', 'x']],
  ])('refuses %j', (extra) => {
    expect(() => args(...extra)).toThrow();
  });

  it('needs a SteamID64 and an output file', () => {
    expect(() => parseArgs(['--out', 'x'])).toThrow(/Usage/);
    expect(() => parseArgs(['--steam-id', STEAM_ID])).toThrow(/Usage/);
  });
});

describe('measurePriceRate against a scripted Steam', () => {
  beforeEach(() => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date('2026-12-30T00:00:00Z'));
  });
  afterEach(() => vi.useRealTimers());

  it('the full Ö3 plan fits under the limits and holds each rate evenly', async () => {
    const { records, summary, asked } = await play(normal);
    expect(summary).toMatchObject({
      endReason: 'all_rates_clean',
      requests: 2_101,
      firstBlock: null,
      otherEndpoint: null,
    });
    const perRate = (rate: number) => records.filter((r) => r.ratePerMinute === rate).length;
    expect([5, 10, 20].map(perRate)).toEqual([300, 600, 1_200]);
    const gaps = asked.slice(2).map((a, i) => a.at - asked[i + 1].at);
    expect(Math.min(...gaps)).toBe(3_000);
    expect(records[0]).toMatchObject({ phase: 'before', endpoint: 'inventory', answered: true });
  });

  it("sends the backend client's address with the Steam language header", async () => {
    const { asked } = await play(normal, '--rates', '5', '--minutes-per-rate', '2');
    expect(asked[1].url).toBe(
      'https://steamcommunity.com/market/priceoverview/?appid=730&currency=1' +
        `&market_hash_name=${encodeURIComponent(ITEM_NAMES[1])}`,
    );
    expect(asked[1].headers).toEqual({ 'Accept-Language': 'en-US' });
    expect(new Set(asked.slice(1).map((a) => a.url)).size).toBe(ITEM_NAMES.length);
  });

  it.each<[Answer, PriceMeasureSummary['otherEndpoint']]>([
    [inventory, 'still_open'],
    [blocked, 'also_blocked'],
    [{ status: 500, body: '' }, 'unclear'],
    [new TypeError('fetch failed'), 'unclear'],
  ])('asks the inventory right after the price is blocked (%#)', async (answer, expected) => {
    const { records, summary } = await play((endpoint, n) => {
      if (endpoint === 'inventory') return n === 1 ? inventory : answer;
      return n >= 3 && n <= 4 ? blocked : price;
    });
    expect(records.map((r) => [r.phase, r.endpoint, r.status])).toEqual([
      ['before', 'inventory', 200],
      ['rate', 'price', 200],
      ['rate', 'price', 200],
      ['rate', 'price', 429],
      ['after_block', 'inventory', answer instanceof Error ? null : answer.status],
      ['recovery', 'price', 429],
      ['recovery', 'price', 200],
    ]);
    expect(records[4].at).toBe(records[3].at);
    expect(summary).toMatchObject({
      endReason: 'block_lifted',
      otherEndpoint: expected,
      firstBlock: { ratePerMinute: 5, requestsBefore: 2 },
      blockSeconds: { min: PROBE_INTERVAL_MS / 1000, max: (2 * PROBE_INTERVAL_MS) / 1000 },
    });
    expect(summary.rates.map((r) => r.result)).toEqual(['blocked', 'not_run', 'not_run']);
    expect(describeSummary(summary)).toContain(`right after it: ${expected}.`);
  });

  it('the other direction: the inventory is pushed and the price asked after its block', async () => {
    const { records, summary } = await play(
      (endpoint, n) => (endpoint === 'inventory' && n === 2 ? blocked : normal(endpoint)),
      '--push',
      'inventory',
    );
    expect(records.map((r) => [r.phase, r.endpoint])).toEqual([
      ['before', 'price'],
      ['rate', 'inventory'],
      ['rate', 'inventory'],
      ['after_block', 'price'],
      ['recovery', 'inventory'],
    ]);
    expect(summary).toMatchObject({ push: 'inventory', otherEndpoint: 'still_open' });
  });

  it('does not start when the other endpoint cannot be read', async () => {
    const { summary } = await play((e) => (e === 'inventory' ? blocked : price));
    expect(summary).toMatchObject({ endReason: 'other_endpoint_unreadable', requests: 1 });
  });

  it('never passes the request or the time limit', async () => {
    const stuck = (e: Endpoint): Answer => (e === 'price' ? blocked : inventory);
    expect((await play(normal, '--max-requests', '7')).asked).toHaveLength(7);
    const probes = await play(stuck, '--max-requests', '5');
    expect(probes.asked).toHaveLength(5);
    expect(probes.summary).toMatchObject({
      endReason: 'request_limit',
      blockSeconds: { max: null },
    });
    // The limit falls on the block itself: the other endpoint is not asked.
    expect((await play(stuck, '--max-requests', '2')).summary).toMatchObject({
      endReason: 'request_limit',
      requests: 2,
      otherEndpoint: null,
    });
    expect((await play(stuck, '--max-minutes', '9')).summary).toMatchObject({
      endReason: 'time_limit',
      requests: 7,
    });
  });

  it('gives up when prices keep failing without a 429', async () => {
    const { summary } = await play((e) =>
      e === 'price' ? { status: 200, body: '{"success":false}' } : inventory,
    );
    expect(summary).toMatchObject({
      endReason: 'too_many_failures',
      requests: 1 + MAX_CONSECUTIVE_FAILURES,
      firstBlock: null,
    });
  });
});

describe('measurePriceRate run', () => {
  const runArgs = (out: string, ...extra: string[]) => [
    '--steam-id',
    STEAM_ID,
    '--out',
    out,
    ...extra,
  ];

  it('without --confirm-live: the plan, no request, no file', async () => {
    const steam = scripted(normal);
    const out = join(dir, 'dry.jsonl');
    let text = '';
    await run(runArgs(out), {
      fetchImpl: steam.fetchImpl,
      write: (t) => (text += t),
      signals: new EventEmitter(),
    });
    expect(steam.asked).toEqual([]);
    expect(existsSync(out)).toBe(false);
    expect(text).toContain('2100 reads, 180 min');
    expect(text).toContain('Nothing was sent');
  });

  it('writes one line per request and the summary; a signal ends it; no SteamID', async () => {
    const signals = new EventEmitter();
    const steam = scripted((endpoint, n) => {
      if (endpoint === 'price' && n === 1) setImmediate(() => signals.emit('SIGTERM'));
      return normal(endpoint);
    });
    const out = join(dir, 'run.jsonl');
    let text = '';
    await run(runArgs(out, '--confirm-live'), {
      fetchImpl: steam.fetchImpl,
      write: (t) => (text += t),
      signals,
    });
    const written = readFileSync(out, 'utf8');
    const lines = written
      .trimEnd()
      .split('\n')
      .map((line) => JSON.parse(line));
    expect(lines.map((l) => l.type)).toEqual(['request', 'request', 'summary']);
    expect(lines[2]).toMatchObject({ endReason: 'stopped', requests: 2 });
    expect(written + text).not.toContain(STEAM_ID);
  });
});
