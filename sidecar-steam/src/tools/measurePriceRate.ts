import { withSteamRequestHeaders } from '../steamRequestHeaders.js';
import {
  MAX_CONSECUTIVE_FAILURES,
  MINUTE_MS,
  PROBE_INTERVAL_MS,
  REQUEST_TIMEOUT_MS,
  STEAM_ID64_REGEX,
  networkErrorCode,
  readInventoryPage,
  recordToFile,
  sleepUntil,
  toMinutes,
  wholeNumber,
  type RunDeps,
} from './measureInventoryRate.js';

/**
 * T188 — measurements Ö2 and Ö3 (08 §11.10): how fast this machine's IP can read
 * Steam Market prices before Steam blocks it (Ö3), and whether that block also
 * covers the public inventory (Ö2). Run by a person, with the owner's approval
 * (T217; DEPLOY_RUNBOOK §Q.9); never by the service, and never against Steam in tests.
 *
 *   node dist/tools/measurePriceRate.js --steam-id <own account> --out <file.jsonl>
 *     [--push price|inventory] [--rates 5,10,20] [--minutes-per-rate 60]
 *     [--max-requests 2300] [--max-minutes 300] [--confirm-live]
 *
 * <list>
 *   <item>Without `--confirm-live` it prints the plan and sends nothing.</item>
 *   <item>`--push` names the endpoint that is read at the given rates; the other one
 *   is read once before (it must answer, or its later answer would prove nothing)
 *   and once right after the first 429.</item>
 *   <item>Ö3 is `--push price`. Ö2 needs both directions, so a second run with
 *   `--push inventory` (one rate by default: it only has to cause a block).</item>
 *   <item>The first 429 ends the rates; then one probe every two minutes until the
 *   endpoint answers again. Limits, stopping and the output file work as in
 *   `measureInventoryRate`.</item>
 * </list>
 */

export type Endpoint = 'price' | 'inventory';

const DEFAULT_RATES: Record<Endpoint, readonly number[]> = { price: [5, 10, 20], inventory: [14] };
const MAX_RATE = 20;
const MAX_MINUTES_PER_RATE = 60;
/** The full Ö3 plan is 2,100 reads in 3 hours; the rest is room for the probes. */
export const MAX_REQUESTS = 2_300;
export const MAX_TOTAL_MINUTES = 300;

/** Common items that always have a price; several, so that no answer is Steam's own cache. */
export const ITEM_NAMES = [
  'AK-47 | Redline (Field-Tested)',
  'AWP | Asiimov (Field-Tested)',
  'M4A4 | Desolate Space (Field-Tested)',
  'Glock-18 | Water Elemental (Field-Tested)',
  'USP-S | Cortex (Field-Tested)',
  'Desert Eagle | Mecha Industries (Field-Tested)',
  'P250 | Asiimov (Field-Tested)',
  'M4A1-S | Decimator (Field-Tested)',
] as const;

const USAGE =
  'Usage: measurePriceRate --steam-id <SteamID64> --out <new .jsonl file> ' +
  '[--push price|inventory] [--rates 5,10,20] [--minutes-per-rate 60] ' +
  '[--max-requests 2300] [--max-minutes 300] [--confirm-live]';

export interface PriceMeasureArgs {
  steamId: string;
  out: string;
  push: Endpoint;
  rates: number[];
  minutesPerRate: number;
  maxRequests: number;
  maxMinutes: number;
  confirmLive: boolean;
}

export function parseArgs(argv: readonly string[]): PriceMeasureArgs {
  const args: PriceMeasureArgs = {
    steamId: '',
    out: '',
    push: 'price',
    rates: [],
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
    else if (name === '--push' && (value === 'price' || value === 'inventory')) args.push = value;
    else if (name === '--rates') {
      args.rates = value.split(',').map((rate) => wholeNumber(name, rate, MAX_RATE));
    } else if (name === '--minutes-per-rate') {
      args.minutesPerRate = wholeNumber(name, value, MAX_MINUTES_PER_RATE);
    } else if (name === '--max-requests') {
      args.maxRequests = wholeNumber(name, value, MAX_REQUESTS);
    } else if (name === '--max-minutes') {
      args.maxMinutes = wholeNumber(name, value, MAX_TOTAL_MINUTES);
    } else throw new Error(`Not understood: ${name} ${value}\n${USAGE}`);
    i++;
  }
  if (!STEAM_ID64_REGEX.test(args.steamId) || args.out === '' || args.out.startsWith('--')) {
    throw new Error(USAGE);
  }
  if (args.rates.length === 0) args.rates = [...DEFAULT_RATES[args.push]];
  if (args.rates.some((rate, i) => i > 0 && rate <= args.rates[i - 1])) {
    throw new Error('--rates must go up: the first 429 ends the measurement');
  }
  return args;
}

/** One request, as written to the output file. */
export interface PriceRequestRecord {
  type: 'request';
  /** `before` and `after_block` read the other endpoint. */
  phase: 'before' | 'rate' | 'after_block' | 'recovery';
  endpoint: Endpoint;
  ratePerMinute: number | null;
  at: string;
  durationMs: number;
  /** null when no HTTP answer came. */
  status: number | null;
  /** The endpoint gave what it is there for: an inventory, or `success: true`. */
  answered: boolean;
  error: string | null;
}

export type PriceEndReason =
  | 'other_endpoint_unreadable'
  | 'all_rates_clean'
  | 'block_lifted'
  | 'request_limit'
  | 'time_limit'
  | 'too_many_failures'
  | 'stopped';

export interface PriceMeasureSummary {
  type: 'summary';
  push: Endpoint;
  endReason: PriceEndReason;
  startedAt: string;
  endedAt: string;
  requests: number;
  rates: {
    ratePerMinute: number;
    requests: number;
    answered: number;
    minutes: number;
    result: 'clean' | 'blocked' | 'cut_short' | 'not_run';
  }[];
  firstBlock: { at: string; ratePerMinute: number; requestsBefore: number } | null;
  /** Seconds after the first 429: still blocked at `min`, open again at `max` (null: not seen). */
  blockSeconds: { min: number; max: number | null } | null;
  /** Ö2 — what the other endpoint did right after the 429; null: not asked. */
  otherEndpoint: 'also_blocked' | 'still_open' | 'unclear' | null;
}

export interface PriceMeasureDeps {
  fetchImpl: typeof fetch;
  record: (line: PriceRequestRecord) => void;
  /** Aborted: end now and return the summary so far. */
  stop?: AbortSignal;
}

/** Time and waiting go through `Date.now` / `setTimeout`, which the tests fake. */
export async function measure(
  args: PriceMeasureArgs,
  deps: PriceMeasureDeps,
): Promise<PriceMeasureSummary> {
  const startedAt = Date.now();
  const deadline = startedAt + args.maxMinutes * MINUTE_MS;
  const other: Endpoint = args.push === 'price' ? 'inventory' : 'price';
  const summary: PriceMeasureSummary = {
    type: 'summary',
    push: args.push,
    endReason: 'all_rates_clean',
    startedAt: new Date(startedAt).toISOString(),
    endedAt: '',
    requests: 0,
    rates: args.rates.map((ratePerMinute) => ({
      ratePerMinute,
      requests: 0,
      answered: 0,
      minutes: 0,
      result: 'not_run',
    })),
    firstBlock: null,
    blockSeconds: null,
    otherEndpoint: null,
  };

  const limitReached = (nextAt: number): PriceEndReason | null => {
    if (deps.stop?.aborted) return 'stopped';
    if (summary.requests >= args.maxRequests) return 'request_limit';
    return nextAt >= deadline ? 'time_limit' : null;
  };
  const readOnce = async (
    phase: PriceRequestRecord['phase'],
    endpoint: Endpoint,
    ratePerMinute: number | null,
  ): Promise<PriceRequestRecord> => {
    const name = ITEM_NAMES[summary.requests % ITEM_NAMES.length];
    summary.requests += 1;
    const line: PriceRequestRecord = {
      type: 'request',
      phase,
      endpoint,
      ratePerMinute,
      ...(endpoint === 'price'
        ? await readPrice(name, deps.fetchImpl, deps.stop)
        : await readInventory(args.steamId, deps.fetchImpl, deps.stop)),
    };
    deps.record(line);
    return line;
  };

  /** Ends with the 429 (null) or with a reason to stop. */
  const holdRates = async (): Promise<PriceEndReason | null> => {
    let nextAt = Date.now();
    let failures = 0;
    for (const rate of summary.rates) {
      const intervalMs = Math.ceil(MINUTE_MS / rate.ratePerMinute);
      const rateStart = nextAt;
      while (nextAt < rateStart + args.minutesPerRate * MINUTE_MS) {
        const limit = limitReached(nextAt);
        if (limit) return limit;
        await sleepUntil(nextAt, deps.stop);
        if (deps.stop?.aborted) return 'stopped';
        rate.result = 'cut_short';
        const sentAt = Date.now();
        const line = await readOnce('rate', args.push, rate.ratePerMinute);
        rate.requests += 1;
        rate.minutes = toMinutes(Date.now() - rateStart);
        if (line.status === 429) {
          rate.result = 'blocked';
          summary.firstBlock = {
            at: new Date().toISOString(),
            ratePerMinute: rate.ratePerMinute,
            requestsBefore: summary.rates.reduce((sum, r) => sum + r.requests, 0) - 1,
          };
          return null;
        }
        if (line.answered) rate.answered += 1;
        // Before the failure count: a read cut off by the stop is not Steam's failure.
        if (deps.stop?.aborted) return 'stopped';
        failures = line.answered ? 0 : failures + 1;
        if (failures >= MAX_CONSECUTIVE_FAILURES) return 'too_many_failures';
        // Start to start; a slow answer delays the next read, never bunches them.
        nextAt = Math.max(sentAt + intervalMs, Date.now());
      }
      rate.result = 'clean';
      rate.minutes = args.minutesPerRate;
    }
    return 'all_rates_clean';
  };

  const watchBlock = async (): Promise<PriceEndReason> => {
    const { ratePerMinute } = summary.firstBlock!;
    const blockedAt = Date.now();
    const seconds = (): number => Math.round((Date.now() - blockedAt) / 1000);
    const block = { min: 0, max: null as number | null };
    summary.blockSeconds = block;

    const limit = limitReached(Date.now());
    if (limit) return limit;
    const cross = await readOnce('after_block', other, null);
    if (cross.status === 429) summary.otherEndpoint = 'also_blocked';
    else summary.otherEndpoint = cross.answered ? 'still_open' : 'unclear';

    for (;;) {
      const nextAt = Date.now() + PROBE_INTERVAL_MS;
      const reached = limitReached(nextAt);
      if (reached) return reached;
      await sleepUntil(nextAt, deps.stop);
      if (deps.stop?.aborted) return 'stopped';
      const line = await readOnce('recovery', args.push, ratePerMinute);
      if (line.status === 429) block.min = seconds();
      // Only the answer itself proves the block is over; an error does not.
      if (line.answered) {
        block.max = seconds();
        return 'block_lifted';
      }
    }
  };

  const before = await readOnce('before', other, null);
  if (deps.stop?.aborted) summary.endReason = 'stopped';
  else if (!before.answered) summary.endReason = 'other_endpoint_unreadable';
  else summary.endReason = (await holdRates()) ?? (await watchBlock());
  summary.endedAt = new Date().toISOString();
  return summary;
}

type Reading = Pick<PriceRequestRecord, 'at' | 'durationMs' | 'status' | 'answered' | 'error'>;

async function readInventory(
  steamId: string,
  fetchImpl: typeof fetch,
  stop?: AbortSignal,
): Promise<Reading> {
  const { at, durationMs, status, items, error } = await readInventoryPage(
    steamId,
    fetchImpl,
    stop,
  );
  return { at, durationMs, status, answered: items !== null, error };
}

/**
 * One request with the address and the language header the backend's price client
 * uses (08 §11.9); no retry.
 */
async function readPrice(
  name: string,
  fetchImpl: typeof fetch,
  stop?: AbortSignal,
): Promise<Reading> {
  const startedAt = Date.now();
  const cutOff = new AbortController();
  const timer = setTimeout(() => cutOff.abort(), REQUEST_TIMEOUT_MS);
  const cutOnStop = (): void => cutOff.abort();
  stop?.addEventListener('abort', cutOnStop);
  let status: number | null = null;
  let answered = false;
  let error: string | null = null;
  try {
    const response = await fetchImpl(
      'https://steamcommunity.com/market/priceoverview/?appid=730&currency=1' +
        `&market_hash_name=${encodeURIComponent(name)}`,
      { headers: withSteamRequestHeaders(), redirect: 'manual', signal: cutOff.signal },
    );
    status = response.status;
    const body = await response.text();
    answered = status === 200 && isPrice(body);
    if (status >= 300 && status < 400) error = 'redirect';
    else if (status === 200 && !answered) error = 'not a price';
  } catch (err) {
    if (cutOff.signal.aborted) error = stop?.aborted ? 'stopped' : 'timeout';
    else error = `network: ${networkErrorCode(err)}`;
  } finally {
    clearTimeout(timer);
    stop?.removeEventListener('abort', cutOnStop);
  }
  return {
    at: new Date(startedAt).toISOString(),
    durationMs: Date.now() - startedAt,
    status,
    answered,
    error,
  };
}

function isPrice(body: string): boolean {
  try {
    return (JSON.parse(body) as { success?: unknown } | null)?.success === true;
  } catch {
    return false;
  }
}

export function describePlan(args: PriceMeasureArgs): string {
  const planned = args.rates.reduce((sum, rate) => sum + rate * args.minutesPerRate, 0);
  return (
    `Plan: ${args.push} at ${args.rates.join(', ')} reads/min, ${args.minutesPerRate} min each ` +
    `(${planned} reads, ${args.rates.length * args.minutesPerRate} min), lowest first. ` +
    `Stops at the first 429, reads the other endpoint once, then one probe every ` +
    `${PROBE_INTERVAL_MS / MINUTE_MS} min until the block lifts. ` +
    `Never more than ${args.maxRequests} requests or ${args.maxMinutes} min.\n` +
    'A block hits every service behind this IP, P2P reads included.\n'
  );
}

export function describeSummary(summary: PriceMeasureSummary): string {
  const lines = summary.rates.map(
    (r) =>
      `  ${r.ratePerMinute}/min: ${r.result}, ${r.requests} reads ` +
      `(${r.answered} answered) in ${r.minutes} min`,
  );
  const { firstBlock, blockSeconds } = summary;
  if (firstBlock && blockSeconds) {
    lines.push(
      `First 429: ${firstBlock.at}, at ${firstBlock.ratePerMinute}/min, after ` +
        `${firstBlock.requestsBefore} reads.`,
      blockSeconds.max === null
        ? `Block: still there ${blockSeconds.min} s after it; the end was not seen.`
        : `Block: lifted between ${blockSeconds.min} and ${blockSeconds.max} s after it.`,
      `The other endpoint right after it: ${summary.otherEndpoint ?? 'not asked'}.`,
    );
  } else lines.push('No 429.');
  return `Ended: ${summary.endReason}, ${summary.requests} requests, pushed ${summary.push}.\n${lines.join('\n')}\n`;
}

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
