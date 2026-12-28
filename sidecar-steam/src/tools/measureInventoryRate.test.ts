import { EventEmitter } from 'node:events';
import { existsSync, mkdtempSync, readFileSync, rmSync } from 'node:fs';
import { createServer, type IncomingHttpHeaders } from 'node:http';
import type { AddressInfo } from 'node:net';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { afterAll, afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
  MAX_CONSECUTIVE_FAILURES,
  MAX_REQUESTS,
  MAX_TOTAL_MINUTES,
  PROBE_INTERVAL_MS,
  REQUEST_TIMEOUT_MS,
  describeSummary,
  measure,
  parseArgs,
  run,
  type MeasureSummary,
  type RequestRecord,
} from './measureInventoryRate.js';

/**
 * T185 — the Ö1 measurement tool against a scripted Steam and a fake clock
 * (08 §11.10). Nothing here reaches Steam; importing the tool starts nothing.
 */
const STEAM_ID = '76561198000000001';
const dir = mkdtempSync(join(tmpdir(), 'measure-inventory-'));
afterAll(() => rmSync(dir, { recursive: true, force: true }));

type Answer = { status: number; body: string } | 'hang' | Error;
const inventory = (items: number, total = items): Answer => ({
  status: 200,
  body: JSON.stringify({
    success: 1,
    total_inventory_count: total,
    assets: Array.from({ length: items }, (_, i) => ({ assetid: `${i}`, classid: '1' })),
    descriptions: [{ classid: '1', instanceid: '0' }],
    ...(total > items ? { more_items: 1, last_assetid: `${items - 1}` } : {}),
  }),
});
const blocked: Answer = { status: 429, body: 'null' };

function scripted(answer: (n: number) => Answer) {
  const sentAt: number[] = [];
  const fetchImpl = vi.fn((_url: string, init?: { signal?: AbortSignal }) => {
    sentAt.push(Date.now());
    const next = answer(sentAt.length);
    if (next instanceof Error) return Promise.reject(next);
    if (next === 'hang') {
      return new Promise((_, reject) => {
        init?.signal?.addEventListener('abort', () => reject(new Error('aborted')));
      });
    }
    return Promise.resolve(new Response(next.body, { status: next.status }));
  });
  return { sentAt, fetchImpl: fetchImpl as unknown as typeof fetch };
}

const args = (...extra: string[]) =>
  parseArgs(['--steam-id', STEAM_ID, '--out', join(dir, 'unused.jsonl'), ...extra]);

async function play(answer: (n: number) => Answer, ...extra: string[]) {
  const steam = scripted(answer);
  const records: RequestRecord[] = [];
  const startedAt = Date.now();
  let summary: MeasureSummary | undefined;
  void measure(args(...extra), {
    fetchImpl: steam.fetchImpl,
    record: (line) => records.push(line),
  }).then((result) => (summary = result));
  // Longer than any run may take: a tool that ignored its limits would send more.
  await vi.advanceTimersByTimeAsync((MAX_TOTAL_MINUTES + 60) * 60_000);
  if (!summary) throw new Error('the measurement did not end');
  return { records, summary, sentAt: steam.sentAt.map((at) => at - startedAt) };
}

describe('measureInventoryRate arguments', () => {
  it('takes Ö1 as the default plan; the limits can only be lowered', () => {
    expect(args()).toMatchObject({
      rates: [4, 6, 10, 14],
      minutesPerRate: 120,
      maxRequests: MAX_REQUESTS,
      maxMinutes: MAX_TOTAL_MINUTES,
      confirmLive: false,
    });
    expect(args('--max-requests', '5').maxRequests).toBe(5);
    expect(() => args('--max-requests', String(MAX_REQUESTS + 1))).toThrow(/1 to 4200/);
    expect(() => args('--max-minutes', String(MAX_TOTAL_MINUTES + 1))).toThrow(/1 to 540/);
    expect(() => args('--minutes-per-rate', '121')).toThrow(/1 to 120/);
  });

  it.each([
    [['--rates', '15']],
    [['--rates', '0']],
    [['--rates', '6,4']],
    [['--rates', '']],
    [['--max-requests', '1.5']],
    [['--max-requests']],
    [['--force', 'x']],
  ])('refuses %j', (extra) => {
    expect(() => args(...extra)).toThrow();
  });

  it('needs a SteamID64 and an output file', () => {
    expect(() => parseArgs(['--out', 'x'])).toThrow(/Usage/);
    expect(() => parseArgs(['--steam-id', '123', '--out', 'x'])).toThrow(/Usage/);
    expect(() => parseArgs(['--steam-id', STEAM_ID])).toThrow(/Usage/);
    expect(() => parseArgs(['--steam-id', STEAM_ID, '--out', '--confirm-live'])).toThrow(/Usage/);
  });
});

describe('measureInventoryRate against a scripted Steam', () => {
  beforeEach(() => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date('2026-12-28T00:00:00Z'));
  });
  afterEach(() => vi.useRealTimers());

  it('holds each rate evenly for its time, lowest first', async () => {
    const { records, summary, sentAt } = await play(() => inventory(3), '--minutes-per-rate', '10');
    const perRate = (rate: number) => records.filter((r) => r.ratePerMinute === rate).length;
    expect([4, 6, 10, 14].map(perRate)).toEqual([40, 60, 100, 140]);
    const gaps = sentAt.slice(1).map((at, i) => at - sentAt[i]);
    expect(gaps.slice(0, 39).every((gap) => gap === 15_000)).toBe(true);
    expect(Math.min(...gaps)).toBe(Math.ceil(60_000 / 14));
    expect(records[0]).toEqual({
      type: 'request',
      phase: 'rate',
      ratePerMinute: 4,
      at: '2026-12-28T00:00:00.000Z',
      durationMs: 0,
      status: 200,
      items: 3,
      totalItems: 3,
      error: null,
    });
    expect(summary).toMatchObject({
      endReason: 'all_rates_clean',
      requests: 340,
      firstBlock: null,
      blockSeconds: null,
    });
    expect(describeSummary(summary)).toContain('No 429.');
  });

  it('the full Ö1 plan fits under the limits', async () => {
    const { summary } = await play(() => inventory(1));
    expect(summary).toMatchObject({ endReason: 'all_rates_clean', requests: 4_080 });
  });

  it('one request per read, also when the inventory has more pages', async () => {
    const { records, sentAt } = await play(
      () => inventory(2, 2_500),
      '--rates',
      '4',
      '--minutes-per-rate',
      '1',
    );
    expect(records).toHaveLength(4);
    expect(sentAt).toHaveLength(4);
    expect(records[0]).toMatchObject({ status: 200, items: 2, totalItems: 2_500, error: null });
  });

  it('the first 429 ends the rates; sparse probes find when the block lifts', async () => {
    // 4/min for a minute, then the 3rd read of 6/min is refused, and two probes.
    const { records, summary, sentAt } = await play(
      (n) => (n >= 7 && n <= 9 ? blocked : inventory(1)),
      '--minutes-per-rate',
      '1',
    );
    expect(records.map((r) => [r.phase, r.ratePerMinute, r.status])).toEqual([
      ...Array(4).fill(['rate', 4, 200]),
      ...Array(2).fill(['rate', 6, 200]),
      ['rate', 6, 429],
      ['recovery', 6, 429],
      ['recovery', 6, 429],
      ['recovery', 6, 200],
    ]);
    expect(sentAt.slice(7).map((at) => at - sentAt[6])).toEqual([
      PROBE_INTERVAL_MS,
      2 * PROBE_INTERVAL_MS,
      3 * PROBE_INTERVAL_MS,
    ]);
    expect(summary).toMatchObject({
      endReason: 'block_lifted',
      requests: 10,
      firstBlock: { at: '2026-12-28T00:01:20.000Z', ratePerMinute: 6, requestsBefore: 6 },
      blockSeconds: { min: 240, max: 360 },
    });
    expect(summary.rates.map((r) => r.result)).toEqual(['clean', 'blocked', 'not_run', 'not_run']);
    expect(describeSummary(summary)).toContain('lifted between 240 and 360 s');
  });

  it('an error while blocked is not taken for the end of the block', async () => {
    const { summary } = await play((n) => {
      if (n === 1) return blocked;
      if (n === 2) return new TypeError('fetch failed');
      return n === 3 ? { status: 200, body: '<html></html>' } : inventory(1);
    });
    expect(summary).toMatchObject({ requests: 4, blockSeconds: { min: 0, max: 360 } });
  });

  it('never sends more than the request limit, probes included', async () => {
    const clean = await play(() => inventory(1), '--max-requests', '7');
    expect(clean.sentAt).toHaveLength(7);
    expect(clean.summary.endReason).toBe('request_limit');
    expect(clean.summary.rates[0].result).toBe('cut_short');

    const stuck = await play(() => blocked, '--max-requests', '5');
    expect(stuck.sentAt).toHaveLength(5);
    expect(stuck.summary).toMatchObject({
      endReason: 'request_limit',
      blockSeconds: { min: 480, max: null },
    });
    expect(describeSummary(stuck.summary)).toContain('the end was not seen');
  });

  it('sends nothing past the time limit, probes included', async () => {
    for (const answer of [inventory(1), blocked]) {
      const { summary, sentAt } = await play(() => answer, '--max-minutes', '9');
      expect(summary.endReason).toBe('time_limit');
      expect(Math.max(...sentAt)).toBeLessThan(9 * 60_000);
      expect(Math.max(...sentAt)).toBeGreaterThanOrEqual(8 * 60_000);
    }
  });

  it('a network error and a request without an answer are recorded and do not stop it', async () => {
    const refused = Object.assign(new TypeError(`fetch failed ${STEAM_ID}`), {
      cause: { code: 'ECONNRESET' },
    });
    const { records, summary } = await play(
      (n) => (n === 1 ? refused : n === 2 ? 'hang' : inventory(1)),
      '--rates',
      '14',
      '--minutes-per-rate',
      '1',
    );
    expect(records[0]).toMatchObject({ status: null, items: null, error: 'network: ECONNRESET' });
    expect(records[1]).toMatchObject({
      status: null,
      error: 'timeout',
      durationMs: REQUEST_TIMEOUT_MS,
    });
    expect(records[2]).toMatchObject({ status: 200, error: null });
    // The read after the hanging one starts at once, not in a burst.
    const at = records.map((r) => Date.parse(r.at));
    expect(at[2] - at[1]).toBe(REQUEST_TIMEOUT_MS);
    expect(at[3] - at[2]).toBe(Math.ceil(60_000 / 14));
    expect(summary).toMatchObject({ endReason: 'all_rates_clean', firstBlock: null });
    expect(JSON.stringify([records, summary])).not.toContain(STEAM_ID);
  });

  it('gives up when reads keep failing without a 429', async () => {
    const { summary } = await play(() => ({ status: 403, body: 'null' }));
    expect(summary).toMatchObject({
      endReason: 'too_many_failures',
      requests: MAX_CONSECUTIVE_FAILURES,
      firstBlock: null,
    });
  });

  it.each([
    ['between two reads', () => inventory(1), 1],
    ['between two probes', () => blocked, 1],
  ])('stopped %s: no new request, and a summary', async (_when, answer, sent) => {
    const steam = scripted(answer);
    const stop = new AbortController();
    let summary: MeasureSummary | undefined;
    void measure(args(), {
      fetchImpl: steam.fetchImpl,
      record: () => {},
      stop: stop.signal,
    }).then((result) => (summary = result));
    await vi.advanceTimersByTimeAsync(1_000);
    stop.abort();
    // No time passes: the wait itself is cut short.
    await vi.advanceTimersByTimeAsync(0);
    expect(summary).toMatchObject({ endReason: 'stopped', requests: sent });
    await vi.advanceTimersByTimeAsync(60 * 60_000);
    expect(steam.sentAt).toHaveLength(sent);
  });
});

describe('measureInventoryRate run', () => {
  const runArgs = (out: string, ...extra: string[]) => [
    '--steam-id',
    STEAM_ID,
    '--out',
    out,
    ...extra,
  ];

  it('without --confirm-live: the plan, no request, no file', async () => {
    const steam = scripted(() => inventory(1));
    const out = join(dir, 'dry.jsonl');
    let text = '';
    await run(runArgs(out), {
      fetchImpl: steam.fetchImpl,
      write: (t) => (text += t),
      signals: new EventEmitter(),
    });
    expect(steam.sentAt).toEqual([]);
    expect(existsSync(out)).toBe(false);
    expect(text).toContain('4080 reads, 480 min');
    expect(text).toContain('Nothing was sent');
  });

  it('over a real connection: the service’s request, one line per read, then the summary', async () => {
    const seen: { url: string; headers: IncomingHttpHeaders }[] = [];
    const server = createServer((req, res) => {
      seen.push({ url: String(req.url), headers: req.headers });
      res.setHeader('Content-Type', 'application/json');
      res.end((inventory(2) as { body: string }).body);
    });
    await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
    const port = (server.address() as AddressInfo).port;
    const asked: string[] = [];
    const fetchImpl = ((input: string, init?: RequestInit) => {
      const url = new URL(input);
      asked.push(url.origin);
      return fetch(`http://127.0.0.1:${port}${url.pathname}${url.search}`, init);
    }) as unknown as typeof fetch;
    const out = join(dir, 'run.jsonl');
    let text = '';
    const live = runArgs(out, '--confirm-live', '--max-requests', '1');
    try {
      const signals = new EventEmitter();
      await run(live, { fetchImpl, write: (t) => (text += t), signals });
      // A second run does not write into the first one's file, nor send anything.
      await expect(run(live, { fetchImpl, write: () => {}, signals })).rejects.toThrow(/EEXIST/);
    } finally {
      server.closeAllConnections();
      await new Promise((resolve) => server.close(resolve));
    }

    expect(asked).toEqual(['https://steamcommunity.com']);
    expect(seen).toHaveLength(1);
    expect(seen[0].url).toBe(`/inventory/${STEAM_ID}/730/2?l=english&count=1000`);
    expect(seen[0].headers['accept-language']).toBe('en-US');
    const written = readFileSync(out, 'utf8');
    const lines = written
      .trimEnd()
      .split('\n')
      .map((line) => JSON.parse(line));
    expect(lines).toHaveLength(2);
    expect(lines[0]).toMatchObject({ type: 'request', status: 200, items: 2, error: null });
    expect(lines[1]).toMatchObject({ type: 'summary', endReason: 'request_limit', requests: 1 });
    expect(written + text).not.toContain(STEAM_ID);
    expect(text).toContain('Ended: request_limit, 1 requests.');
  });

  it.each(['SIGINT', 'SIGTERM'])(
    '%s cuts the request under way, sends no other and writes the summary',
    async (name) => {
      const signals = new EventEmitter();
      const steam = scripted(() => {
        setImmediate(() => signals.emit(name));
        return 'hang';
      });
      const out = join(dir, `${name}.jsonl`);
      let text = '';
      const startedAt = Date.now();
      await run(runArgs(out, '--confirm-live'), {
        fetchImpl: steam.fetchImpl,
        write: (t) => (text += t),
        signals,
      });
      // Cut by the signal, not by the request's own time limit.
      expect(Date.now() - startedAt).toBeLessThan(REQUEST_TIMEOUT_MS / 2);
      expect(steam.sentAt).toHaveLength(1);
      const lines = readFileSync(out, 'utf8')
        .trimEnd()
        .split('\n')
        .map((line) => JSON.parse(line));
      expect(lines).toHaveLength(2);
      expect(lines[0]).toMatchObject({ type: 'request', status: null, error: 'stopped' });
      expect(lines[1]).toMatchObject({ type: 'summary', endReason: 'stopped', requests: 1 });
      expect(lines[1].rates[0]).toMatchObject({ result: 'cut_short', requests: 1 });
      expect(text).toContain('Ended: stopped, 1 requests.');
      expect(signals.listenerCount(name)).toBe(0);
    },
  );

  it('does not follow a redirect: one request, a failed read', async () => {
    let asked = 0;
    const server = createServer((req, res) => {
      asked += 1;
      res.writeHead(302, { Location: String(req.url) }).end();
    });
    await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
    const port = (server.address() as AddressInfo).port;
    const fetchImpl = ((input: string, init?: RequestInit) => {
      const url = new URL(input);
      return fetch(`http://127.0.0.1:${port}${url.pathname}${url.search}`, init);
    }) as unknown as typeof fetch;
    const records: RequestRecord[] = [];
    try {
      await measure(args('--max-requests', '1'), {
        fetchImpl,
        record: (line) => records.push(line),
      });
    } finally {
      server.closeAllConnections();
      await new Promise((resolve) => server.close(resolve));
    }
    expect(asked).toBe(1);
    expect(records[0]).toMatchObject({ status: 302, items: null, error: 'redirect' });
  });
});
