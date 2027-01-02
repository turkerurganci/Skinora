import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { describe, expect, it } from 'vitest';
import client from 'prom-client';
import { EthereumRpcClient } from './rpc/RpcClient.js';
import { BUYER, SPAM, USDC, USDT, deposit, monitorHarness } from './testing/monitorHarness.js';
import {
  depositRefundLimitRefusalsTotal,
  monitorScanFailuresTotal,
  rpcRequestDuration,
  transferStatusUnverifiedTotal,
  webhookRejectedTotal,
  finalizedBlockAgeSeconds,
  finalizedStallThresholdSeconds,
  gasEstimateAbnormalTotal,
  journalAckAheadOfChain,
  journalBehindChain,
  monitorRefusedEvents,
  nativeEthReceivedTotal,
  nonceConflicts,
  publishAlarmCountersAtZero,
  reconciliationIntervalSeconds,
  reconciliationLastSuccess,
  reconciliationMismatchTotal,
  setTransferWaitSource,
  transferWaitAlarmSeconds,
  transferWaitSeconds,
  usdtStatusOk,
  walletEthBalance,
  walletEthFloor,
} from './metrics.js';

/**
 * The ethereum-finalized-stalled rule (08 §3.7.8) divides two series this
 * service publishes. A rule naming a metric nobody exports never fires and
 * never errors (`or vector(0)` turns the empty vector into a quiet 0), so the
 * expression is read from the provisioning file and checked against the names
 * the metric objects actually carry — same guard as the TRON service's.
 */
const RULES_FILE = resolve(__dirname, '../../infra/grafana/provisioning/alerting/rules.yml');
const PROMETHEUS_FILE = resolve(__dirname, '../../infra/prometheus/prometheus.yml');

function ruleBlock(uid: string): string {
  const text = readFileSync(RULES_FILE, 'utf8').replace(/\r\n/g, '\n');
  const start = text.indexOf(`- uid: ${uid}\n`);
  if (start < 0) throw new Error(`rules.yml has no rule ${uid}`);
  const next = text.indexOf('\n      - uid: ', start + 1);
  return text.slice(start, next < 0 ? undefined : next);
}

describe('T170 ethereum-rpc-provider-failing — wired to the RPC histogram the service exports', () => {
  const block = ruleBlock('ethereum-rpc-provider-failing');

  it('divides transport / chain-mismatch failures by all calls, per provider', async () => {
    const name = (await rpcRequestDuration.get()).name;
    expect(block).toContain(
      `sum by (provider) (rate(${name}_count{outcome=~"transport|chain_mismatch"}[10m])) / sum by (provider) (rate(${name}_count[10m]))`,
    );
    // `rpc` (an answer about the request) and `limit` (split and retried) are not provider failures.
    expect(block).not.toMatch(/outcome=~"[^"]*\b(rpc|limit)\b/);
  });

  /**
   * The rule's own outcome filter, applied to what the real client records —
   * nothing here writes a sample itself (T170 S4-1: a provider on another
   * chain used to leave only its `eth_chainId` "ok" sample, so the ratio read
   * 0/0 and the alarm never formed).
   */
  function ruleOutcomes(): RegExp {
    const m = /outcome=~"([^"]+)"/.exec(block);
    if (!m) throw new Error('rule has no outcome filter');
    return new RegExp(`^(?:${m[1]})$`);
  }

  async function providerRatio(provider: string): Promise<number> {
    const filter = ruleOutcomes();
    const counts = (await rpcRequestDuration.get()).values.filter(
      (v) =>
        v.metricName === 'skinora_ethereum_rpc_request_duration_seconds_count' &&
        v.labels.provider === provider,
    );
    const total = counts.reduce((s, v) => s + v.value, 0);
    const failed = counts
      .filter((v) => filter.test(String(v.labels.outcome)))
      .reduce((s, v) => s + v.value, 0);
    return total === 0 ? Number.NaN : failed / total;
  }

  function providerClient(
    name: string,
    answer: (method: string, id: number) => Response | Error,
    now: () => number,
  ): EthereumRpcClient {
    const healthy = `${name}-healthy`;
    const fetchFn = (async (input: string | URL | Request, init?: RequestInit) => {
      const body = JSON.parse(String(init?.body)) as { id: number; method: string };
      const reply = (result: unknown) =>
        new Response(JSON.stringify({ jsonrpc: '2.0', id: body.id, result }), { status: 200 });
      if (String(input).startsWith('https://healthy')) {
        return reply(
          body.method === 'eth_chainId'
            ? '0xaa36a7'
            : { number: '0x10', hash: '0xabc', timestamp: '0x65000000' },
        );
      }
      const out = answer(body.method, body.id);
      if (out instanceof Error) throw out;
      return out;
    }) as typeof fetch;
    return new EthereumRpcClient({
      providers: [
        { name, url: 'https://broken.example/x', maxBlockRange: 10, maxAddressesPerQuery: 1000 },
        {
          name: healthy,
          url: 'https://healthy.example/x',
          maxBlockRange: 10,
          maxAddressesPerQuery: 1000,
        },
      ],
      chainId: 11155111,
      timeoutMs: 1000,
      failoverCooldownMs: 30_000,
      fetchFn,
      now,
    });
  }

  it('a provider on another chain reads above the threshold through the real client', async () => {
    let now = 1_000_000;
    const rpc = providerClient(
      't170-wrong-chain',
      (method, id) =>
        new Response(
          JSON.stringify({
            jsonrpc: '2.0',
            id,
            result: method === 'eth_chainId' ? '0x1' : { number: '0x10' },
          }),
          { status: 200 },
        ),
      () => now,
    );
    // One call per expired cooldown for ten minutes — what the rule's window sees.
    for (let i = 0; i < 20; i++) {
      expect((await rpc.getBlockHeader('finalized')).provider).toBe('t170-wrong-chain-healthy');
      now += 30_001;
    }
    expect(await providerRatio('t170-wrong-chain')).toBeGreaterThan(0.5);
  });

  it('a dead provider reads above the threshold through the real client', async () => {
    let now = 2_000_000;
    const rpc = providerClient(
      't170-dead',
      () => Object.assign(new TypeError('fetch failed'), { cause: { code: 'ECONNREFUSED' } }),
      () => now,
    );
    for (let i = 0; i < 5; i++) {
      await rpc.getBlockHeader('finalized');
      now += 30_001;
    }
    expect(await providerRatio('t170-dead')).toBeGreaterThan(0.5);
  });

  it('a healthy provider reads 0', async () => {
    expect(await providerRatio('t170-dead-healthy')).toBe(0);
  });

  it('warns above half, held 10 minutes, as a money alarm', () => {
    expect(block).toMatch(/type: gt\s+params: \[0\.5\]/);
    expect(block).toMatch(/^ {8}for: 10m$/m);
    expect(block).toMatch(/severity: warning\n\s+category: money/);
  });
});

describe('ethereum-finalized-stalled — wired to the series the service exports', () => {
  const block = ruleBlock('ethereum-finalized-stalled');
  const expr = /^\s+expr: (.+)$/m.exec(block)?.[1] ?? '';

  it('divides the finalized-block age by the threshold the service itself applies', async () => {
    const age = (await finalizedBlockAgeSeconds.get()).name;
    const threshold = (await finalizedStallThresholdSeconds.get()).name;
    expect(expr).toContain(`max(${age}) / max(${threshold})`);
  });

  it('fires above a ratio of 1, as critical', () => {
    expect(block).toMatch(/type: gt\s+params: \[1\]/);
    expect(block).toMatch(/severity: critical/);
  });

  it('Prometheus scrapes the service the rules read', () => {
    const prometheus = readFileSync(PROMETHEUS_FILE, 'utf8');
    expect(prometheus).toContain("- targets: ['skinora-ethereum-sidecar:5300']");
  });
});

describe('T152 send alerts — wired to the series the service exports', () => {
  it('ethereum-transfer-wait divides the fee_cap / unmined wait by the threshold the service publishes', async () => {
    const block = ruleBlock('ethereum-transfer-wait');
    const wait = (await transferWaitSeconds.get()).name;
    const threshold = (await transferWaitAlarmSeconds.get()).name;
    expect(block).toContain(`max(${wait}{kind=~"fee_cap|unmined"}) / max(${threshold})`);
    expect(block).toMatch(/type: gt\s+params: \[1\]/);
  });

  it('ethereum-nonce-conflict fires on any conflict, as critical', async () => {
    const block = ruleBlock('ethereum-nonce-conflict');
    expect(block).toContain(`max(${(await nonceConflicts.get()).name})`);
    expect(block).toMatch(/type: gt\s+params: \[0\]/);
    expect(block).toMatch(/severity: critical/);
  });

  it('ethereum-journal-behind-chain fires on any stopped account, as critical, at once', async () => {
    const block = ruleBlock('ethereum-journal-behind-chain');
    expect(block).toContain(`max(${(await journalBehindChain.get()).name})`);
    expect(block).toMatch(/type: gt\s+params: \[0\]/);
    expect(block).toMatch(/for: 0m/);
    expect(block).toMatch(/severity: critical/);
  });

  it('ethereum-journal-ack-ahead-of-chain fires on any ignored acknowledgement, as critical, at once', async () => {
    const block = ruleBlock('ethereum-journal-ack-ahead-of-chain');
    expect(block).toContain(`max(${(await journalAckAheadOfChain.get()).name})`);
    expect(block).toMatch(/type: gt\s+params: \[0\]/);
    expect(block).toMatch(/for: 0m/);
    expect(block).toMatch(/severity: critical/);
  });
});

/**
 * T198 (08 §11.4, ⚠ PARA) — an incoming transfer the backend did not accept.
 * The first refusal must raise it: the report is not sent again.
 */
describe('ethereum-monitor-refused-events — wired to the gauge the scanner sets', () => {
  const block = ruleBlock('ethereum-monitor-refused-events');

  it('reads the gauge per token class, above 0, at once, as a critical money alarm', async () => {
    const { name } = await monitorRefusedEvents.get();
    expect(block).toContain(
      `expr: max by (token_class) (${name}{token_class!="spam_token"}) or vector(0)`,
    );
    expect(block).toMatch(/type: gt\s+params: \[0\]/);
    expect(block).toMatch(/for: 0m/);
    expect(block).toMatch(/severity: critical\s+category: money/);
  });

  /**
   * A junk token's refusal is counted but is not money, and anyone can cause
   * one that no restart clears: it must not hide a real one (08 §11.4).
   */
  it('leaves out junk tokens and nothing else', () => {
    const left = [...block.matchAll(/token_class(=~|!~|!=|=)"([^"]*)"/g)].map((m) => m[1] + m[2]);
    expect(left).toEqual(['!=spam_token']);
  });

  it('every class the scanner can report exists at 0 from the start and the first refusal passes the threshold', async () => {
    const classes = ['expected', 'spam_token', 'wrong_token'];
    const at = async () =>
      Object.fromEntries(
        (await monitorRefusedEvents.get()).values.map((v) => [v.labels.token_class, v.value]),
      );
    expect(await at()).toEqual(Object.fromEntries(classes.map((c) => [c, 0])));
    const threshold = Number(/type: gt\s+params: \[([0-9.]+)\]/.exec(block)![1]);

    // A real refusal through the real scanner — nothing here writes the gauge itself.
    const h = monitorHarness();
    h.chain.mineTo(100n);
    h.chain.finalize(100n);
    await h.scanner.tick();
    h.arm(deposit(1), { watchFromBlock: 90n });
    await h.scanner.tick();
    h.chain.mine(
      [USDT, SPAM, USDC].map((contract) => ({
        contract,
        from: BUYER,
        to: deposit(1),
        value: 5n,
      })),
    );
    h.answers.result = () => 'Unknown';
    h.chain.mineTo(120n);
    h.chain.finalize(120n);
    await h.scanner.tick();
    const after = await at();
    for (const c of classes) expect(after[c]).toBeGreaterThan(threshold);
    monitorRefusedEvents.reset();
  });
});

/**
 * T151 rules (08 §3.7.1, §3.7.4, §3.7.8) — each expression names series this
 * service exports, read from the metric objects themselves.
 */
describe('T151 alarms — wired to the series the service exports', () => {
  async function name(metric: { get(): Promise<{ name: string }> }): Promise<string> {
    return (await metric.get()).name;
  }

  it.each([
    ['ethereum-deposit-balance-mismatch', reconciliationMismatchTotal, /severity: critical/],
    ['ethereum-deposit-native-eth', nativeEthReceivedTotal, /severity: warning/],
    ['ethereum-usdt-status', usdtStatusOk, /severity: critical/],
    ['ethereum-reconciliation-stale', reconciliationLastSuccess, /severity: warning/],
  ] as const)('%s reads its series', async (uid, metric, severity) => {
    const block = ruleBlock(uid);
    const expr = /^\s+expr: (.+)$/m.exec(block)?.[1] ?? '';
    expect(expr).toContain(await name(metric));
    expect(block).toMatch(severity);
  });

  it('the stale alarm divides by the interval the service publishes', async () => {
    const block = ruleBlock('ethereum-reconciliation-stale');
    const expr = /^\s+expr: (.+)$/m.exec(block)?.[1] ?? '';
    const interval = `max(${await name(reconciliationIntervalSeconds)})`;
    // T229 — no round since the start: the same limit counts from the start of the process.
    const started = 'skinora_ethereum_process_start_time_seconds';
    expect(client.register.getSingleMetric(started)).toBeDefined();
    expect(expr).toBe(
      `((time() - max(${await name(reconciliationLastSuccess)})) / ${interval}) or ((time() - max(${started})) / ${interval}) > 2.5`,
    );
    expect(block).toMatch(/type: gt\s+params: \[2\.5\]/);
  });

  it('the USDT alarm fires below 1 and stays quiet while no USDT contract is configured (no series)', () => {
    const block = ruleBlock('ethereum-usdt-status');
    expect(block).toContain('or vector(1)');
    expect(block).toMatch(/type: lt\s+params: \[1\]/);
  });
});

describe('T153 — ethereum-wallet-eth-low reads the series the service exports', () => {
  it('divides each wallet’s ETH balance by the floor the service publishes, firing below 1', async () => {
    const block = ruleBlock('ethereum-wallet-eth-low');
    const balance = (await walletEthBalance.get()).name;
    const floor = (await walletEthFloor.get()).name;
    // T229 — the floor is published at start, the balance once it is read: none yet is not "enough".
    // Tur 2 bulgu 4 — the wallet read first does not resolve the other one's alarm: the last
    // balance known before the start holds, for the wallets the service lists (the floor).
    expect(block).toContain(
      `expr: (min by (wallet) (last_over_time(${balance}[1d])) / min by (wallet) (${floor}))\n`,
    );
    expect(block).toMatch(/type: lt\s+params: \[1\]/);
    expect(block).toMatch(/severity: warning/);
  });
});

describe('T158 — the new Ethereum alarms read the series the service exports', () => {
  it('(k) ethereum-monitor-scan-failing counts the scan failures over 15 min, critical above 20', async () => {
    const block = ruleBlock('ethereum-monitor-scan-failing');
    expect(block).toContain(`sum(increase(${(await monitorScanFailuresTotal.get()).name}[15m]))`);
    expect(block).toMatch(/type: gt\s+params: \[20\]/);
    expect(block).toMatch(/severity: critical/);
  });

  it('(j) ethereum-webhook-signature-refused fires on any 401, critical, at once', async () => {
    const block = ruleBlock('ethereum-webhook-signature-refused');
    expect(block).toContain(`${(await webhookRejectedTotal.get()).name}{status="401"}`);
    expect(block).toMatch(/type: gt\s+params: \[0\]/);
    expect(block).toMatch(/for: 0m/);
    expect(block).toMatch(/severity: critical/);
  });

  it('(g) ethereum-transfer-status-unverified fires on any UNKNOWN answer, critical, at once', async () => {
    const block = ruleBlock('ethereum-transfer-status-unverified');
    expect(block).toContain(`increase(${(await transferStatusUnverifiedTotal.get()).name}[1h])`);
    expect(block).toMatch(/type: gt\s+params: \[0\]/);
    expect(block).toMatch(/for: 0m/);
    expect(block).toMatch(/severity: critical/);
  });

  it('T159a — ethereum-gas-estimate-abnormal fires on any implausible estimate, critical, at once', async () => {
    const block = ruleBlock('ethereum-gas-estimate-abnormal');
    expect(block).toContain(`increase(${(await gasEstimateAbnormalTotal.get()).name}[1h])`);
    expect(block).toMatch(/type: gt\s+params: \[0\]/);
    expect(block).toMatch(/for: 0m/);
    expect(block).toMatch(/severity: critical/);
  });

  it('RPC latency: p95 of the request histogram above 3 s for 15 min', async () => {
    const block = ruleBlock('ethereum-rpc-latency-high');
    const name = (await rpcRequestDuration.get()).name;
    expect(block).toContain(`histogram_quantile(0.95, sum by (le) (rate(${name}_bucket[10m])))`);
    expect(block).toMatch(/type: gt\s+params: \[3\]/);
    expect(block).toMatch(/for: 15m/);
  });
});

/**
 * T229 tur 1 bulgu 7 (⚠ PARA) — the two lists live in memory: a 0 after a restart
 * resolved an open alarm before any account had been checked again.
 */
describe('T229 — the journal alarms are not healthy before the first check', () => {
  it.each([
    [journalBehindChain, 'ethereum-journal-behind-chain'],
    [journalAckAheadOfChain, 'ethereum-journal-ack-ahead-of-chain'],
  ] as const)(
    '%#: no series until known, and the rule adds no healthy value',
    async (gauge, uid) => {
      let count: number | null = null;
      setTransferWaitSource({
        feeCapWaitSeconds: () => 0,
        unminedSeconds: () => 0,
        gasWaitSeconds: () => 0,
        nonceConflicts: () => 0,
        journalBehindChain: () => count,
        journalAckAheadOfChain: () => count,
      });
      expect((await gauge.get()).values).toEqual([]);
      count = 1;
      expect((await gauge.get()).values[0].value).toBe(1);
      count = 0;
      expect((await gauge.get()).values[0].value).toBe(0);
      expect(ruleBlock(uid)).toContain(`expr: max(${(await gauge.get()).name})\n`);
    },
  );
});

/**
 * T180 doğrulaması, B-2 — `increase()` needs a sample from before the event:
 * a labelled series born at 1 never raises its alarm for the first one.
 */
describe('T180 B-2 — the first event after a start raises the alarm', () => {
  const labelled = [
    ['ethereum-deposit-balance-mismatch', reconciliationMismatchTotal, 2],
    ['ethereum-webhook-signature-refused', webhookRejectedTotal, 1],
    ['ethereum-transfer-status-unverified', transferStatusUnverifiedTotal, 3],
    ['ethereum-gas-estimate-abnormal', gasEstimateAbnormalTotal, 10],
    ['ethereum-deposit-refund-limit-refused', depositRefundLimitRefusalsTotal, 2],
  ] as const;

  it.each(labelled)(
    '%s: every series it reads exists at 0 from the start',
    async (uid, metric, n) => {
      metric.reset();
      expect((await metric.get()).values).toEqual([]);
      publishAlarmCountersAtZero(['USDT', 'USDC']);
      const { name, values } = await metric.get();
      expect(values).toHaveLength(n);
      expect(values.every((v) => v.value === 0)).toBe(true);
      const block = ruleBlock(uid);
      expect(block).toContain(`increase(${name}`);

      // One event of each kind, as the rule sees it: the change since the first sample.
      const threshold = Number(/type: gt\s+params: \[([0-9.]+)\]/.exec(block)![1]);
      for (const { labels } of values) {
        metric.inc(labels as Record<string, string>);
        const after = (await metric.get()).values.find(
          (v) => JSON.stringify(v.labels) === JSON.stringify(labels),
        )!;
        expect(after.value - 0).toBeGreaterThan(threshold);
      }
      expect((await metric.get()).values).toHaveLength(n);
    },
  );

  it('only the configured assets get a series', async () => {
    reconciliationMismatchTotal.reset();
    publishAlarmCountersAtZero(['USDC']);
    const { values } = await reconciliationMismatchTotal.get();
    expect(values.map((v) => v.labels)).toEqual([{ asset: 'USDC' }]);
  });

  it('no other increase() rule reads a labelled counter that is not listed here', () => {
    const rules = readFileSync(RULES_FILE, 'utf8');
    const read = new Set(
      [...rules.matchAll(/increase\((skinora_ethereum_[a-z0-9_]+)/g)].map((m) => m[1]),
    );
    const known = new Set([
      ...labelled.map(([, metric]) => (metric as unknown as { name: string }).name),
      // The RPC client publishes these two at 0 per provider (RpcClient.quota.test.ts).
      'skinora_ethereum_rpc_compute_units_total',
      'skinora_ethereum_rpc_quota_rejections_total',
    ]);
    for (const name of read) {
      const metric = client.register.getSingleMetric(name) as unknown as { labelNames: string[] };
      if (metric.labelNames.length > 0) expect(known).toContain(name);
    }
    expect(read.size).toBeGreaterThan(known.size);
  });
});

describe('ethereum-deposit-refund-limit-refused (T172b) — wired to the series the service exports', () => {
  it('fires on any refusal in the last hour, as critical, at once', async () => {
    const block = ruleBlock('ethereum-deposit-refund-limit-refused');
    const expr = /^\s+expr: (.+)$/m.exec(block)?.[1] ?? '';
    const { name } = await depositRefundLimitRefusalsTotal.get();
    // T229 — a count under the threshold counts only on a readable window: NotificationAlertingProvisioningTests.
    const count = `sum(increase(${name}[1h]))`;
    expect(expr.startsWith(`${count} > 0 or (${count} or vector(0)) and on() (`)).toBe(true);
    expect(block).toMatch(/type: gt\s+params: \[0\]/);
    expect(block).toMatch(/for: 0m/);
    expect(block).toMatch(/severity: critical/);
  });
});
