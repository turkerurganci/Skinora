import { spawn } from 'node:child_process';
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { createServer, type AddressInfo } from 'node:net';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { afterAll, describe, expect, it } from 'vitest';
import { ConfigError, DEFAULT_SECRET_PATHS, loadConfig } from './index.js';

/**
 * T180 — the reconciliation interval and the monthly compute-unit budget are
 * written in three places (service default, docker-compose.yml, .env.example);
 * one left behind would silently win over the others (08 §11.6). And the budget
 * must really reach the gauge both quota alarms divide by.
 */
const REPO = resolve(__dirname, '../../..');
const read = (file: string) => readFileSync(join(REPO, file), 'utf8').replace(/\r\n/g, '\n');
const SEED = `${'abandon '.repeat(11)}about`;

function config(env: Record<string, string> = {}) {
  return loadConfig(
    {
      NODE_ENV: 'test',
      INTERNAL_KEY: 'test-internal-key-'.padEnd(64, 'k'),
      ETHEREUM_RPC_PRIMARY_URL: 'https://primary.example/key',
      ...env,
    },
    (path: string) => (path === DEFAULT_SECRET_PATHS.hdMnemonic ? SEED : null),
  );
}

describe('T180 — one default, three files', () => {
  it.each([
    ['ETHEREUM_RECONCILIATION_INTERVAL_MS', 21_600_000, () => config().reconciliation.intervalMs],
    ['ETHEREUM_RPC_MONTHLY_CU_BUDGET', 30_000_000, () => config().rpcMonthlyCuBudget],
  ] as const)('%s = %i everywhere', (name, value, fromService) => {
    expect(fromService()).toBe(value);
    expect(read('docker-compose.yml')).toMatch(
      new RegExp(`^ +- ${name}=\\$\\{${name}:-${value}\\}$`, 'm'),
    );
    expect(read('.env.example').match(new RegExp(`^${name}=(.*)$`, 'gm'))).toEqual([
      `${name}=${value}`,
    ]);
  });

  it('reads the budget from the environment and refuses a value that is not a positive number', () => {
    expect(config({ ETHEREUM_RPC_MONTHLY_CU_BUDGET: '15000000' }).rpcMonthlyCuBudget).toBe(
      15_000_000,
    );
    for (const bad of ['0', '-1', '30M']) {
      expect(() => config({ ETHEREUM_RPC_MONTHLY_CU_BUDGET: bad })).toThrow(ConfigError);
    }
  });
});

describe('T180 — the started service publishes the quota series', () => {
  const dir = mkdtempSync(join(tmpdir(), 'eth-quota-'));
  const files = { seed: join(dir, 'seed'), missing: join(dir, 'missing') };
  writeFileSync(files.seed, SEED + '\n');
  afterAll(() => rmSync(dir, { recursive: true, force: true, maxRetries: 10, retryDelay: 100 }));

  async function freePort(): Promise<number> {
    return new Promise((done) => {
      const probe = createServer();
      probe.listen(0, '127.0.0.1', () => {
        const { port } = probe.address() as AddressInfo;
        probe.close(() => done(port));
      });
    });
  }

  it('/metrics carries the budget of the primary provider only, and both counters from 0', async () => {
    const root = resolve(__dirname, '../..');
    const port = await freePort();
    const inherited = Object.fromEntries(
      Object.entries(process.env).filter(
        ([name]) => !/^(ETHEREUM_|INTERNAL_KEY|WEBHOOK_SECRET|PORT$)/.test(name),
      ),
    );
    const child = spawn(
      process.execPath,
      [resolve(root, 'node_modules/tsx/dist/cli.mjs'), 'src/index.ts'],
      {
        cwd: root,
        stdio: 'ignore',
        env: {
          ...inherited,
          NODE_ENV: 'test',
          PORT: String(port),
          LOKI_URL: 'http://127.0.0.1:9',
          INTERNAL_KEY: 'test-internal-key-'.padEnd(64, 'k'),
          ETHEREUM_HD_MNEMONIC_FILE: files.seed,
          ETHEREUM_TX_JOURNAL_DIR: join(dir, 'tx-journal'),
          ETHEREUM_HOT_WALLET_PRIVATE_KEY_FILE: files.missing,
          ETHEREUM_FUEL_WALLET_PRIVATE_KEY_FILE: files.missing,
          ETHEREUM_RPC_PRIMARY_URL: 'http://127.0.0.1:9/a',
          ETHEREUM_RPC_PRIMARY_NAME: 'first',
          ETHEREUM_RPC_BACKUP_URL: 'http://127.0.0.1:9/b',
          ETHEREUM_RPC_BACKUP_NAME: 'second',
          ETHEREUM_RPC_MONTHLY_CU_BUDGET: '12345678',
        },
      },
    );
    let text = '';
    try {
      for (let i = 0; i < 200 && text === ''; i++) {
        await new Promise((r) => setTimeout(r, 100));
        text = await fetch(`http://127.0.0.1:${port}/metrics`)
          .then((r) => r.text())
          .catch(() => '');
      }
    } finally {
      child.kill();
    }
    const series = (name: string) =>
      text.split('\n').filter((l) => l.startsWith(`${name}{`) || l.startsWith(`${name} `));
    expect(series('skinora_ethereum_rpc_monthly_compute_unit_budget')).toEqual([
      'skinora_ethereum_rpc_monthly_compute_unit_budget{provider="first"} 12345678',
    ]);
    expect(series('skinora_ethereum_rpc_quota_rejections_total')).toEqual([
      'skinora_ethereum_rpc_quota_rejections_total{provider="first"} 0',
      'skinora_ethereum_rpc_quota_rejections_total{provider="second"} 0',
    ]);
    expect(series('skinora_ethereum_rpc_compute_units_total').length).toBe(2 * 10);
  }, 60_000);
});
