import { describe, it, expect, vi } from 'vitest';
import type { Request, Response } from 'express';
import { walletBalancesHandler } from './walletHandlers.js';
import { TronGridClient } from '../tron/TronGridClient.js';
const TEST_USDT_CONTRACT = 'TUSDTContractFixture';
const TEST_USDC_CONTRACT = 'TUSDCContractFixture';
const TEST_CONTRACT_MAP: Record<string, string> = {
  [TEST_USDT_CONTRACT]: 'USDT',
  [TEST_USDC_CONTRACT]: 'USDC',
};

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
  return { body } as unknown as Request;
}

function buildTronClientMock(
  overrides: Partial<{
    getNowSolidBlock: () => Promise<number>;
    getAccountBalances: (address: string) => Promise<{
      address: string;
      trx: string;
      trc20: Record<string, string>;
    }>;
  }> = {},
): TronGridClient {
  return {
    getNowSolidBlock: overrides.getNowSolidBlock ?? vi.fn(async () => 100),
    getAccountBalances:
      overrides.getAccountBalances ??
      vi.fn(async (address: string) => ({
        address,
        trx: '1000000',
        trc20: {
          [TEST_USDT_CONTRACT]: '5000000',
          [TEST_USDC_CONTRACT]: '0',
        },
      })),
  } as unknown as TronGridClient;
}

describe('walletBalancesHandler — T76 reconciliation snapshot', () => {
  it('returns 400 INVALID_BALANCES_REQUEST when addresses missing', async () => {
    const { res, captured } = buildResponse();
    await walletBalancesHandler(buildTronClientMock(), TEST_CONTRACT_MAP)(buildRequest({}), res);
    expect(captured.statusCode).toBe(400);
    expect((captured.body as { error: string }).error).toBe('INVALID_BALANCES_REQUEST');
  });

  it('returns 400 when addresses array is empty', async () => {
    const { res, captured } = buildResponse();
    await walletBalancesHandler(buildTronClientMock(), TEST_CONTRACT_MAP)(
      buildRequest({ addresses: [] }),
      res,
    );
    expect(captured.statusCode).toBe(400);
  });

  it('returns 400 when addresses array exceeds the 100 cap', async () => {
    const { res, captured } = buildResponse();
    const tooMany = Array.from({ length: 101 }, (_, i) => `T${i}`);
    await walletBalancesHandler(buildTronClientMock(), TEST_CONTRACT_MAP)(
      buildRequest({ addresses: tooMany }),
      res,
    );
    expect(captured.statusCode).toBe(400);
  });

  it('returns 400 when an entry is not a non-empty string', async () => {
    const { res, captured } = buildResponse();
    await walletBalancesHandler(buildTronClientMock(), TEST_CONTRACT_MAP)(
      buildRequest({ addresses: ['TValid', 42] }),
      res,
    );
    expect(captured.statusCode).toBe(400);
  });

  it('snapshots block height once for the batch and per-address tokens', async () => {
    const getNowSolidBlock = vi.fn(async () => 80_000_500);
    const getAccountBalances = vi.fn(
      async (
        address: string,
        _tokenContracts?: readonly string[],
      ): Promise<{ address: string; trx: string; trc20: Record<string, string> }> => ({
        address,
        trx: address === 'TDeposit1' ? '500' : '0',
        trc20:
          address === 'TDeposit1'
            ? { [TEST_USDT_CONTRACT]: '100000000', [TEST_USDC_CONTRACT]: '0' }
            : { [TEST_USDT_CONTRACT]: '0', [TEST_USDC_CONTRACT]: '0' },
      }),
    );
    const client = buildTronClientMock({ getNowSolidBlock, getAccountBalances });

    const { res, captured } = buildResponse();
    await walletBalancesHandler(client, TEST_CONTRACT_MAP)(
      buildRequest({ addresses: ['TDeposit1', 'TDeposit2'] }),
      res,
    );

    expect(captured.statusCode).toBe(200);
    expect(getNowSolidBlock).toHaveBeenCalledTimes(1);
    expect(getAccountBalances).toHaveBeenCalledTimes(2);
    // T172k — the client is told which tokens must come back with a value.
    expect(getAccountBalances).toHaveBeenCalledWith('TDeposit1', [
      TEST_USDT_CONTRACT,
      TEST_USDC_CONTRACT,
    ]);

    const body = captured.body as {
      blockNumber: number;
      balances: Array<{ address: string; tokens: Record<string, string> }>;
    };
    expect(body.blockNumber).toBe(80_000_500);
    expect(body.balances).toHaveLength(2);
    expect(body.balances[0]).toEqual({
      address: 'TDeposit1',
      tokens: { TRX: '500', USDT: '100000000', USDC: '0' },
    });
    expect(body.balances[1]).toEqual({
      address: 'TDeposit2',
      tokens: { TRX: '0', USDT: '0', USDC: '0' },
    });
  });

  it('returns 502 BALANCE_SNAPSHOT_FAILED on upstream failure', async () => {
    const client = buildTronClientMock({
      getNowSolidBlock: vi.fn(async () => {
        throw new Error('TronGrid timeout');
      }),
    });
    const { res, captured } = buildResponse();
    await walletBalancesHandler(client, TEST_CONTRACT_MAP)(
      buildRequest({ addresses: ['TX'] }),
      res,
    );
    expect(captured.statusCode).toBe(502);
    expect((captured.body as { error: string }).error).toBe('BALANCE_SNAPSHOT_FAILED');
  });

  it('T172k — a supported token the client did not return fails the snapshot instead of reading 0', async () => {
    const client = buildTronClientMock({
      getAccountBalances: vi.fn(async (address: string) => ({
        address,
        trx: '0',
        trc20: { [TEST_USDT_CONTRACT]: '5' }, // USDC missing
      })),
    });
    const { res, captured } = buildResponse();
    await walletBalancesHandler(client, TEST_CONTRACT_MAP)(
      buildRequest({ addresses: ['TDeposit'] }),
      res,
    );
    expect(captured.statusCode).toBe(502);
    expect((captured.body as { error: string }).error).toBe('BALANCE_SNAPSHOT_FAILED');
  });
});

/**
 * T172k — the endpoint end to end over the real TronGridClient with a fake
 * TronGrid: the S18 deposit (never activated → `data: []`) holding 51.77 USDT.
 */
describe('walletBalancesHandler — T172k unactivated TRON address over a fake TronGrid', () => {
  const S18_DEPOSIT = 'TKqTu5vNAWHZQpHcn6E3fj3ipPJ5CpRYKd';
  const ACTIVATED = 'TWrbG7F38xPMty4jRhgnBxrfAPtS84KmHK';
  const NILE_USDT = 'TXYZopYRdj2D9XRtbG411XZZ3kM5VkAeBf';
  const NILE_ONLY_USDT: Record<string, string> = { [NILE_USDT]: 'USDT' };

  function word(value: bigint): string {
    return value.toString(16).padStart(64, '0');
  }

  function fakeTronGrid(options: {
    balanceOfStatus?: number;
    balanceOfBody?: unknown;
    accountStatus?: number;
  }): { fetchFn: typeof fetch; urls: string[] } {
    const urls: string[] = [];
    const fetchFn: typeof fetch = async (input, init) => {
      const url = typeof input === 'string' ? input : (input as URL).toString();
      urls.push(url);
      const reply = (status: number, body: unknown): globalThis.Response =>
        new globalThis.Response(JSON.stringify(body), {
          status,
          statusText: status === 200 ? 'OK' : 'ERR',
          headers: { 'content-type': 'application/json' },
        });
      if (url.endsWith('/walletsolidity/getnowblock')) {
        return reply(200, { block_header: { raw_data: { number: 66_000_000, timestamp: 1 } } });
      }
      if (url.endsWith(`/v1/accounts/${S18_DEPOSIT}`)) {
        return reply(options.accountStatus ?? 200, { data: [], success: true, meta: {} });
      }
      if (url.endsWith(`/v1/accounts/${ACTIVATED}`)) {
        return reply(200, {
          success: true,
          data: [{ balance: 143_101_300, trc20: [{ [NILE_USDT]: '889830000' }] }],
        });
      }
      if (url.endsWith('/wallet/triggerconstantcontract')) {
        const body = JSON.parse(String(init?.body)) as { owner_address: string };
        if (body.owner_address !== S18_DEPOSIT) throw new Error('unexpected balanceOf owner');
        return reply(
          options.balanceOfStatus ?? 200,
          options.balanceOfBody ?? {
            result: { result: true },
            constant_result: [word(51_770_000n)],
            transaction: { ret: [{}] },
          },
        );
      }
      throw new Error(`unexpected url ${url}`);
    };
    return { fetchFn, urls };
  }

  async function callEndpoint(
    fetchFn: typeof fetch,
    addresses: string[],
  ): Promise<{ statusCode: number; body: unknown }> {
    const client = new TronGridClient('https://full', 'https://solid', '', fetchFn, {
      maxRetries: 1,
      sleepFn: async () => {},
    });
    const { res, captured } = buildResponse();
    await walletBalancesHandler(client, NILE_ONLY_USDT)(buildRequest({ addresses }), res);
    return captured;
  }

  it('returns 51770000 USDT for the unactivated S18 deposit (was 0 before T172k)', async () => {
    const { fetchFn } = fakeTronGrid({});
    const captured = await callEndpoint(fetchFn, [S18_DEPOSIT]);
    expect(captured.statusCode).toBe(200);
    expect(captured.body).toEqual({
      blockNumber: 66_000_000,
      balances: [{ address: S18_DEPOSIT, tokens: { TRX: '0', USDT: '51770000' } }],
    });
  });

  it('an activated address next to it is read from its account list, no contract call', async () => {
    const { fetchFn, urls } = fakeTronGrid({});
    const captured = await callEndpoint(fetchFn, [ACTIVATED, S18_DEPOSIT]);
    expect(captured.statusCode).toBe(200);
    expect((captured.body as { balances: unknown[] }).balances).toEqual([
      { address: ACTIVATED, tokens: { TRX: '143101300', USDT: '889830000' } },
      { address: S18_DEPOSIT, tokens: { TRX: '0', USDT: '51770000' } },
    ]);
    // getnowblock + 2 account reads + 1 balanceOf (only the unactivated one).
    expect(urls.filter((u) => u.endsWith('/wallet/triggerconstantcontract'))).toHaveLength(1);
    expect(urls).toHaveLength(4);
  });

  it('a 429 on the balanceOf read is a 502, not a zero balance', async () => {
    const { fetchFn } = fakeTronGrid({ balanceOfStatus: 429, balanceOfBody: {} });
    const captured = await callEndpoint(fetchFn, [S18_DEPOSIT]);
    expect(captured.statusCode).toBe(502);
    expect((captured.body as { error: string }).error).toBe('BALANCE_SNAPSHOT_FAILED');
  });

  it('a refused balanceOf call is a 502, not a zero balance', async () => {
    const { fetchFn } = fakeTronGrid({
      balanceOfBody: { result: { code: 'CONTRACT_VALIDATE_ERROR', message: 'nope' } },
    });
    const captured = await callEndpoint(fetchFn, [S18_DEPOSIT]);
    expect(captured.statusCode).toBe(502);
  });

  it('a 5xx on the account read is a 502', async () => {
    const { fetchFn } = fakeTronGrid({ accountStatus: 503 });
    const captured = await callEndpoint(fetchFn, [S18_DEPOSIT]);
    expect(captured.statusCode).toBe(502);
  });
});
