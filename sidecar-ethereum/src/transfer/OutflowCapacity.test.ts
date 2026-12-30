import { mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { canonicalAddress } from '../address/canonicalAddress.js';
import { MAX_SIGNABLE_GAS_LIMIT } from '../fee/feeMath.js';
import { MAINNET_TOKEN_CONTRACTS } from '../network.js';
import { FakeSendChain } from '../testing/FakeEthereumChain.js';
import { EthereumHdWallet } from '../wallet/HdWalletService.js';
import { FeeWaitTracker } from './FeeWaitTracker.js';
import { TransferGuard } from './TransferGuard.js';
import { TransferService, type PayoutRequest } from './TransferService.js';
import { TxJournal, type JournalRecord } from './TxJournal.js';
import { formatUsdtAmount } from './units.js';

/**
 * T198 (08 §11.5, ⚠ PARA) — what is left of the hot wallet's 24-hour cap, as
 * the signer's own guard computes it at the last finalized block. The backend
 * opens a payout on it: a remainder larger than the signer will allow is the
 * failure that matters.
 */

const wallet = new EthereumHdWallet(`${'abandon '.repeat(11)}about`);
const HOT = wallet.deriveSigner(30);
const HOT_ADDRESS = canonicalAddress(HOT.address);
const COLD = canonicalAddress(wallet.derive(31).address);
const USDT = canonicalAddress(MAINNET_TOKEN_CONTRACTS.USDT);
const USDC = canonicalAddress(MAINNET_TOKEN_CONTRACTS.USDC);
const SELLER = '0x1111111111111111111111111111111111111111';
const HOUR = 3_600_000;
const UNIT = 1_000_000n;
const ID = (n: number) => `00000000-0000-0000-0000-${n.toString().padStart(12, '0')}`;

let dir: string;
let chain: FakeSendChain;
let clock: number;

beforeEach(() => {
  dir = mkdtempSync(join(tmpdir(), 'eth-capacity-'));
  chain = new FakeSendChain(USDT, USDC);
  chain.head = 20_100n;
  chain.finalized = 20_000n;
  chain.setToken(USDT, HOT.address, 1_000_000_000_000n);
  chain.setEth(HOT.address, 10n ** 18n);
  clock = 1_800_000_000_000;
});

afterEach(() => rmSync(dir, { recursive: true, force: true }));

interface Overrides {
  maxSingle?: bigint | null;
  maxDaily?: bigint | null;
  hot?: string | null;
  usdt?: string;
  acknowledged?: number;
}

function build(o: Overrides = {}) {
  const now = () => clock;
  const journal = new TxJournal(dir);
  const hot = o.hot === undefined ? HOT_ADDRESS : o.hot;
  const guard = new TransferGuard({
    rpc: chain.rpc,
    hotWalletAddress: hot,
    coldWalletAddress: COLD,
    tokenContracts: [USDT, USDC],
    maxSingleTransferUnits: o.maxSingle === undefined ? 3_000n * UNIT : o.maxSingle,
    maxDailyOutflowUnits: o.maxDaily === undefined ? 9_000n * UNIT : o.maxDaily,
    maxDailyDepositRefundUnits: null,
    now,
  });
  const service = new TransferService({
    rpc: chain.rpc,
    journal,
    feeWaits: new FeeWaitTracker(dir, now),
    guard,
    wallet,
    policy: {
      chainId: 11_155_111n,
      paymentToken: USDT,
      wrongTokenRefundToken: USDC,
      maxGasLimit: MAX_SIGNABLE_GAS_LIMIT,
    },
    hotWalletKey: HOT.privateKey,
    hotWalletAddress: hot,
    tokenContracts: { USDT: o.usdt === undefined ? USDT : o.usdt, USDC },
    prices: { ethUsdMicros: () => Promise.resolve(2_364_480_000n) },
    finalizedHead: () => chain.finalized,
    bumpAfterMs: 300_000,
    conflictConfirmMs: 30_000,
    acknowledgedNonces:
      o.acknowledged === undefined ? undefined : new Map([[HOT_ADDRESS, o.acknowledged]]),
    now,
  });
  return { service, journal, guard };
}

const payout = (n: number, amount: string): PayoutRequest => ({
  blockchainTransactionId: ID(n),
  toAddress: SELLER,
  amount,
  token: 'USDT',
  feeCapUsd: '0.50',
});

async function remaining(service: TransferService): Promise<bigint> {
  const c = await service.outflowCapacity(chain.finalized);
  return c.cap - c.onChain - c.inFlight;
}

/** What the signer would still sign right now, found by asking it (nothing is journalled by a refusal). */
async function signerAllows(guard: TransferGuard, journal: TxJournal, units: bigint) {
  try {
    await guard.assertHotWalletDailyLimit(units, chain.head, journal.all());
    return true;
  } catch {
    return false;
  }
}

function rewrite(journal: TxJournal, n: number, change: Partial<JournalRecord>): void {
  journal.put({ ...journal.get(`transfer:${ID(n)}`)!, ...change });
}

describe('the numbers', () => {
  it('chain outflow at the finalized block, signed-not-seen from the journal, cold moves left out', async () => {
    chain.addOutflowLog(USDT, HOT.address, SELLER, 2_450n * UNIT, 19_000n);
    chain.addOutflowLog(USDT, HOT.address, COLD, 5_000n * UNIT, 19_100n);
    chain.addOutflowLog(USDT, HOT.address, SELLER, 4_000n * UNIT, 12_800n); // before the window
    const { service } = build();
    await service.payout(payout(1, '120'));
    expect(await service.outflowCapacity(chain.finalized)).toEqual({
      cap: 9_000n * UNIT,
      onChain: 2_450n * UNIT,
      inFlight: 120n * UNIT,
      maxSingle: 3_000n * UNIT,
    });
  });

  it('the first block of the 7,200-block window counts, the one before does not', async () => {
    chain.addOutflowLog(USDT, HOT.address, SELLER, 1n * UNIT, 12_801n);
    chain.addOutflowLog(USDT, HOT.address, SELLER, 2n * UNIT, 12_800n);
    expect((await build().service.outflowCapacity(20_000n)).onChain).toBe(1n * UNIT);
  });

  it('a send mined above the finalized block is in flight, then moves to the chain side — never in neither, never in both', async () => {
    const { service } = build();
    await service.payout(payout(1, '1000'));
    expect(await service.outflowCapacity(chain.finalized)).toMatchObject({
      onChain: 0n,
      inFlight: 1_000n * UNIT,
    });
    chain.mine();
    await service.keepAll();
    expect(await service.outflowCapacity(chain.finalized)).toMatchObject({
      onChain: 0n,
      inFlight: 1_000n * UNIT,
    });
    chain.finalized = chain.head;
    expect(await service.outflowCapacity(chain.finalized)).toMatchObject({
      onChain: 1_000n * UNIT,
      inFlight: 0n,
    });
  });

  it('a transfer signed while the chain is being read counts', async () => {
    const { service } = build();
    const getLogs = chain.rpc.getLogs;
    let signed = false;
    chain.rpc.getLogs = async (filter) => {
      const logs = await getLogs(filter);
      if (!signed) {
        signed = true;
        await service.payout(payout(1, '700'));
      }
      return logs;
    };
    expect((await service.outflowCapacity(chain.finalized)).inFlight).toBe(700n * UNIT);
  });

  it('a transfer signed over 24 hours ago counts until the finalized block has shown it', async () => {
    const { service } = build();
    await service.payout(payout(1, '800')); // stays in the mempool
    clock += 25 * HOUR;
    expect((await service.outflowCapacity(chain.finalized)).inFlight).toBe(800n * UNIT);
    chain.mine(); // mined 25 h after its signature, not final yet
    await service.keepAll();
    expect((await service.outflowCapacity(chain.finalized)).inFlight).toBe(800n * UNIT);
    // Out of the window at last: 7,200 blocks later.
    chain.head += 8_000n;
    chain.finalized = chain.head;
    clock += 25 * HOUR;
    expect(await service.outflowCapacity(chain.finalized)).toMatchObject({
      onChain: 0n,
      inFlight: 0n,
    });
  });

  it('a revert counts until it is final', async () => {
    const { service, journal } = build();
    await service.payout(payout(1, '500'));
    chain.mine();
    await service.keepAll();
    chain.logs.length = 0; // a reverted transfer leaves no log
    const mined = journal.get(`transfer:${ID(1)}`)!.mined!;
    rewrite(journal, 1, { mined: { ...mined, status: 0, final: false } });
    expect((await service.outflowCapacity(chain.finalized)).inFlight).toBe(500n * UNIT);
    rewrite(journal, 1, { mined: { ...mined, status: 0, final: true } });
    expect((await service.outflowCapacity(chain.finalized)).inFlight).toBe(0n);
  });

  it('over the cap the parts say so; the endpoint floors the remainder at zero (OutflowCapacity handler test)', async () => {
    chain.addOutflowLog(USDT, HOT.address, SELLER, 9_500n * UNIT, 19_000n);
    expect(await remaining(build().service)).toBe(-500n * UNIT);
  });
});

describe('never larger than what the signer allows', () => {
  it('asked with exactly the remainder the signer agrees, whatever the mix of sends', async () => {
    let s = 7;
    const rnd = () => (s = (s * 1_103_515_245 + 12_345) % 2_147_483_648) / 2_147_483_648;
    const { service, journal, guard } = build({ maxDaily: 60_000n * UNIT });
    let checked = 0;
    for (let i = 1; i <= 25; i++) {
      const roll = rnd();
      if (roll < 0.5) {
        await service.payout(payout(i, String(1 + Math.floor(rnd() * 1_500)))).catch(() => {});
      } else if (roll < 0.8) {
        chain.mine();
        await service.keepAll();
      } else {
        chain.head += BigInt(Math.floor(rnd() * 400));
        clock += 600_000;
      }
      const lag = BigInt(Math.floor(rnd() * 100));
      if (chain.head - lag > chain.finalized) chain.finalized = chain.head - lag;
      const left = await remaining(service);
      if (left <= 0n) continue;
      checked++;
      expect(await signerAllows(guard, journal, left)).toBe(true);
    }
    expect(checked).toBeGreaterThan(15);
  }, 60_000);

  it('the capacity read does not change what the signer answers', async () => {
    chain.addOutflowLog(USDT, HOT.address, SELLER, 8_000n * UNIT, 20_050n); // latest only
    const { service, guard, journal } = build();
    expect((await service.outflowCapacity(chain.finalized)).onChain).toBe(0n);
    expect(await signerAllows(guard, journal, 1_000n * UNIT)).toBe(true);
    expect(await signerAllows(guard, journal, 1_000n * UNIT + 1n)).toBe(false);
    // Once the signer has read the newer block, the capacity knows it too.
    expect((await service.outflowCapacity(chain.finalized)).onChain).toBe(8_000n * UNIT);
  });

  it('a capacity read that ends after the signer’s does not make the signer read blocks again', async () => {
    const { service, guard, journal } = build();
    const getLogs = chain.rpc.getLogs;
    const asked: Array<[bigint, bigint]> = [];
    let release = () => {};
    chain.rpc.getLogs = async (filter) => {
      asked.push([filter.fromBlock, filter.toBlock]);
      if (filter.toBlock === chain.finalized) await new Promise<void>((r) => (release = r));
      return getLogs(filter);
    };
    const capacity = service.outflowCapacity(chain.finalized);
    await vi.waitFor(() => expect(asked).toHaveLength(1));
    await signerAllows(guard, journal, 1n);
    release();
    await capacity;
    chain.head += 1n;
    await signerAllows(guard, journal, 1n);
    expect(asked.at(-1)).toEqual([chain.head, chain.head]);
  });
});

/** The two rules only the signing check has; the capacity read counts both sends until they are final. */
describe('what the signing check itself does not count', () => {
  it('a transfer signed over 24 hours ago', async () => {
    const { service, guard, journal } = build();
    await service.payout(payout(1, '800')); // stays in the mempool
    clock += 24 * HOUR;
    expect(await signerAllows(guard, journal, 8_200n * UNIT)).toBe(true);
    expect(await signerAllows(guard, journal, 8_200n * UNIT + 1n)).toBe(false);
    clock += 1;
    expect(await signerAllows(guard, journal, 9_000n * UNIT)).toBe(true);
    expect(await signerAllows(guard, journal, 9_000n * UNIT + 1n)).toBe(false);
  });

  it('a transaction that reverted on chain, final or not', async () => {
    const { service, guard, journal } = build();
    await service.payout(payout(1, '500'));
    chain.mine();
    await service.keepAll();
    chain.logs.length = 0; // a reverted transfer leaves no log
    const mined = journal.get(`transfer:${ID(1)}`)!.mined!;
    rewrite(journal, 1, { mined: { ...mined, status: 1, final: false } });
    expect(await signerAllows(guard, journal, 8_500n * UNIT)).toBe(true);
    expect(await signerAllows(guard, journal, 8_500n * UNIT + 1n)).toBe(false);
    for (const final of [false, true]) {
      rewrite(journal, 1, { mined: { ...mined, status: 0, final } });
      expect(await signerAllows(guard, journal, 9_000n * UNIT)).toBe(true);
      expect(await signerAllows(guard, journal, 9_000n * UNIT + 1n)).toBe(false);
    }
  });
});

describe('it refuses rather than guess', () => {
  it.each<[string, Overrides]>([
    ['no daily cap', { maxDaily: null }],
    ['no single-transfer cap', { maxSingle: null }],
    ['no hot wallet', { hot: null }],
    ['no USDT contract', { usdt: '' }],
  ])('%s → TRANSFER_LIMIT_NOT_CONFIGURED, no request', async (_n, o) => {
    const getLogs = vi.spyOn(chain.rpc, 'getLogs');
    await expect(build(o).service.outflowCapacity(20_000n)).rejects.toMatchObject({
      code: 'TRANSFER_LIMIT_NOT_CONFIGURED',
    });
    if (!('maxDaily' in o)) expect(getLogs).not.toHaveBeenCalled();
  });

  it('unreadable history', async () => {
    const { service } = build();
    chain.rpc.getLogs = () => Promise.reject(new Error('boom'));
    await expect(service.outflowCapacity(20_000n)).rejects.toMatchObject({
      code: 'OUTFLOW_HISTORY_UNAVAILABLE',
    });
  });

  it('a lost journal: the chain is ahead of it', async () => {
    chain.foreignSend(HOT.address);
    await expect(build().service.outflowCapacity(20_000n)).rejects.toMatchObject({
      code: 'JOURNAL_BEHIND_CHAIN',
    });
  });

  it('a pending transaction the journal does not hold', async () => {
    chain.foreignPending(HOT.address);
    await expect(build().service.outflowCapacity(20_000n)).rejects.toMatchObject({
      code: 'JOURNAL_BEHIND_CHAIN',
    });
  });

  it('an acknowledged nonce that the finalized block does not show yet', async () => {
    chain.foreignSend(HOT.address);
    chain.foreignSend(HOT.address);
    let finalCount = 1;
    const count = chain.rpc.getTransactionCount;
    chain.rpc.getTransactionCount = async (address, block) =>
      block === 20_000n ? finalCount : count(address, block);
    const { service } = build({ acknowledged: 2 });
    await expect(service.outflowCapacity(20_000n)).rejects.toMatchObject({
      code: 'OUTFLOW_HISTORY_INCOMPLETE',
    });
    finalCount = 2;
    expect(await remaining(service)).toBe(9_000n * UNIT);
  });

  it('a nonce conflict of the last 24 hours, even beside an older one', async () => {
    const { service, journal } = build();
    await service.payout(payout(1, '10'));
    await service.payout(payout(2, '10'));
    const conflict = (hoursAgo: number) => ({
      conflict: { detectedAt: clock - hoursAgo * HOUR, chainNonce: 1 },
    });
    rewrite(journal, 1, conflict(30));
    expect((await service.outflowCapacity(20_000n)).inFlight).toBe(10n * UNIT);
    rewrite(journal, 2, conflict(23));
    await expect(service.outflowCapacity(20_000n)).rejects.toMatchObject({
      code: 'OUTFLOW_HISTORY_INCOMPLETE',
    });
  });
});

it('formatUsdtAmount is exact, with at least two decimals', () => {
  expect([0n, 1n, 9_000n * UNIT, 120_500_000n, 1_234_567n].map(formatUsdtAmount)).toEqual([
    '0.00',
    '0.000001',
    '9000.00',
    '120.50',
    '1.234567',
  ]);
});
