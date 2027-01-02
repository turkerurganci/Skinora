import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { describe, expect, it } from 'vitest';
import {
  rpcComputeUnitsTotal,
  rpcMonthlyComputeUnitBudget,
  rpcQuotaRejectionsTotal,
} from '../metrics.js';
import { CU_COST, RPC_METHODS, type RpcMethod } from './computeUnits.js';
import { AllProvidersFailedError, EthereumRpcClient, RpcError } from './RpcClient.js';

/**
 * T180 (08 §11.7) — the compute-unit counter, the quota refusals and the two
 * alarms that read them. Every count is produced by the real client over a
 * scripted `fetch`; nothing here writes a sample itself.
 */

const RULES = readFileSync(
  resolve(__dirname, '../../../infra/grafana/provisioning/alerting/rules.yml'),
  'utf8',
).replace(/\r\n/g, '\n');

function ruleBlock(uid: string): string {
  const start = RULES.indexOf(`- uid: ${uid}\n`);
  if (start < 0) throw new Error(`rules.yml has no rule ${uid}`);
  const next = RULES.indexOf('\n      - uid: ', start + 1);
  return RULES.slice(start, next < 0 ? undefined : next);
}

function expression(uid: string): string {
  return /^\s+expr: (.+)$/m.exec(ruleBlock(uid))?.[1] ?? '';
}

function threshold(uid: string): number {
  const m = /type: gt\s+params: \[([0-9.]+)\]/.exec(ruleBlock(uid));
  if (!m) throw new Error(`${uid} has no gt threshold`);
  return Number(m[1]);
}

type Answer = { status?: number; error?: { code: number; message: string }; result?: unknown };

/** One client over scripted answers; `script` sees the provider's host and the method. */
function client(
  names: string[],
  script: (host: string, method: string, call: number) => Answer | Error,
) {
  let now = 1_000_000;
  let call = 0;
  const seen: Array<{ host: string; method: string }> = [];
  const rpc = new EthereumRpcClient({
    providers: names.map((name) => ({
      name,
      url: `https://${name}.example/key`,
      maxBlockRange: 10,
      maxAddressesPerQuery: 1000,
    })),
    chainId: 1,
    timeoutMs: 1000,
    failoverCooldownMs: 30_000,
    now: () => now,
    fetchFn: (async (input: string | URL | Request, init?: RequestInit) => {
      const body = JSON.parse(String(init?.body)) as { id: number; method: string };
      const host = new URL(String(input)).host.replace('.example', '');
      seen.push({ host, method: body.method });
      const a =
        body.method === 'eth_chainId' ? { result: '0x1' } : script(host, body.method, ++call);
      if (a instanceof Error) throw a;
      const status = a.status ?? 200;
      const payload = a.error ? { error: a.error } : { result: a.result };
      return new Response(JSON.stringify({ jsonrpc: '2.0', id: body.id, ...payload }), { status });
    }) as typeof fetch,
  });
  return { rpc, seen, advance: (ms: number) => (now += ms) };
}

const BLOCK = { number: '0x10', hash: '0xabc', timestamp: '0x65000000' };

async function cu(provider: string, method?: RpcMethod): Promise<number> {
  return (await rpcComputeUnitsTotal.get()).values
    .filter((v) => v.labels.provider === provider && (!method || v.labels.method === method))
    .reduce((s, v) => s + v.value, 0);
}

async function rejections(provider: string): Promise<number | undefined> {
  return (await rpcQuotaRejectionsTotal.get()).values.find((v) => v.labels.provider === provider)
    ?.value;
}

describe('T180 — skinora_ethereum_rpc_compute_units_total{provider,method}', () => {
  it('counts a call at its published price, the free chain check at 0', async () => {
    const { rpc } = client(['cu-ok'], () => ({ result: BLOCK }));
    await rpc.getBlockHeader('finalized');
    await rpc.getBlockHeader('latest');
    expect(await cu('cu-ok', 'eth_getBlockByNumber')).toBe(2 * 20);
    expect(await cu('cu-ok')).toBe(40);
    expect((await rpcComputeUnitsTotal.get()).name).toBe(
      'skinora_ethereum_rpc_compute_units_total',
    );
  });

  it('counts a failed call too — transport failure, HTTP 500 and an rpc error', async () => {
    const answers: Array<Answer | Error> = [
      new TypeError('fetch failed'),
      { status: 500 },
      { error: { code: 3, message: 'execution reverted' } },
    ];
    const { rpc } = client(['cu-failed'], (_h, _m, n) => answers[n - 1]);
    for (let i = 0; i < 3; i++) {
      await expect(rpc.getBalance('0x' + '1'.repeat(40), 1n)).rejects.toBeInstanceOf(Error);
    }
    expect(await cu('cu-failed', 'eth_getBalance')).toBe(3 * 20);
  });

  it('counts a call that failed over on both providers', async () => {
    const { rpc } = client(['cu-first', 'cu-second'], (host) =>
      host === 'cu-first' ? { status: 503 } : { result: BLOCK },
    );
    expect((await rpc.getBlockHeader('finalized')).provider).toBe('cu-second');
    expect(await cu('cu-first', 'eth_getBlockByNumber')).toBe(20);
    expect(await cu('cu-second', 'eth_getBlockByNumber')).toBe(20);
  });

  it('counts every retry of an eth_getLogs split after a range refusal', async () => {
    const { rpc, seen } = client(['cu-split'], (_h, _m, n) =>
      n === 1
        ? { error: { code: -32600, message: 'exceed maximum block range: 5' } }
        : { result: [] },
    );
    await rpc.getLogs({ topics: [], fromBlock: 1n, toBlock: 10n });
    const asked = seen.filter((s) => s.method === 'eth_getLogs').length;
    expect(asked).toBe(3); // refused 10, then 5 + 5
    expect(await cu('cu-split', 'eth_getLogs')).toBe(asked * 60);
    expect(await rejections('cu-split')).toBe(0); // a range refusal is not a quota refusal
  });

  it('every method the client can send has a price, and its series exists before the first call', async () => {
    client(['cu-init'], () => ({ result: null }));
    const methods = (await rpcComputeUnitsTotal.get()).values
      .filter((v) => v.labels.provider === 'cu-init')
      .map((v) => v.labels.method);
    expect(methods.sort()).toEqual([...RPC_METHODS].sort());
    // Alchemy's published prices (read 2026-12-28).
    expect(CU_COST).toEqual({
      eth_chainId: 0,
      eth_getLogs: 60,
      eth_call: 26,
      eth_getBalance: 20,
      eth_getBlockByNumber: 20,
      eth_estimateGas: 20,
      eth_feeHistory: 10,
      eth_getTransactionCount: 20,
      eth_getTransactionReceipt: 20,
      eth_sendRawTransaction: 40,
    });
  });
});

describe('T180 — quota refusals', () => {
  it.each<[string, string, Answer]>([
    ['http', 'HTTP 429', { status: 429 }],
    [
      'body',
      'JSON-RPC code 429 in a 200',
      { error: { code: 429, message: 'exceeded its compute units per second capacity' } },
    ],
    ['code', '-32005', { error: { code: -32005, message: 'limit exceeded' } }],
    [
      'text',
      'wording only',
      { error: { code: -32000, message: 'Monthly capacity limit exceeded.' } },
    ],
  ])('%s: %s counts once and is also counted as compute units', async (id, _label, answer) => {
    const name = `quota-${id}`;
    const { rpc } = client([name], () => answer);
    expect(await rejections(name)).toBe(0); // published before the first refusal
    await expect(rpc.getBlockHeader('finalized')).rejects.toBeInstanceOf(Error);
    expect(await rejections(name)).toBe(1);
    expect(await cu(name, 'eth_getBlockByNumber')).toBe(20);
  });

  it.each<[string, Answer]>([
    [
      'too-many-results',
      { error: { code: -32005, message: 'query returned more than 10000 results' } },
    ],
    ['server-error', { status: 503 }],
    ['revert', { error: { code: 3, message: 'execution reverted' } }],
  ])('%s is not a quota refusal', async (id, answer) => {
    const name = `noquota-${id}`;
    const { rpc } = client([name], () => answer);
    await expect(rpc.getLogs({ topics: [], fromBlock: 1n, toBlock: 1n })).rejects.toBeInstanceOf(
      Error,
    );
    expect(await rejections(name)).toBe(0);
  });

  it('counting a refusal does not change the failover: the backup still answers', async () => {
    const { rpc } = client(['quota-over', 'quota-backup'], (host) =>
      host === 'quota-over' ? { status: 429 } : { result: BLOCK },
    );
    expect((await rpc.getBlockHeader('finalized')).provider).toBe('quota-backup');
    // …and a JSON-RPC 429 whose wording is unknown stays what it was before T180.
    const { rpc: odd } = client(['quota-odd'], () => ({ error: { code: 429, message: 'nope' } }));
    const err = await odd.getBlockHeader('finalized').catch((e: unknown) => e);
    expect(err).toBeInstanceOf(RpcError);
    expect(err).not.toBeInstanceOf(AllProvidersFailedError);
  });
});

describe('T180 — ethereum-quota-projection: 80 % of the monthly budget, over 24 h', () => {
  const uid = 'ethereum-quota-projection';

  it('reads the two series this service exports and is a money alarm held one hour', async () => {
    const units = (await rpcComputeUnitsTotal.get()).name;
    const budget = (await rpcMonthlyComputeUnitBudget.get()).name;
    // T229 — when a value under the threshold counts: NotificationAlertingProvisioningTests.
    const share = `max(sum by (provider) (increase(${units}[24h])) * 30 / max by (provider) (${budget}))`;
    expect(expression(uid).startsWith(`${share} > 0.8 or (${share} or vector(0)) and on() (`)).toBe(
      true,
    );
    expect(threshold(uid)).toBe(0.8);
    expect(ruleBlock(uid)).toMatch(/\n {8}for: 1h\n/);
    expect(ruleBlock(uid)).toMatch(/severity: warning\n\s+category: money/);
    // The owner is asked again about the paid plan when it fires (karar 2026-12-27).
    expect(ruleBlock(uid)).toContain('Ücretli plana geçmek proje sahibinin kararıdır');
  });

  /** The rule's arithmetic over what the real client counted in one day. */
  async function dayRatio(provider: string, calls: number): Promise<number> {
    const { rpc } = client([provider], () => ({ result: '0x' + '0'.repeat(64) }));
    rpcMonthlyComputeUnitBudget.set({ provider }, 30_000);
    for (let i = 0; i < calls; i++) await rpc.getBalance('0x' + '1'.repeat(40), 1n);
    const budget = (await rpcMonthlyComputeUnitBudget.get()).values.find(
      (v) => v.labels.provider === provider,
    )!.value;
    return ((await cu(provider)) * 30) / budget;
  }

  it('stays quiet at 80 % and fires above it', async () => {
    // Budget 30,000 a month → 80 % is 800 CU a day = 40 balance reads.
    expect(await dayRatio('ratio-at', 40)).toBeCloseTo(0.8, 10);
    expect(await dayRatio('ratio-at', 0)).toBeLessThanOrEqual(threshold(uid));
    expect(await dayRatio('ratio-above', 41)).toBeGreaterThan(threshold(uid));
  });
});

describe('T180 — ethereum-quota-rejections: the first refusal of the primary provider', () => {
  const uid = 'ethereum-quota-rejections';

  it('counts refusals of the provider the budget names, critical, at once', async () => {
    const refused = (await rpcQuotaRejectionsTotal.get()).name;
    const budget = (await rpcMonthlyComputeUnitBudget.get()).name;
    const refusals = `max(sum by (provider) (increase(${refused}[1h])) and on (provider) ${budget})`;
    expect(
      expression(uid).startsWith(`${refusals} > 0 or (${refusals} or vector(0)) and on() (`),
    ).toBe(true);
    expect(threshold(uid)).toBe(0);
    expect(ruleBlock(uid)).toMatch(/\n {8}for: 0m\n/);
    expect(ruleBlock(uid)).toMatch(/severity: critical\n\s+category: money/);
  });

  it('0 refusals is at the threshold, 1 is above it', async () => {
    const { rpc } = client(['reject-edge'], (_h, _m, n) =>
      n === 1 ? { result: BLOCK } : { status: 429 },
    );
    await rpc.getBlockHeader('finalized');
    expect((await rejections('reject-edge'))! > threshold(uid)).toBe(false);
    await expect(rpc.getBlockHeader('finalized')).rejects.toBeInstanceOf(Error);
    expect((await rejections('reject-edge'))! > threshold(uid)).toBe(true);
  });
});
