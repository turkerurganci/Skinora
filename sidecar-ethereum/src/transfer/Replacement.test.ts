import { mkdtempSync, readFileSync, readdirSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { Transaction } from 'ethers';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { canonicalAddress } from '../address/canonicalAddress.js';
import { checksummedEvmAddress } from '../address/evmAddress.js';
import { MAX_SIGNABLE_GAS_LIMIT } from '../fee/feeMath.js';
import { MAINNET_TOKEN_CONTRACTS } from '../network.js';
import { RpcError } from '../rpc/RpcClient.js';
import { FakeSendChain } from '../testing/FakeEthereumChain.js';
import { EthereumHdWallet } from '../wallet/HdWalletService.js';
import { DepositRefundPermitStore } from './DepositRefundPermits.js';
import { FeeWaitTracker } from './FeeWaitTracker.js';
import { TransferGuard, type TransferGuardDeps } from './TransferGuard.js';
import {
  TransferService,
  type PayoutRequest,
  type RefundRequest,
  type SweepRequest,
} from './TransferService.js';
import { TxJournal } from './TxJournal.js';

/**
 * T179 (⚠ PARA) — a row opened again after its transaction reverted is signed
 * again: really, once, with a new hash. Everything else about "one id, one
 * signature" (T152) stays: without the reverted hash, or with one the chain
 * does not show final and reverted, the journal answers and nothing is signed.
 */

const wallet = new EthereumHdWallet(`${'abandon '.repeat(11)}about`);
const HOT = wallet.deriveSigner(30);
const FUEL = wallet.deriveSigner(40);
const DEPOSIT = wallet.derive(5);
const COLD = canonicalAddress(wallet.derive(31).address);
const USDT = canonicalAddress(MAINNET_TOKEN_CONTRACTS.USDT);
const USDC = canonicalAddress(MAINNET_TOKEN_CONTRACTS.USDC);
const SELLER = '0x1111111111111111111111111111111111111111';
const GUID = '00000000-0000-0000-0000-000000000001';
const ONE_ETH = 10n ** 18n;

let dir: string;
let chain: FakeSendChain;
let clock: number;

beforeEach(() => {
  dir = mkdtempSync(join(tmpdir(), 'eth-replace-'));
  chain = new FakeSendChain(USDT, USDC);
  chain.setToken(USDT, HOT.address, 1_000_000_000n);
  chain.setToken(USDT, DEPOSIT.address, 50_000_000n);
  chain.setEth(HOT.address, ONE_ETH);
  chain.setEth(FUEL.address, ONE_ETH);
  clock = 1_800_000_000_000;
});
afterEach(() => rmSync(dir, { recursive: true, force: true }));

/** A service over the journal on disk; calling it again is a restart. */
function build(
  acknowledged?: ReadonlyMap<string, number>,
  limits: Partial<TransferGuardDeps> = {},
) {
  const now = () => clock;
  const journal = new TxJournal(dir);
  const service = new TransferService({
    rpc: chain.rpc,
    journal,
    feeWaits: new FeeWaitTracker(dir, now),
    guard: new TransferGuard({
      rpc: chain.rpc,
      hotWalletAddress: canonicalAddress(HOT.address),
      coldWalletAddress: COLD,
      tokenContracts: [USDT, USDC],
      maxSingleTransferUnits: 5_000_000_000n,
      maxDailyOutflowUnits: 20_000_000_000n,
      maxDailyDepositRefundUnits: 1_000_000_000_000n,
      now,
      ...limits,
    }),
    wallet,
    policy: {
      chainId: 11_155_111n,
      paymentToken: USDT,
      wrongTokenRefundToken: USDC,
      maxGasLimit: MAX_SIGNABLE_GAS_LIMIT,
    },
    hotWalletKey: HOT.privateKey,
    hotWalletAddress: canonicalAddress(HOT.address),
    tokenContracts: { USDT, USDC },
    prices: { ethUsdMicros: () => Promise.resolve(2_364_480_000n) },
    finalizedHead: () => chain.finalized,
    bumpAfterMs: 300_000,
    conflictConfirmMs: 30_000,
    acknowledgedNonces: acknowledged,
    fuel: {
      key: FUEL.privateKey,
      maxSingleWei: 10n ** 15n,
      maxDailyWei: 10n ** 16n,
      coldWalletAddress: COLD,
    },
    now,
  });
  return { service, journal };
}

const payout = (replaces?: string, change: Partial<PayoutRequest> = {}): PayoutRequest => ({
  blockchainTransactionId: GUID,
  toAddress: SELLER,
  amount: '12.5',
  token: 'USDT',
  feeCapUsd: '0.50',
  ...(replaces ? { replacesRevertedTxHash: replaces } : {}),
  ...change,
});

const sweep = (replaces?: string): SweepRequest => ({
  blockchainTransactionId: GUID,
  depositIndex: 5,
  depositAddress: DEPOSIT.address,
  toHotWalletAddress: HOT.address,
  amount: '50',
  token: 'USDT',
  feeCapUsd: '0.50',
  ...(replaces ? { replacesRevertedTxHash: replaces } : {}),
});

function mineReverted(): void {
  chain.usdtState.paused = true;
  chain.mine();
  chain.usdtState.paused = false;
}
const finalize = () => (chain.finalized = chain.head);

/** Distinct token transactions handed to the node. */
const signatures = () =>
  new Set(
    chain.sent
      .map((raw) => Transaction.from(raw))
      .filter((t) => t.data !== '0x')
      .map((t) => t.hash),
  );

async function revertedPayout(): Promise<string> {
  const { txHash } = await build().service.payout(payout());
  mineReverted();
  finalize();
  expect(chain.token(USDT, SELLER)).toBe(0n);
  return txHash;
}

describe('a reverted transaction is signed again — once', () => {
  it('gets a new hash and nonce, is delivered, and the money moves exactly once', async () => {
    const first = await revertedPayout();
    const { service, journal } = build();

    const second = await service.payout(payout(first));
    expect(second.replayed).toBe(false);
    expect(second.txHash).not.toBe(first);
    expect(second.nonce).toBe(1);
    chain.mine();
    finalize();

    expect(chain.token(USDT, SELLER)).toBe(12_500_000n);
    expect(await service.status(first)).toMatchObject({ contractRet: 'REVERT', txHash: first });
    expect(await service.status(second.txHash)).toMatchObject({
      contractRet: 'SUCCESS',
      finalized: true,
    });
    // The first record is untouched; the second says what it replaced.
    expect(journal.get(`transfer:${GUID}`)?.attempts[0].hash).toBe(first);
    expect(journal.get(`transfer:${GUID}:r1`)).toMatchObject({ replaces: first, nonce: 1 });
  });

  it('the same question again — lost answer, restart, two at once — signs nothing more', async () => {
    const first = await revertedPayout();
    const { service } = build();
    const [a, b] = await Promise.all([
      service.payout(payout(first)),
      service.payout(payout(first)),
    ]);
    expect(a.txHash).toBe(b.txHash);

    const restarted = build().service;
    expect((await restarted.payout(payout(first))).txHash).toBe(a.txHash);
    chain.mine();
    expect((await restarted.payout(payout(first))).txHash).toBe(a.txHash);
    finalize();
    expect(await restarted.payout(payout(first))).toMatchObject({
      txHash: a.txHash,
      replayed: true,
    });

    expect(signatures().size).toBe(2);
    expect(chain.token(USDT, SELLER)).toBe(12_500_000n);
  });

  it('a second revert needs its own hash; the first one no longer opens anything', async () => {
    const first = await revertedPayout();
    const { service } = build();
    const second = await service.payout(payout(first));
    mineReverted();
    finalize();

    expect((await service.payout(payout(first))).txHash).toBe(second.txHash);
    expect(signatures().size).toBe(2);

    const third = await service.payout(payout(second.txHash));
    expect([first, second.txHash]).not.toContain(third.txHash);
    expect((await service.payout(payout(first))).txHash).toBe(third.txHash);
    expect((await service.payout(payout(second.txHash))).txHash).toBe(third.txHash);
    chain.mine();
    expect(signatures().size).toBe(3);
    expect(chain.token(USDT, SELLER)).toBe(12_500_000n);
  });

  it('the eleventh signature is found after the tenth, also when the files are read back', async () => {
    let last = await revertedPayout();
    for (let i = 1; i <= 11; i++) {
      // A restart reads the files by name: r1, r10, r11, r2 …
      const next = await build().service.payout(payout(last));
      expect(next).toMatchObject({ replayed: false, nonce: i });
      last = next.txHash;
      mineReverted();
      finalize();
    }
    const { service, journal } = build();
    expect(journal.generations(`transfer:${GUID}`).map((r) => r.nonce)).toEqual([
      0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11,
    ]);
    expect((await service.signingRecord(GUID, HOT.address)).record?.hashes).toEqual([last]);
  });

  it('an operator permit written for the refund also lets its second signature past the cap', async () => {
    const refund = (replaces?: string): RefundRequest => ({
      blockchainTransactionId: GUID,
      depositIndex: 5,
      depositAddress: DEPOSIT.address,
      toBuyerAddress: SELLER,
      amount: '10',
      token: 'USDT',
      refundType: 'EXCESS_REFUND',
      feeCapUsd: '0.50',
      ...(replaces ? { replacesRevertedTxHash: replaces } : {}),
    });
    chain.setEth(DEPOSIT.address, ONE_ETH);
    const { txHash } = await build().service.refund(refund());
    mineReverted();
    finalize();

    const permits = new DepositRefundPermitStore({
      baseDir: dir,
      network: 'ETHEREUM',
      isValidAddress: (a) => checksummedEvmAddress(a) !== null,
      now: () => clock,
    });
    const limits = { maxDailyDepositRefundUnits: 1n, depositRefundPermits: permits };
    await expect(build(undefined, limits).service.refund(refund(txHash))).rejects.toMatchObject({
      code: 'DEPOSIT_REFUND_DAILY_LIMIT_EXCEEDED',
    });
    permits.create({
      blockchainTransactionId: GUID,
      recipient: SELLER,
      amount: '10',
      createdBy: 'operator',
      reason: 'second signature of the same refund',
    });
    const second = await build(undefined, limits).service.refund(refund(txHash));
    expect(second.replayed).toBe(false);
    expect(permits.list()[0].consumedBy).toBe(`transfer:${GUID}:r1`);
  });

  it('a replacement survives a restart: its file is read back and still answers', async () => {
    const first = await revertedPayout();
    const second = await build().service.payout(payout(first));
    expect(readdirSync(dir)).toContain(`transfer-${GUID}-r1.json`);
    const { journal } = build();
    expect(journal.generations(`transfer:${GUID}`).map((r) => r.attempts[0].hash)).toEqual([
      first,
      second.txHash,
    ]);
  });

  it('a reverted sweep gets its own fuel for the second signature', async () => {
    chain.chargeGas = true;
    const waits = (request: SweepRequest) =>
      expect(build().service.sweep(request)).rejects.toMatchObject({ reason: 'FUEL_PENDING' });
    await waits(sweep());
    chain.mine();
    const first = await build().service.sweep(sweep());
    mineReverted();
    finalize();
    await build().service.keepAll(); // the reverted send no longer reserves gas
    chain.setEth(DEPOSIT.address, 0n);

    await waits(sweep(first.txHash));
    await waits(sweep(first.txHash)); // one fuel, however often it is asked
    chain.mine();
    const { service, journal } = build();
    const second = await service.sweep(sweep(first.txHash));
    chain.mine();

    expect(second.txHash).not.toBe(first.txHash);
    expect(
      journal
        .all()
        .filter((r) => r.purpose === 'FUEL')
        .map((r) => r.id)
        .sort(),
    ).toEqual([`fuel:${GUID}`, `fuel:${GUID}:r1`]);
    expect(chain.token(USDT, DEPOSIT.address)).toBe(0n);
    expect(chain.token(USDT, HOT.address)).toBe(1_050_000_000n);
  });
});

describe('nothing is signed again', () => {
  it('without the reverted hash: the journal answers with the old one', async () => {
    const first = await revertedPayout();
    expect(await build().service.payout(payout())).toMatchObject({ txHash: first, replayed: true });
    expect(signatures().size).toBe(1);
  });

  it('while the transaction waits, succeeded, or its revert is not final yet', async () => {
    const { service } = build();
    const { txHash } = await service.payout(payout());
    expect((await service.payout(payout(txHash))).txHash).toBe(txHash); // in the mempool
    mineReverted();
    expect((await service.payout(payout(txHash))).txHash).toBe(txHash); // reverted, not final
    expect(signatures().size).toBe(1);
  });

  it('when the transaction succeeded', async () => {
    const { service } = build();
    const { txHash } = await service.payout(payout());
    chain.mine();
    finalize();
    expect((await service.payout(payout(txHash))).txHash).toBe(txHash);
    expect(signatures().size).toBe(1);
    expect(chain.token(USDT, SELLER)).toBe(12_500_000n);
  });

  it('for a hash this request never had', async () => {
    await revertedPayout();
    await expect(build().service.payout(payout('0x' + 'cd'.repeat(32)))).rejects.toMatchObject({
      code: 'REVERTED_HASH_MISMATCH',
      retryable: false,
    });
    expect(signatures().size).toBe(1);
  });

  it('for other parameters under the same id', async () => {
    const first = await revertedPayout();
    await expect(build().service.payout(payout(first, { amount: '12.6' }))).rejects.toMatchObject({
      code: 'IDEMPOTENCY_CONFLICT',
    });
    expect(signatures().size).toBe(1);
  });

  it('when the journal says another transaction took its nonce', async () => {
    const first = await revertedPayout();
    const { service, journal } = build();
    const record = journal.get(`transfer:${GUID}`)!;
    journal.put({ ...record, conflict: { detectedAt: clock, chainNonce: 1 } });
    await expect(service.payout(payout(first))).rejects.toMatchObject({
      code: 'TRANSFER_NONCE_CONFLICT',
    });
    expect(signatures().size).toBe(1);
  });

  it('while the node cannot be read', async () => {
    const first = await revertedPayout();
    const { service } = build();
    chain.down = true;
    await expect(service.payout(payout(first))).rejects.toThrow();
    chain.down = false;
    expect(signatures().size).toBe(1);
  });
});

describe('the backend records another hot wallet as the sender (doğrulama tur 2, bulgu 1)', () => {
  const FORMER = wallet.deriveSigner(32);
  const hotRefund = (change: Partial<RefundRequest> = {}): RefundRequest => ({
    blockchainTransactionId: GUID,
    source: 'HOT_WALLET',
    depositIndex: null,
    depositAddress: null,
    toBuyerAddress: SELLER,
    amount: '10',
    token: 'USDT',
    refundType: 'BUYER_REFUND',
    feeCapUsd: '0.50',
    ...change,
  });

  it('a payout and a hot-wallet refund wait, nothing is signed', async () => {
    const { service, journal } = build();
    const expectedFromAddress = FORMER.address;
    for (const send of [
      () => service.payout(payout(undefined, { expectedFromAddress })),
      () => service.refund(hotRefund({ expectedFromAddress })),
    ]) {
      await expect(send()).rejects.toMatchObject({ reason: 'HOT_WALLET_MISMATCH' });
    }
    expect(journal.all()).toHaveLength(0);
    expect(signatures().size).toBe(0);
  });

  it('the same wallet in any spelling is signed', async () => {
    const { service } = build();
    const lower = HOT.address.toLowerCase();
    expect(await service.payout(payout(undefined, { expectedFromAddress: lower }))).toMatchObject({
      replayed: false,
    });
  });

  it('what is already signed under the id is still answered from the journal', async () => {
    const { service } = build();
    const { txHash } = await service.payout(payout());
    expect(
      await service.payout(payout(undefined, { expectedFromAddress: FORMER.address })),
    ).toMatchObject({ txHash, replayed: true });
  });

  it('"wait" is not said while the former wallet has a nonce the journal cannot explain', async () => {
    chain.nonces.set(canonicalAddress(FORMER.address), 1);
    await expect(
      build().service.payout(payout(undefined, { expectedFromAddress: FORMER.address })),
    ).rejects.toMatchObject({ code: 'JOURNAL_BEHIND_CHAIN' });
  });
});

describe('the journal was lost — the chain alone decides', () => {
  const lose = () => {
    for (const name of readdirSync(dir)) rmSync(join(dir, name));
    return build(new Map([[canonicalAddress(HOT.address), chain.nonce(HOT.address)]]));
  };

  it('a final revert of this account and token is signed again, once', async () => {
    const first = await revertedPayout();
    const { service, journal } = lose();
    const second = await service.payout(payout(first));
    expect((await service.payout(payout(first))).txHash).toBe(second.txHash);
    chain.mine();
    expect(second.txHash).not.toBe(first);
    expect(journal.get(`transfer:${GUID}`)?.replaces).toBe(first);
    expect(chain.token(USDT, SELLER)).toBe(12_500_000n);
  });

  it('a hash that succeeded is refused for good', async () => {
    const { txHash } = await build().service.payout(payout());
    chain.mine();
    finalize();
    await expect(lose().service.payout(payout(txHash))).rejects.toMatchObject({
      code: 'REVERTED_HASH_MISMATCH',
      retryable: false,
    });
    expect(signatures().size).toBe(1);
  });

  it('a hash that is unknown or not final is asked again later', async () => {
    const { txHash } = await build().service.payout(payout());
    mineReverted();
    const { service } = lose();
    for (const hash of [txHash, '0x' + 'ef'.repeat(32)]) {
      await expect(service.payout(payout(hash))).rejects.toMatchObject({
        code: 'REVERTED_HASH_NOT_FINAL',
        retryable: true,
      });
    }
    expect(signatures().size).toBe(1);
  });

  it.each([
    ['another account', { from: SELLER }],
    ['another contract', { to: USDC }],
  ])('a revert of %s is refused', async (_name, change) => {
    const first = await revertedPayout();
    chain.receipts.set(first, { ...chain.receipts.get(first)!, ...change });
    await expect(lose().service.payout(payout(first))).rejects.toMatchObject({
      code: 'REVERTED_HASH_MISMATCH',
    });
    expect(signatures().size).toBe(1);
  });
});

/**
 * Doğrulama tur 1, bulgu 1, 4. adım (⚠ PARA): "bekle" cevabı backend'e
 * "imzalanmadı" der ve gönderim damgasını siler; damgasız satırın işleminde
 * iade açılabilir. Kaybolan imza zincirdeyken bu cevap verilemez.
 */
describe('a wait never hides a signature the journal lost', () => {
  const OTHER = '00000000-0000-0000-0000-000000000002';
  const lose = () => {
    for (const name of readdirSync(dir)) rmSync(join(dir, name));
  };
  const behind = { code: 'JOURNAL_BEHIND_CHAIN' };

  it('a payout opened again, paid by the lost signature: above the fee cap it still stops', async () => {
    const first = await revertedPayout();
    const backup = new Map(
      readdirSync(dir).map((name) => [name, readFileSync(join(dir, name), 'utf8')]),
    );
    await build().service.payout(payout(first)); // the answer is lost
    chain.mine();
    lose();
    for (const [name, content] of backup) writeFileSync(join(dir, name), content);
    expect(chain.token(USDT, SELLER)).toBe(12_500_000n);

    const { service } = build();
    await expect(service.payout(payout(first, { feeCapUsd: '0.000001' }))).rejects.toMatchObject(
      behind,
    );
    expect(service.journalBehindChain()).toHaveLength(1); // and the alarm rings
  });

  it.each([
    ['fee cap', { feeCapUsd: '0.000001' }, {}],
    ['daily outflow cap', {}, { maxDailyOutflowUnits: 1n }],
  ])(
    'a first payout with a lost journal: the %s does not answer first',
    async (_n, change, limits) => {
      await build().service.payout(payout());
      chain.mine();
      lose();
      await expect(
        build(undefined, limits).service.payout(payout(undefined, change)),
      ).rejects.toMatchObject(behind);
    },
  );

  it('a deposit refund with a lost journal: the deposit refund cap does not answer first', async () => {
    const refund = (id: string): RefundRequest => ({
      blockchainTransactionId: id,
      depositIndex: 5,
      depositAddress: DEPOSIT.address,
      toBuyerAddress: SELLER,
      amount: '10',
      token: 'USDT',
      refundType: 'EXCESS_REFUND',
      feeCapUsd: '0.50',
    });
    chain.setEth(DEPOSIT.address, ONE_ETH);
    await build().service.refund(refund(GUID));
    chain.mine();
    lose();
    const { service } = build(undefined, { maxDailyDepositRefundUnits: 1n });
    await expect(service.refund(refund(GUID))).rejects.toMatchObject(behind);
  });

  it('with a sound journal the wait is the answer, as before', async () => {
    await build().service.payout(payout());
    chain.mine();
    const other = { blockchainTransactionId: OTHER };
    await expect(
      build().service.payout(payout(undefined, { ...other, feeCapUsd: '0.000001' })),
    ).rejects.toMatchObject({ code: 'FEE_ABOVE_CAP' });
    await expect(
      build(undefined, { maxDailyOutflowUnits: 1n }).service.payout(payout(undefined, other)),
    ).rejects.toMatchObject({ code: 'DAILY_OUTFLOW_LIMIT_EXCEEDED' });
  });
});

describe('signingRecord — what the retry tool reads', () => {
  it('shows the latest signature with its state on chain', async () => {
    const first = await revertedPayout();
    const { service } = build();
    expect(await service.signingRecord(GUID, HOT.address)).toEqual({
      record: {
        generation: 0,
        hashes: [first],
        replaces: null,
        nonceConflict: false,
        mined: { txHash: first, status: 0, final: true },
      },
      sender: {
        address: canonicalAddress(HOT.address),
        journalNext: 1,
        latestNonce: 1,
        pendingNonce: 1,
        missingNonces: 0,
      },
    });

    const second = await service.payout(payout(first));
    expect((await service.signingRecord(GUID, HOT.address)).record).toEqual({
      generation: 1,
      hashes: [second.txHash],
      replaces: first,
      nonceConflict: false,
      mined: null,
    });
  });

  it('a request never signed has no record; the account is complete', async () => {
    await revertedPayout();
    const other = '00000000-0000-0000-0000-000000000009';
    const answer = await build().service.signingRecord(other, HOT.address);
    expect(answer.record).toBeNull();
    expect(answer.sender).toMatchObject({ journalNext: 1, latestNonce: 1, missingNonces: 0 });
  });

  it('counts nonces the journal cannot account for — also behind a newer signature', async () => {
    chain.foreignSend(HOT.address);
    const { service } = build(new Map([[canonicalAddress(HOT.address), 1]]));
    await service.payout(payout());
    chain.mine();
    // The next nonce looks right (2 = 2), yet nonce 0 is unknown.
    expect((await service.signingRecord(GUID, HOT.address)).sender).toMatchObject({
      journalNext: 2,
      latestNonce: 2,
      missingNonces: 1,
    });
    chain.foreignPending(HOT.address);
    expect((await service.signingRecord(GUID, HOT.address)).sender).toMatchObject({
      pendingNonce: 3,
      missingNonces: 2,
    });
  });

  it('a nonce another transaction took is a conflict and is not accounted for', async () => {
    const { service } = build();
    chain.sendFailures.push(new RpcError('fake transport failure', 'transport', 'fake'));
    await service.payout(payout());
    chain.foreignSend(HOT.address);
    await service.keepAll();
    clock += 30_000;
    await service.keepAll();

    const answer = await service.signingRecord(GUID, HOT.address);
    expect(answer.record).toMatchObject({ nonceConflict: true, mined: null });
    expect(answer.sender).toMatchObject({ latestNonce: 1, missingNonces: 1 });
  });

  it('a node that does not answer is an error', async () => {
    const { service } = build();
    chain.down = true;
    await expect(service.signingRecord(GUID, HOT.address)).rejects.toThrow();
  });
});
