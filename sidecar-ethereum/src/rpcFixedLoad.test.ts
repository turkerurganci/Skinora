import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import type { Request, Response } from 'express';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { walletBalancesHandler } from './api/balancesHandler.js';
import { DEFAULT_SECRET_PATHS, loadConfig } from './config/index.js';
import { rpcComputeUnitsTotal } from './metrics.js';
import { CU_COST, type RpcMethod } from './rpc/computeUnits.js';
import { EthereumRpcClient } from './rpc/RpcClient.js';
import { FakeEthereumChain } from './testing/FakeEthereumChain.js';
import { deposit } from './testing/monitorHarness.js';
import { TxJournal } from './transfer/TxJournal.js';
import { EthereumHdWallet } from './wallet/HdWalletService.js';
import { buildOutbound, buildServices } from './wiring.js';

/**
 * T180, acceptance criterion 4 — the service's fixed RPC load, measured: the
 * real configuration defaults, the real wiring and timers (`buildServices`,
 * `buildOutbound`, the keeper) and the backend's own periodic question over a
 * fake chain with mainnet's rhythm (a block every 12 s, `finalized` one epoch
 * further every 32 blocks), with the clock run fast. Every request the provider
 * would have received is counted by method.
 *
 * <para>
 * What this does NOT show: the provider's own bill. Requests are priced with
 * the published table; the 7-day comparison with the provider's dashboard is
 * 08 §11.10 Ö5, after the release.
 * </para>
 *
 * Set `T180_MEASURE_OUT` to a file path to get the raw numbers.
 */

const MNEMONIC = `${'abandon '.repeat(11)}about`;
const HOUR = 3_600;
const EPOCH_BLOCKS = 32n;
const BLOCK_SECONDS = 12;
const HOURS_PER_MONTH = 720;

let journalDir: string;

beforeEach(() => {
  vi.useFakeTimers();
  journalDir = mkdtempSync(join(tmpdir(), 'eth-load-'));
});
afterEach(() => {
  vi.useRealTimers();
  rmSync(journalDir, { recursive: true, force: true, maxRetries: 10, retryDelay: 100 });
});

type Load = Partial<Record<RpcMethod, number>>;

async function countedCu(): Promise<number> {
  return (await rpcComputeUnitsTotal.get()).values.reduce((s, v) => s + v.value, 0);
}

/** Runs the service for `warmupSeconds + seconds` and returns the requests of the last `seconds`. */
async function measure(options: {
  warmupSeconds: number;
  seconds: number;
  deposits: number;
  env?: Record<string, string>;
}): Promise<{ requests: Load; cu: number; counterCu: number }> {
  const hd = new EthereumHdWallet(MNEMONIC);
  const secrets: Record<string, string> = {
    [DEFAULT_SECRET_PATHS.hdMnemonic]: MNEMONIC,
    [DEFAULT_SECRET_PATHS.hotWalletKey]: hd.deriveSigner(30).privateKey,
    [DEFAULT_SECRET_PATHS.fuelWalletKey]: hd.deriveSigner(40).privateKey,
  };
  const config = loadConfig(
    {
      NODE_ENV: 'test',
      ETHEREUM_NETWORK: 'mainnet',
      INTERNAL_KEY: 'test-internal-key-'.padEnd(64, 'k'),
      WEBHOOK_SECRET: 'test-webhook-secret-'.padEnd(64, 'w'),
      ETHEREUM_RPC_PRIMARY_URL: 'https://primary.example/key',
      ETHEREUM_RPC_PRIMARY_NAME: 't180-load',
      ETHEREUM_HOT_WALLET_ADDRESS: hd.deriveSigner(30).address,
      ETHEREUM_TX_JOURNAL_DIR: journalDir,
      ...options.env,
    },
    (path: string) => secrets[path] ?? null,
  );
  // finalized + 25 min must cover the fake chain's own finality lag.
  const chain = new FakeEthereumChain({ chainId: config.chainId });
  let latest = 200n;
  const finalizedFor = (n: bigint) => ((n - 2n * EPOCH_BLOCKS) / EPOCH_BLOCKS) * EPOCH_BLOCKS;
  chain.mineTo(latest);
  chain.finalize(finalizedFor(latest));
  vi.setSystemTime(chain.timestampOf(latest) * 1000);

  const rpc = new EthereumRpcClient({
    providers: config.rpc.providers,
    chainId: config.chainId,
    timeoutMs: config.rpc.timeoutMs,
    failoverCooldownMs: config.rpc.failoverCooldownMs,
    fetchFn: chain.fetchFn,
  });
  const services = buildServices(config, rpc, { send: async () => undefined });
  const outbound = buildOutbound(config, {
    rpc,
    journal: new TxJournal(journalDir),
    wallet: hd,
    finalizedHead: () => services.finality.status().snapshot?.number ?? null,
    feeHotWalletAddress: config.hotWalletAddress,
    fuelLedger: services.fuel,
  });
  services.start();
  outbound.walletBalances.start();
  const keeper = setInterval(
    () => void outbound.transfers.keepAll(),
    config.transfers.keeperIntervalMs,
  );
  for (let i = 1; i <= options.deposits; i++) {
    services.registry.startActive({
      address: deposit(i),
      paymentAddressId: `pa-${i}`,
      transactionId: `tx-${i}`,
      expectedContract: config.tokenContracts.USDT,
      expectedSymbol: 'USDT',
      cadence: 'HOLDING',
    });
  }
  // The backend's HotWalletMonitorJob (hot_wallet.monitor_cron, every 15 min)
  // asks this service for the hot wallet's balances — one address.
  const balances = walletBalancesHandler({
    reader: services.reader,
    finality: () => services.finality.status(),
    maxFinalizedAgeSeconds: config.reconciliation.maxFinalizedAgeSeconds,
  });
  let answers = 0;
  const askHotWallet = () => {
    const res = {
      status: (code: number) => {
        if (code === 200) answers++;
        return res;
      },
      json: () => res,
    };
    void balances(
      {
        body: { addresses: [config.hotWalletAddress] },
        log: { warn: () => undefined },
      } as unknown as Request,
      res as unknown as Response,
    );
  };
  const backend = setInterval(askHotWallet, 15 * 60_000);

  const run = async (seconds: number) => {
    for (let t = 0; t < seconds; t += BLOCK_SECONDS) {
      await vi.advanceTimersByTimeAsync(BLOCK_SECONDS * 1000);
      latest += 1n;
      chain.mineTo(latest);
      if (finalizedFor(latest) > chain.finalized) chain.finalize(finalizedFor(latest));
    }
  };
  await run(options.warmupSeconds);
  const from = chain.calls.length;
  const counterFrom = await countedCu();
  const answersFrom = answers;
  await run(options.seconds);

  const requests: Load = {};
  for (const call of chain.calls.slice(from)) {
    const method = call.method as RpcMethod;
    requests[method] = (requests[method] ?? 0) + 1;
  }
  const counterCu = (await countedCu()) - counterFrom;
  expect(answers - answersFrom).toBe(options.seconds / 900);
  services.stop();
  outbound.walletBalances.stop();
  clearInterval(keeper);
  clearInterval(backend);

  const cu = Object.entries(requests).reduce((s, [m, n]) => s + n * CU_COST[m as RpcMethod], 0);
  const out = process.env.T180_MEASURE_OUT;
  if (out) {
    const line = {
      ...options,
      requests,
      cu,
      counterCu,
      monthlyCu: (cu * 3600 * HOURS_PER_MONTH) / options.seconds,
    };
    writeFileSync(out, JSON.stringify(line) + '\n', { flag: 'a' });
  }
  return { requests, cu, counterCu };
}

describe('T180 — fixed RPC load at the default settings (fake provider, fast clock)', () => {
  it('one hour: the requests per method are the ones 08 §11.6 multiplies', async () => {
    // One watched deposit: with none the scanner has nothing to ask for.
    const { requests, cu, counterCu } = await measure({
      warmupSeconds: 600,
      seconds: HOUR,
      deposits: 1,
    });
    // finalized head every 30 s (120) + one `latest` per wallet reading (12)
    expect(requests.eth_getBlockByNumber).toBe(120 + 12);
    // two platform wallets every 5 min + the backend's hot wallet question (4)
    expect(requests.eth_getBalance).toBe(12 * 2 + 4);
    // four USDT switches every 10 min + two tokens of the hot wallet question
    expect(requests.eth_call).toBe(6 * 4 + 4 * 2);
    // 9.375 epochs an hour (9 or 10 fall into one), 4 ranges of 10 blocks, 2 queries
    expect([9 * 8, 10 * 8]).toContain(requests.eth_getLogs);
    // Nothing else is asked for on a timer — no fee reading either.
    expect(Object.keys(requests).sort()).toEqual([
      'eth_call',
      'eth_getBalance',
      'eth_getBlockByNumber',
      'eth_getLogs',
    ]);
    expect(counterCu).toBe(cu);
  });

  // Simulated days take real seconds, more on a busy machine.
  const SLOW = 120_000;

  it(
    'a day: the monthly total is the one 08 §11.6 states, and the 6-hourly round costs 72 CU per deposit',
    async () => {
      const one = await measure({ warmupSeconds: 600, seconds: 24 * HOUR, deposits: 1 });
      const eleven = await measure({ warmupSeconds: 600, seconds: 24 * HOUR, deposits: 11 });

      // Four rounds a day; every other request is the same with 1 or 11 deposits.
      expect(eleven.cu - one.cu).toBe(4 * 10 * 72);
      const fixedPerMonth = (one.cu - 4 * 72) * 30;
      expect(one.requests.eth_getLogs).toBe(225 * 4 * 2);
      expect(fixedPerMonth).toBe(
        1_728_000 + // finalized head
          3_240_000 + // payment scan
          518_400 + // platform wallets
          449_280 + // USDT switches
          207_360, // the backend's hot wallet question
      );
      expect(one.counterCu).toBe(one.cu);
    },
    SLOW,
  );

  it(
    'control: at the old hourly interval a deposit costs six times as much',
    async () => {
      const env = { ETHEREUM_RECONCILIATION_INTERVAL_MS: '3600000' };
      const one = await measure({ warmupSeconds: 600, seconds: 6 * HOUR, deposits: 1, env });
      const eleven = await measure({ warmupSeconds: 600, seconds: 6 * HOUR, deposits: 11, env });
      // Six rounds in six hours, where the default interval has one.
      expect(eleven.cu - one.cu).toBe(6 * 10 * 72);
    },
    SLOW,
  );
});
