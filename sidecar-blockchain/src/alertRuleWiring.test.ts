import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { describe, it, expect, vi } from 'vitest';
import client from 'prom-client';
import {
  depositRefundLimitRefusalsTotal,
  energyDelegationStrandedTotal,
  publishAlarmCountersAtZero,
  solidBlockAgeSeconds,
  solidBlockStallThresholdSeconds,
  tronApiErrorsTotal,
  tronApiRequestDuration,
  tronGridDailyRequestBudget,
  transfersHeldTotal,
} from './metrics.js';

/**
 * T139-ActiveMonitorQuotaAlarm — the tron-quota-projection rule divides two
 * series this sidecar publishes. A rule whose expression names a metric
 * nobody exports never fires and never errors: Grafana evaluates it to an
 * empty vector, `or vector(0)` turns that into a quiet 0, and the watchman is
 * dead the day it is installed (the GrafanaAlertRulesNeverEvaluated family).
 * So the expression is read from the provisioning file and checked against the
 * names the metric objects actually carry.
 */
const RULES_FILE = resolve(__dirname, '../../infra/grafana/provisioning/alerting/rules.yml');

function ruleBlock(uid: string): string {
  const text = readFileSync(RULES_FILE, 'utf8').replace(/\r\n/g, '\n');
  const start = text.indexOf(`- uid: ${uid}\n`);
  if (start < 0) throw new Error(`rules.yml has no rule ${uid}`);
  const next = text.indexOf('\n      - uid: ', start + 1);
  return text.slice(start, next < 0 ? undefined : next);
}

/**
 * T229 — a TRON money rule counts "no such series" as healthy only when this
 * process is three minutes old. With the name wrong none of them would ever clear.
 */
it('the process start the money rules read is one of the sidecar’s default metrics', () => {
  const started = 'skinora_blockchain_process_start_time_seconds';
  expect(ruleBlock('tron-api-errors-high')).toContain(
    `time() - ${started}{job="skinora-blockchain-sidecar"} > 180`,
  );
  expect(client.register.getSingleMetric(started)).toBeDefined();
});

describe('tron-quota-projection — wired to the series the sidecar exports', () => {
  const block = ruleBlock('tron-quota-projection');
  const expr = /^\s+expr: (.+)$/m.exec(block)?.[1] ?? '';

  // The name as the registry reports it — prom-client's typings do not expose
  // `.name` on the metric object, and the sidecar's tsconfig compiles tests too.
  it('projects the measured TronGrid request count, not some other series', async () => {
    const { name } = await tronApiRequestDuration.get();
    expect(expr).toContain(`rate(${name}_count[1h])`);
    expect(expr).toContain('* 86400');
  });

  it('divides by the budget gauge the sidecar publishes at startup', async () => {
    const { name } = await tronGridDailyRequestBudget.get();
    expect(expr).toContain(`/ max(${name})`);
  });

  it('warns at 80% of the budget', () => {
    expect(block).toMatch(/type: gt\s+params: \[0\.8\]/);
    expect(block).toMatch(/severity: warning/);
  });
});

describe('T170 — TRON per-network alerts wired to the series the service exports', () => {
  it('tron-solid-block-stalled divides the solid-block age by the threshold the service publishes', async () => {
    const block = ruleBlock('tron-solid-block-stalled');
    const age = (await solidBlockAgeSeconds.get()).name;
    const threshold = (await solidBlockStallThresholdSeconds.get()).name;
    // T229 — no healthy value of its own: no series means "not read yet".
    expect(block).toContain(`expr: (max(${age}) / max(${threshold}))\n`);
    expect(block).toMatch(/type: gt\s+params: \[1\]/);
    expect(block).toMatch(/severity: critical\n\s+category: money/);
  });

  it('tron-energy-delegation-stranded reads the stranded counter', async () => {
    const block = ruleBlock('tron-energy-delegation-stranded');
    const name = (await energyDelegationStrandedTotal.get()).name;
    expect(block).toContain(`(sum(increase(${name}[6h])) or vector(0))`);
    expect(block).toMatch(/type: gt\s+params: \[0\]/);
    expect(block).toMatch(/category: money/);
  });

  it('tron-incoming-transfer-held reads the held-transfer counter', async () => {
    const block = ruleBlock('tron-incoming-transfer-held');
    const name = (await transfersHeldTotal.get()).name;
    expect(block).toContain(`(sum(increase(${name}[2h])) or vector(0))`);
    expect(block).toMatch(/type: gt\s+params: \[0\]/);
    expect(block).toMatch(/category: money/);
  });

  it('tron-api-errors-high reads the error counter that now also counts unanswered requests', async () => {
    const block = ruleBlock('tron-api-errors-high');
    const name = (await tronApiErrorsTotal.get()).name;
    expect(block).toContain(`sum(rate(${name}[5m]))`);
  });
});

/**
 * T170 S4-2 — the production values the money alarms run on. A `for:` that
 * drifts from 2m to 2h, or a stall default that drifts from 300 s to 3000 s,
 * still parses, still loads and still "fires" — just hours late. Pinned here
 * so such a change has to come with a test change.
 */
describe('T170 — production timings of the TRON money alarms', () => {
  function forOf(uid: string): string {
    const m = /^ {8}for: (\S+)$/m.exec(ruleBlock(uid));
    if (!m) throw new Error(`${uid} has no for:`);
    return m[1];
  }

  it.each([
    ['tron-solid-block-stalled', '2m'],
    ['tron-energy-delegation-stranded', '0s'],
    ['tron-incoming-transfer-held', '0s'],
    ['tron-api-errors-high', '5m'],
  ] as const)('%s holds for %s', (uid, expected) => {
    expect(forOf(uid)).toBe(expected);
  });

  it('the stall threshold defaults to 300 s in the service', async () => {
    const saved = process.env.TRON_SOLID_BLOCK_STALL_SECONDS;
    delete process.env.TRON_SOLID_BLOCK_STALL_SECONDS;
    try {
      vi.resetModules();
      const { config } = await import('./config/index.js');
      expect(config.tronSolidBlockStallSeconds).toBe(300);
    } finally {
      if (saved !== undefined) process.env.TRON_SOLID_BLOCK_STALL_SECONDS = saved;
      vi.resetModules();
    }
  });

  it('the stall threshold defaults to 300 s in compose and the env example', () => {
    const root = resolve(__dirname, '../..');
    const compose = readFileSync(resolve(root, 'docker-compose.yml'), 'utf8');
    expect(compose).toContain(
      'TRON_SOLID_BLOCK_STALL_SECONDS=${TRON_SOLID_BLOCK_STALL_SECONDS:-300}',
    );
    const example = readFileSync(resolve(root, '.env.example'), 'utf8');
    expect(example).toMatch(/^TRON_SOLID_BLOCK_STALL_SECONDS=300\r?$/m);
  });
});

/**
 * T226 (`LabelledCounterMissesFirstEvent`) — the TRON twin of the Ethereum
 * service's T180 B-2: the first event after a start raises the alarm.
 */
describe('T226 — the first event after a start raises the alarm', () => {
  const labelled = [
    ['tron-deposit-refund-limit-refused', depositRefundLimitRefusalsTotal, 3],
  ] as const;

  it.each(labelled)(
    '%s: every series it reads exists at 0 from the start',
    async (uid, metric, n) => {
      metric.reset();
      expect((await metric.get()).values).toEqual([]);
      publishAlarmCountersAtZero();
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

  it('no other increase() rule reads a labelled counter that is not listed here', () => {
    const rules = readFileSync(RULES_FILE, 'utf8');
    const read = new Set(
      [...rules.matchAll(/increase\((skinora_blockchain_[a-z0-9_]+)/g)].map((m) => m[1]),
    );
    const known = new Set(
      labelled.map(([, metric]) => (metric as unknown as { name: string }).name),
    );
    for (const name of read) {
      const metric = client.register.getSingleMetric(name) as unknown as { labelNames: string[] };
      if (metric.labelNames.length > 0) expect(known).toContain(name);
    }
    expect(read.size).toBeGreaterThan(known.size);
  });

  it('index.ts publishes them at start', () => {
    const entry = readFileSync(resolve(__dirname, 'index.ts'), 'utf8');
    expect(entry).toMatch(/^publishAlarmCountersAtZero\(\);$/m);
  });
});

describe('tron-deposit-refund-limit-refused (T172b) — wired to the series the sidecar exports', () => {
  it('fires on any refusal in the last hour, as critical, at once', async () => {
    const block = ruleBlock('tron-deposit-refund-limit-refused');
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
