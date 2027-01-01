import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { describe, it, expect, vi } from 'vitest';
import type { Request, Response } from 'express';
import { payoutHandler, refundHandler, sweepHandler } from './transferHandlers.js';
import type { TransferService } from '../transfer/TransferService.js';
import type { RefundService } from '../transfer/RefundService.js';
import { SidecarError, TransferDeferredError } from '../errors/SidecarError.js';

interface MockResponse {
  statusCode: number;
  body: unknown;
}

function buildResponse(): { res: Response; captured: MockResponse } {
  const captured: MockResponse = { statusCode: 0, body: undefined };
  const res = {
    status(code: number) {
      captured.statusCode = code;
      return this;
    },
    json(body: unknown) {
      captured.body = body;
      return this;
    },
  } as unknown as Response;
  return { res, captured };
}

function buildRequest(body: unknown): Request {
  return { body, correlationId: 'corr-1' } as unknown as Request;
}

/**
 * T160c kapanış (S4-1, ⚠ PARA) — the TRON deposit-send answer contract.
 *
 * `platformSpendSun` is the SUN a sweep / refund cost the hot wallet; the
 * backend books it as the platform's chain expense (AD38). The backend half
 * (`BlockchainSidecarTransferResponseContractTests`) reads these same files
 * through `HttpBlockchainTransferClient`; this block proves the handler emits
 * exactly them. If either side drops or renames the field the row silently
 * turns "not measured" — the pair of tests is what breaks instead.
 */
const CONTRACT_DIR = resolve(__dirname, '../../contracts');

function loadExample(folder: string): Record<string, unknown> {
  return JSON.parse(readFileSync(resolve(CONTRACT_DIR, folder, 'response.json'), 'utf8')) as Record<
    string,
    unknown
  >;
}

const DEPOSIT_BODY = {
  blockchainTransactionId: 'bt-1',
  depositIndex: 7,
  depositAddress: 'TDeposit',
  amount: '10.000000',
  token: 'USDT',
};

describe('TRON deposit-send answers — the backend response contract', () => {
  it.each(['transfer-sweep', 'transfer-refund'])(
    '%s example carries platformSpendSun as a non-negative JSON integer apart from the other SUN fields',
    (folder) => {
      const example = loadExample(folder);

      expect(Number.isSafeInteger(example.platformSpendSun)).toBe(true);
      expect(example.platformSpendSun as number).toBeGreaterThan(0);
      // A value equal to another field would let a handler that copies the
      // wrong one pass.
      expect(example.platformSpendSun).not.toBe(example.fallbackAmountSun);
      expect(example.platformSpendSun).not.toBe(example.delegationAmountSun);
    },
  );

  it('the sweep handler answers exactly contracts/transfer-sweep/response.json', async () => {
    const example = loadExample('transfer-sweep');
    const sweep = vi.fn(async () => ({ ...example }));
    const handler = sweepHandler({ sweep } as unknown as TransferService);
    const { res, captured } = buildResponse();

    await handler(buildRequest({ ...DEPOSIT_BODY, toHotWalletAddress: 'THot' }), res);

    expect(captured.statusCode).toBe(200);
    expect(captured.body).toEqual(example);
    expect(sweep).toHaveBeenCalledOnce();
  });

  it('the refund handler answers exactly contracts/transfer-refund/response.json', async () => {
    const example = loadExample('transfer-refund');
    const refund = vi.fn(async () => ({ ...example }));
    const handler = refundHandler({ refund } as unknown as RefundService);
    const { res, captured } = buildResponse();

    await handler(buildRequest({ ...DEPOSIT_BODY, toBuyerAddress: 'TBuyer' }), res);

    expect(captured.statusCode).toBe(200);
    expect(captured.body).toEqual(example);
    expect(refund).toHaveBeenCalledOnce();
  });
});

/**
 * T179 (⚠ PARA) — the payout body names the hot wallet the backend recorded as
 * the row's sender. `RetryEvidenceContractTests` asserts the backend sends
 * exactly contracts/transfer-payout/request.json.
 */
describe('T179 — the payout request names its sender', () => {
  const example = JSON.parse(
    readFileSync(resolve(CONTRACT_DIR, 'transfer-payout/request.json'), 'utf8'),
  ) as Record<string, unknown>;

  async function post(
    body: unknown,
    payout: () => Promise<unknown> = async () => ({ txHash: 'a' }),
  ) {
    const service = vi.fn(payout);
    const { res, captured } = buildResponse();
    await payoutHandler({ payout: service } as unknown as TransferService)(buildRequest(body), res);
    return { service, captured };
  }

  it('passes it to the service, and nothing when the backend sends none', async () => {
    const { service } = await post(example);
    expect(service).toHaveBeenCalledWith(
      expect.objectContaining({ expectedFromAddress: example.expectedFromAddress }),
    );
    const older = { ...example };
    delete older.expectedFromAddress;
    const without = await post(older);
    expect(without.captured.statusCode).toBe(200);
    expect(without.service).toHaveBeenCalledWith(
      expect.not.objectContaining({ expectedFromAddress: expect.anything() }),
    );
  });

  it('T220 — signs a refund after the sweep on the same path and names what it is', async () => {
    const refund = JSON.parse(
      readFileSync(resolve(CONTRACT_DIR, 'transfer-payout/hot-wallet-refund.request.json'), 'utf8'),
    ) as Record<string, unknown>;
    const { service, captured } = await post(refund);
    expect(captured.statusCode).toBe(200);
    expect(service).toHaveBeenCalledWith(
      expect.objectContaining({
        toAddress: refund.toAddress,
        amount: '50.5',
        expectedFromAddress: refund.expectedFromAddress,
        transferType: 'BUYER_REFUND',
      }),
    );
    const payout = await post({ ...example, transferType: 'SOMETHING_ELSE' });
    expect(payout.captured.statusCode).toBe(200);
    expect(payout.service).toHaveBeenCalledWith(
      expect.not.objectContaining({ transferType: expect.anything() }),
    );
  });

  it.each(['', null, 7])('refuses %j as a sender', async (bad) => {
    const { service, captured } = await post({ ...example, expectedFromAddress: bad });
    expect(captured.statusCode).toBe(400);
    expect(service).not.toHaveBeenCalled();
  });

  it('answers another hot wallet with "wait": nothing was signed', async () => {
    const { captured } = await post(example, async () => {
      throw new TransferDeferredError('another wallet', 'HOT_WALLET_MISMATCH');
    });
    expect(captured.statusCode).toBe(503);
    expect(captured.body).toMatchObject({ error: 'HOT_WALLET_MISMATCH', deferred: true });
  });
});

/**
 * T172b — the deposit refund cap's "wait" answer. The backend half
 * (`DepositRefundLimitDeferredContractTests`) replays this same file through
 * `HttpBlockchainTransferClient` and expects `Deferred`: the row stays PENDING,
 * no retry spent, never FAILED.
 */
describe('T172b — a refund refused by the deposit refund cap waits', () => {
  function loadDeferred(): Record<string, unknown> {
    return JSON.parse(
      readFileSync(resolve(CONTRACT_DIR, 'transfer-refund', 'deferred.response.json'), 'utf8'),
    ) as Record<string, unknown>;
  }

  it('answers 503 with exactly contracts/transfer-refund/deferred.response.json', async () => {
    const example = loadDeferred();
    const refund = vi.fn(async () => {
      throw new TransferDeferredError(example.message as string, example.error as string);
    });
    const handler = refundHandler({ refund } as unknown as RefundService);
    const { res, captured } = buildResponse();

    await handler(buildRequest({ ...DEPOSIT_BODY, toBuyerAddress: 'TBuyer' }), res);

    expect(captured.statusCode).toBe(503);
    expect(captured.body).toEqual(example);
  });

  it('a plain retryable error is NOT a wait (no deferred flag) — only the deferred type is', async () => {
    const refund = vi.fn(async () => {
      throw new SidecarError('boom', 'TRANSFER_BROADCAST_FAILED', true);
    });
    const handler = refundHandler({ refund } as unknown as RefundService);
    const { res, captured } = buildResponse();

    await handler(buildRequest({ ...DEPOSIT_BODY, toBuyerAddress: 'TBuyer' }), res);

    expect(captured.statusCode).toBe(502);
    expect(captured.body).not.toHaveProperty('deferred');
  });
});
