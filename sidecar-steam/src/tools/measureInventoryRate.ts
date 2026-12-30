import { appendFileSync, writeFileSync } from 'node:fs';
import { HttpInventoryFetcher } from '../trade/HttpInventoryFetcher.js';
import { INVENTORY_LANGUAGE } from '../trade/InventoryService.js';

/**
 * T185 — measurement Ö1 (08 §11.10): how fast this machine's IP can read a
 * public inventory before Steam blocks it, and how long the block lasts. Run by
 * a person, with the owner's approval (T217; DEPLOY_RUNBOOK §Q.7); never by the
 * service, and never against Steam in tests.
 *
 *   node dist/tools/measureInventoryRate.js --steam-id <own account> --out <file.jsonl>
 *     [--rates 4,6,10,14] [--minutes-per-rate 120]
 *     [--max-requests 4200] [--max-minutes 540] [--confirm-live]
 *
 * <list>
 *   <item>Without `--confirm-live` it prints the plan and sends nothing.</item>
 *   <item>Each rate is held for `--minutes-per-rate`, lowest first. One read = one
 *   request (first page, no retry), the same request the service sends.</item>
 *   <item>The first 429 ends the rate AND the ones above it: a higher rate would
 *   only be blocked again. Then one probe every {@link PROBE_INTERVAL_MS} until
 *   Steam answers with the inventory; the lift time is known to within one
 *   probe interval.</item>
 *   <item>The defaults of the two `--max-…` options are also their ceilings.</item>
 *   <item>`SIGINT` / `SIGTERM` stop it: no new request, the one under way is cut
 *   off, and the summary of what was measured is written.</item>
 *   <item>Redirects are not followed, so one read never becomes several requests;
 *   a 3xx answer is a failed read.</item>
 * </list>
 *
 * <para>
 * The block hits the whole IP, so also the P2P reads of a service running
 * behind it. The SteamID goes only into the request, never into the output.
 * </para>
 */

export const MINUTE_MS = 60_000;
export const DEFAULT_RATES = [4, 6, 10, 14] as const;
const MAX_RATE = 14;
const MAX_MINUTES_PER_RATE = 120;
/** The full plan is 4,080 reads in 8 hours; the rest is room for the probes. */
export const MAX_REQUESTS = 4_200;
export const MAX_TOTAL_MINUTES = 540;
/** Sparse on purpose: 15 s apart kept the block alive (measured 2026-08-13). */
export const PROBE_INTERVAL_MS = 2 * MINUTE_MS;
/** Same limit as the service's marketplace requests (08 §11.2). */
export const REQUEST_TIMEOUT_MS = 10_000;
/** Reads that fail without a 429 (private inventory, Steam down) measure nothing. */
export const MAX_CONSECUTIVE_FAILURES = 10;

export const STEAM_ID64_REGEX = /^7656119[0-9]{10}$/;
const USAGE =
  'Usage: measureInventoryRate --steam-id <SteamID64> --out <new .jsonl file> ' +
  '[--rates 4,6,10,14] [--minutes-per-rate 120] [--max-requests 4200] [--max-minutes 540] ' +
  '[--confirm-live]';

export interface MeasureArgs {
  steamId: string;
  out: string;
  rates: number[];
  minutesPerRate: number;
  maxRequests: number;
  maxMinutes: number;
  confirmLive: boolean;
}

export function parseArgs(argv: readonly string[]): MeasureArgs {
  const args: MeasureArgs = {
    steamId: '',
    out: '',
    rates: [...DEFAULT_RATES],
    minutesPerRate: MAX_MINUTES_PER_RATE,
    maxRequests: MAX_REQUESTS,
    maxMinutes: MAX_TOTAL_MINUTES,
    confirmLive: false,
  };
  for (let i = 0; i < argv.length; i++) {
    const name = argv[i];
    if (name === '--confirm-live') {
      args.confirmLive = true;
      continue;
    }
    const value = argv[i + 1] ?? '';
    if (name === '--steam-id') args.steamId = value;
    else if (name === '--out') args.out = value.trim();
    else if (name === '--rates') {
      args.rates = value.split(',').map((rate) => wholeNumber(name, rate, MAX_RATE));
    } else if (name === '--minutes-per-rate') {
      args.minutesPerRate = wholeNumber(name, value, MAX_MINUTES_PER_RATE);
    } else if (name === '--max-requests') {
      args.maxRequests = wholeNumber(name, value, MAX_REQUESTS);
    } else if (name === '--max-minutes') {
      args.maxMinutes = wholeNumber(name, value, MAX_TOTAL_MINUTES);
    } else throw new Error(`Unknown argument: ${name}\n${USAGE}`);
    i++;
  }
  if (!STEAM_ID64_REGEX.test(args.steamId) || args.out === '' || args.out.startsWith('--')) {
    throw new Error(USAGE);
  }
  if (args.rates.some((rate, i) => i > 0 && rate <= args.rates[i - 1])) {
    throw new Error('--rates must go up: the first 429 ends the measurement');
  }
  return args;
}

export function wholeNumber(name: string, raw: string, max: number): number {
  const value = /^[0-9]+$/.test(raw) ? Number(raw) : 0;
  if (value < 1 || value > max) {
    throw new Error(`${name} takes whole numbers from 1 to ${max}, got "${raw}"`);
  }
  return value;
}

/** One request, as written to the output file. */
export interface RequestRecord {
  type: 'request';
  phase: 'rate' | 'recovery';
  /** The rate being held; in `recovery`, the one that was blocked. */
  ratePerMinute: number;
  at: string;
  durationMs: number;
  /** null when no HTTP answer came. */
  status: number | null;
  /** Items on the page read; null when the answer was not an inventory. */
  items: number | null;
  /** Steam's own count for the whole inventory. */
  totalItems: number | null;
  error: string | null;
}

export type EndReason =
  /** Every rate was held to its end without a 429. */
  | 'all_rates_clean'
  /** A 429 came and the block was seen to lift. */
  | 'block_lifted'
  | 'request_limit'
  | 'time_limit'
  | 'too_many_failures'
  /** A person or the system asked the tool to stop. */
  | 'stopped';

export interface MeasureSummary {
  type: 'summary';
  endReason: EndReason;
  startedAt: string;
  endedAt: string;
  requests: number;
  rates: {
    ratePerMinute: number;
    requests: number;
    inventories: number;
    minutes: number;
    result: 'clean' | 'blocked' | 'cut_short' | 'not_run';
  }[];
  firstBlock: { at: string; ratePerMinute: number; requestsBefore: number } | null;
  /** Seconds after the first 429: still blocked at `min`, open again at `max` (null: not seen). */
  blockSeconds: { min: number; max: number | null } | null;
}

export interface MeasureDeps {
  fetchImpl: typeof fetch;
  record: (line: RequestRecord) => void;
  /** Aborted: end now and return the summary so far. */
  stop?: AbortSignal;
}

/** Time and waiting go through `Date.now` / `setTimeout`, which the tests fake. */
export async function measure(args: MeasureArgs, deps: MeasureDeps): Promise<MeasureSummary> {
  const startedAt = Date.now();
  const deadline = startedAt + args.maxMinutes * MINUTE_MS;
  const rates: MeasureSummary['rates'] = args.rates.map((ratePerMinute) => ({
    ratePerMinute,
    requests: 0,
    inventories: 0,
    minutes: 0,
    result: 'not_run',
  }));
  let requests = 0;
  let firstBlock: { at: number; ratePerMinute: number; requestsBefore: number } | null = null;
  let lastBlockedAt = 0;
  let liftedAt: number | null = null;

  const limitReached = (nextAt: number): EndReason | null => {
    if (deps.stop?.aborted) return 'stopped';
    if (requests >= args.maxRequests) return 'request_limit';
    return nextAt >= deadline ? 'time_limit' : null;
  };
  const readOnce = async (
    phase: RequestRecord['phase'],
    ratePerMinute: number,
  ): Promise<RequestRecord> => {
    requests += 1;
    const line: RequestRecord = {
      type: 'request',
      phase,
      ratePerMinute,
      ...(await readInventoryPage(args.steamId, deps.fetchImpl, deps.stop)),
    };
    deps.record(line);
    return line;
  };

  const holdRates = async (): Promise<EndReason | null> => {
    let nextAt = startedAt;
    let failures = 0;
    for (const rate of rates) {
      const { ratePerMinute } = rate;
      const intervalMs = Math.ceil(MINUTE_MS / ratePerMinute);
      const rateStart = nextAt;
      const rateEnd = rateStart + args.minutesPerRate * MINUTE_MS;
      while (nextAt < rateEnd) {
        const limit = limitReached(nextAt);
        if (limit) return limit;
        await sleepUntil(nextAt, deps.stop);
        if (deps.stop?.aborted) return 'stopped';
        rate.result = 'cut_short';
        const sentAt = Date.now();
        const line = await readOnce('rate', ratePerMinute);
        rate.requests += 1;
        rate.minutes = toMinutes(Date.now() - rateStart);
        if (line.status === 429) {
          rate.result = 'blocked';
          firstBlock = { at: Date.now(), ratePerMinute, requestsBefore: requests - 1 };
          return null;
        }
        if (line.items !== null) rate.inventories += 1;
        // Before the failure count: a read cut off by the stop is not Steam's failure.
        if (deps.stop?.aborted) return 'stopped';
        failures = line.items === null ? failures + 1 : 0;
        if (failures >= MAX_CONSECUTIVE_FAILURES) return 'too_many_failures';
        // Start to start; a slow answer delays the next read, never bunches them.
        nextAt = Math.max(sentAt + intervalMs, Date.now());
      }
      rate.result = 'clean';
      rate.minutes = args.minutesPerRate;
    }
    return 'all_rates_clean';
  };

  const waitForLift = async (ratePerMinute: number): Promise<EndReason> => {
    lastBlockedAt = Date.now();
    for (;;) {
      const nextAt = Date.now() + PROBE_INTERVAL_MS;
      const limit = limitReached(nextAt);
      if (limit) return limit;
      await sleepUntil(nextAt, deps.stop);
      if (deps.stop?.aborted) return 'stopped';
      const line = await readOnce('recovery', ratePerMinute);
      if (line.status === 429) lastBlockedAt = Date.now();
      // Only the inventory itself proves the block is over; an error does not.
      if (line.items !== null) {
        liftedAt = Date.now();
        return 'block_lifted';
      }
    }
  };

  let endReason = await holdRates();
  // Assigned inside holdRates, which the compiler does not follow.
  const block = firstBlock as { at: number; ratePerMinute: number; requestsBefore: number } | null;
  if (block) endReason = await waitForLift(block.ratePerMinute);

  const secondsBlocked = (at: number): number => Math.round((at - block!.at) / 1000);
  return {
    type: 'summary',
    endReason: endReason!,
    startedAt: new Date(startedAt).toISOString(),
    endedAt: new Date().toISOString(),
    requests,
    rates,
    firstBlock: block && { ...block, at: new Date(block.at).toISOString() },
    blockSeconds: block && {
      min: secondsBlocked(lastBlockedAt),
      max: liftedAt === null ? null : secondsBlocked(liftedAt),
    },
  };
}

/** One request through the service's own fetcher: same address, same headers, no retry. */
export async function readInventoryPage(
  steamId: string,
  fetchImpl: typeof fetch,
  stop?: AbortSignal,
): Promise<Omit<RequestRecord, 'type' | 'phase' | 'ratePerMinute'>> {
  const startedAt = Date.now();
  let status: number | null = null;
  let body: string | null = null;
  // The fetcher reports a failure as a message only; the status is taken here.
  const capture = (async (input: string, init?: RequestInit) => {
    const response = await fetchImpl(input, { ...init, redirect: 'manual' });
    status = response.status;
    body = await response.text();
    return { ok: response.ok, status, text: async () => body, json: async () => JSON.parse(body!) };
  }) as unknown as typeof fetch;

  const cutOff = new AbortController();
  const timer = setTimeout(() => cutOff.abort(), REQUEST_TIMEOUT_MS);
  const cutOnStop = (): void => cutOff.abort();
  stop?.addEventListener('abort', cutOnStop);
  let failure: unknown = null;
  try {
    await new HttpInventoryFetcher({ fetchImpl: capture }).fetchPaged(
      steamId,
      INVENTORY_LANGUAGE,
      1,
      (request) => request(cutOff.signal),
    );
  } catch (err) {
    // Also thrown when the inventory has a second page; the first one was read.
    failure = err;
  } finally {
    clearTimeout(timer);
    stop?.removeEventListener('abort', cutOnStop);
  }

  const page = status === 200 ? parseInventoryPage(body) : null;
  let error: string | null = null;
  if (body === null && cutOff.signal.aborted) error = stop?.aborted ? 'stopped' : 'timeout';
  else if (body === null) error = `network: ${networkErrorCode(failure)}`;
  else if (status !== null && status >= 300 && status < 400) error = 'redirect';
  else if (status === 200 && page === null) error = 'not an inventory';
  return {
    at: new Date(startedAt).toISOString(),
    durationMs: Date.now() - startedAt,
    status,
    items: page?.items ?? null,
    totalItems: page?.totalItems ?? null,
    error,
  };
}

function parseInventoryPage(body: string | null): { items: number; totalItems: number } | null {
  try {
    const page = JSON.parse(body ?? '') as {
      success?: unknown;
      assets?: unknown;
      total_inventory_count?: unknown;
    } | null;
    if (!page?.success || typeof page.total_inventory_count !== 'number') return null;
    // Steam leaves `assets` out when nothing is visible.
    const items = Array.isArray(page.assets) ? page.assets.length : 0;
    return { items, totalItems: page.total_inventory_count };
  } catch {
    return null;
  }
}

/** The system's code only: a message could carry the address, and so the SteamID. */
export function networkErrorCode(err: unknown): string {
  const cause = (err as { cause?: { code?: unknown } } | null)?.cause;
  if (typeof cause?.code === 'string') return cause.code;
  return err instanceof Error ? err.name : 'unknown';
}

/** Returns early when `stop` is aborted. */
export function sleepUntil(at: number, stop?: AbortSignal): Promise<void> {
  const waitMs = at - Date.now();
  if (waitMs <= 0 || stop?.aborted) return Promise.resolve();
  return new Promise((resolve) => {
    const done = (): void => {
      clearTimeout(timer);
      stop?.removeEventListener('abort', done);
      resolve();
    };
    const timer = setTimeout(done, waitMs);
    stop?.addEventListener('abort', done);
  });
}

export function toMinutes(ms: number): number {
  return Math.round(ms / 6_000) / 10;
}

export function describePlan(args: MeasureArgs): string {
  const planned = args.rates.reduce((sum, rate) => sum + rate * args.minutesPerRate, 0);
  return (
    `Plan: ${args.rates.join(', ')} reads/min, ${args.minutesPerRate} min each ` +
    `(${planned} reads, ${args.rates.length * args.minutesPerRate} min), lowest first. ` +
    `Stops at the first 429, then one probe every ${PROBE_INTERVAL_MS / MINUTE_MS} min until it lifts. ` +
    `Never more than ${args.maxRequests} requests or ${args.maxMinutes} min.\n` +
    'A block hits every service behind this IP, P2P reads included.\n'
  );
}

export function describeSummary(summary: MeasureSummary): string {
  const lines = summary.rates.map(
    (r) =>
      `  ${r.ratePerMinute}/min: ${r.result}, ${r.requests} reads ` +
      `(${r.inventories} with the inventory) in ${r.minutes} min`,
  );
  const { firstBlock, blockSeconds } = summary;
  if (firstBlock && blockSeconds) {
    lines.push(
      `First 429: ${firstBlock.at}, at ${firstBlock.ratePerMinute}/min, after ` +
        `${firstBlock.requestsBefore} reads.`,
      blockSeconds.max === null
        ? `Block: still there ${blockSeconds.min} s after it; the end was not seen.`
        : `Block: lifted between ${blockSeconds.min} and ${blockSeconds.max} s after it.`,
    );
  } else lines.push('No 429.');
  return `Ended: ${summary.endReason}, ${summary.requests} requests.\n${lines.join('\n')}\n`;
}

export interface RunDeps {
  fetchImpl: typeof fetch;
  write: (text: string) => void;
  /** Where `SIGINT` and `SIGTERM` arrive. */
  signals: Pick<NodeJS.EventEmitter, 'on' | 'off'>;
}

/**
 * Both must be caught: in a container the tool is PID 1, where a signal without
 * a handler does nothing.
 */
const STOP_SIGNALS = ['SIGINT', 'SIGTERM'] as const;

/** The whole tool, after `main` picks the real network and terminal. */
export async function run(argv: readonly string[], deps: RunDeps): Promise<void> {
  const args = parseArgs(argv);
  deps.write(describePlan(args));
  if (!args.confirmLive) {
    deps.write('Nothing was sent. Add --confirm-live to send these requests to Steam.\n');
    return;
  }
  const summary = await recordToFile(args.out, deps.signals, (record, stop) =>
    measure(args, { fetchImpl: deps.fetchImpl, record, stop }),
  );
  deps.write(describeSummary(summary));
}

/** Runs a measurement with its lines and summary in a new file, stoppable by a signal. */
export async function recordToFile<Summary extends object>(
  out: string,
  signals: RunDeps['signals'],
  measurement: (record: (line: object) => void, stop: AbortSignal) => Promise<Summary>,
): Promise<Summary> {
  // A new file, made before the first request: results of two runs never mix,
  // and an unwritable path costs no request.
  writeFileSync(out, '', { flag: 'wx' });
  const append = (line: object): void => appendFileSync(out, `${JSON.stringify(line)}\n`);
  const stop = new AbortController();
  const onSignal = (): void => stop.abort();
  for (const name of STOP_SIGNALS) signals.on(name, onSignal);
  try {
    const summary = await measurement(append, stop.signal);
    append(summary);
    return summary;
  } finally {
    for (const name of STOP_SIGNALS) signals.off(name, onSignal);
  }
}

if (require.main === module) {
  run(process.argv.slice(2), {
    fetchImpl: fetch,
    write: (text) => process.stdout.write(text),
    signals: process,
  }).then(
    () => process.exit(0),
    (err: unknown) => {
      process.stderr.write(`${err instanceof Error ? err.message : String(err)}\n`);
      process.exit(1);
    },
  );
}
