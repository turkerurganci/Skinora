import { describe, it, expect, beforeEach } from 'vitest';
import TronWeb from 'tronweb';
import {
  TronGridClient,
  TronGridHttpError,
  TronGridRateLimitError,
  TronGridUnexpectedResponseError,
  configureTronApiKeys,
  extractTransferLogEntries,
} from './TronGridClient.js';
import { tronApiErrorsTotal } from '../metrics.js';

/** Skip real backoff timers in tests. */
const noSleep = async (): Promise<void> => {};

interface FetchInvocation {
  url: string;
  init?: RequestInit;
}

function apiKeyOf(call: FetchInvocation): string | undefined {
  return (call.init?.headers as Record<string, string> | undefined)?.['TRON-PRO-API-KEY'];
}

function buildFetchMock(scripted: Array<{ status: number; body: unknown; statusText?: string }>): {
  mock: typeof fetch;
  calls: FetchInvocation[];
} {
  const calls: FetchInvocation[] = [];
  let index = 0;
  const mock: typeof fetch = async (input, init) => {
    const url = typeof input === 'string' ? input : (input as URL).toString();
    calls.push({ url, init });
    const step = scripted[Math.min(index, scripted.length - 1)];
    index += 1;
    return new Response(JSON.stringify(step.body), {
      status: step.status,
      statusText: step.statusText ?? 'OK',
      headers: { 'content-type': 'application/json' },
    });
  };
  return { mock, calls };
}

describe('TronGridClient.listTrc20()', () => {
  let client: TronGridClient;
  let fetchMock: ReturnType<typeof buildFetchMock>;

  beforeEach(() => {
    fetchMock = buildFetchMock([
      {
        status: 200,
        body: {
          data: [
            {
              transaction_id: 'tx-1',
              token_info: { address: 'TUSDT', decimals: 6, symbol: 'USDT' },
              block_timestamp: 1_778_000_000_000,
              from: 'TFrom',
              to: 'TDeposit',
              type: 'Transfer',
              value: '100000000',
            },
          ],
          meta: { fingerprint: 'fp-1' },
        },
      },
    ]);
    client = new TronGridClient(
      'https://full.example',
      'https://solid.example',
      'apikey-fixture',
      fetchMock.mock,
    );
  });

  it('builds the phase 1 URL with contract_address filter and fingerprint', async () => {
    await client.listTrc20({
      address: 'TDeposit',
      contractAddress: 'TUSDT',
      fingerprint: 'cursor-A',
      limit: 20,
    });
    expect(fetchMock.calls).toHaveLength(1);
    const url = fetchMock.calls[0].url;
    expect(url).toContain('https://full.example/v1/accounts/TDeposit/transactions/trc20?');
    expect(url).toContain('only_confirmed=true');
    expect(url).toContain('limit=20');
    expect(url).toContain('contract_address=TUSDT');
    expect(url).toContain('fingerprint=cursor-A');
  });

  it('builds the phase 2 URL without contract_address', async () => {
    await client.listTrc20({ address: 'TDeposit', limit: 20 });
    const url = fetchMock.calls[0].url;
    expect(url).not.toContain('contract_address');
  });

  it('asks for oldest first with min_timestamp when order is asc — the forward scan query', async () => {
    await client.listTrc20({ address: 'TDeposit', minTimestamp: 1_790_111_046_000, order: 'asc' });
    const url = new URL(fetchMock.calls[0].url);
    expect(url.searchParams.get('order_by')).toBe('block_timestamp,asc');
    expect(url.searchParams.get('min_timestamp')).toBe('1790111046000');
  });

  it('leaves order_by out when no order is given — TronGrid default, newest first', async () => {
    await client.listTrc20({ address: 'TDeposit' });
    expect(fetchMock.calls[0].url).not.toContain('order_by');
  });

  it('returns records and meta.fingerprint', async () => {
    const result = await client.listTrc20({ address: 'TDeposit', contractAddress: 'TUSDT' });
    expect(result.records).toHaveLength(1);
    expect(result.records[0].transaction_id).toBe('tx-1');
    expect(result.fingerprint).toBe('fp-1');
  });

  it('attaches the TRON-PRO-API-KEY header when configured', async () => {
    await client.listTrc20({ address: 'TDeposit' });
    const headers = (fetchMock.calls[0].init?.headers ?? {}) as Record<string, string>;
    expect(headers['TRON-PRO-API-KEY']).toBe('apikey-fixture');
  });

  it('omits the api key header when not configured', async () => {
    const noKeyMock = buildFetchMock([{ status: 200, body: { data: [], meta: {} } }]);
    const noKeyClient = new TronGridClient(
      'https://full.example',
      'https://solid.example',
      '',
      noKeyMock.mock,
    );
    await noKeyClient.listTrc20({ address: 'TDeposit' });
    const headers = (noKeyMock.calls[0].init?.headers ?? {}) as Record<string, string>;
    expect(headers['TRON-PRO-API-KEY']).toBeUndefined();
  });
});

describe('TronGridClient.getNowSolidBlock()', () => {
  it('returns the block_header.raw_data.number from walletsolidity/getnowblock', async () => {
    const { mock, calls } = buildFetchMock([
      {
        status: 200,
        body: { block_header: { raw_data: { number: 82_000_000 } } },
      },
    ]);
    const client = new TronGridClient('https://full', 'https://solid', '', mock);
    const block = await client.getNowSolidBlock();
    expect(block).toBe(82_000_000);
    expect(calls[0].url).toBe('https://solid/walletsolidity/getnowblock');
    expect(calls[0].init?.method).toBe('POST');
  });

  it('throws when the response is malformed', async () => {
    const { mock } = buildFetchMock([{ status: 200, body: { not: 'expected' } }]);
    const client = new TronGridClient('https://full', 'https://solid', '', mock);
    await expect(client.getNowSolidBlock()).rejects.toThrow(/no block number/);
  });

  it('T170 — getNowSolidBlockHeader also returns the block timestamp (ms)', async () => {
    const { mock } = buildFetchMock([
      {
        status: 200,
        body: { block_header: { raw_data: { number: 82_000_001, timestamp: 1_760_000_000_000 } } },
      },
    ]);
    const client = new TronGridClient('https://full', 'https://solid', '', mock);
    expect(await client.getNowSolidBlockHeader()).toEqual({
      number: 82_000_001,
      timestampMs: 1_760_000_000_000,
    });
  });

  it('T170 — a request that gets no answer counts as error_type="network" (tron-api-errors-high)', async () => {
    const before =
      (await tronApiErrorsTotal.get()).values.find(
        (v) =>
          v.labels.endpoint === 'walletsolidity.getnowblock' && v.labels.error_type === 'network',
      )?.value ?? 0;
    const failing = (async () => {
      throw new TypeError('fetch failed');
    }) as unknown as typeof fetch;
    const client = new TronGridClient('https://full', 'https://solid', '', failing);

    await expect(client.getNowSolidBlock()).rejects.toThrow(/fetch failed/);

    const after = (await tronApiErrorsTotal.get()).values.find(
      (v) =>
        v.labels.endpoint === 'walletsolidity.getnowblock' && v.labels.error_type === 'network',
    )?.value;
    expect(after).toBe(before + 1);
  });
});

describe('TronGridClient.getTransactionInfoById()', () => {
  it('returns blockNumber and receipt result on success', async () => {
    const { mock } = buildFetchMock([
      {
        status: 200,
        body: {
          id: 'tx-info-1',
          blockNumber: 1_500_000,
          receipt: { result: 'SUCCESS' },
        },
      },
    ]);
    const client = new TronGridClient('https://full', 'https://solid', '', mock);
    const info = await client.getTransactionInfoById('tx-info-1');
    expect(info).toEqual({ blockNumber: 1_500_000, contractRet: 'SUCCESS' });
  });

  it('returns null when the solidity node has no record (empty body)', async () => {
    const { mock } = buildFetchMock([{ status: 200, body: {} }]);
    const client = new TronGridClient('https://full', 'https://solid', '', mock);
    expect(await client.getTransactionInfoById('tx-missing')).toBeNull();
  });

  it('returns undefined blockNumber when tx is still pending on solid', async () => {
    const { mock } = buildFetchMock([{ status: 200, body: { id: 'tx-pending' } }]);
    const client = new TronGridClient('https://full', 'https://solid', '', mock);
    const info = await client.getTransactionInfoById('tx-pending');
    expect(info?.blockNumber).toBeUndefined();
  });
});

describe('TronGridClient error paths', () => {
  it('raises TronGridRateLimitError when every key stays 429 after the retry budget', async () => {
    const { mock } = buildFetchMock([
      { status: 429, body: { error: 'rate' }, statusText: 'Too Many Requests' },
    ]);
    const client = new TronGridClient('https://full', 'https://solid', '', mock, {
      maxRetries: 2,
      sleepFn: noSleep,
    });
    const error = await client.listTrc20({ address: 'TDeposit' }).catch((e: unknown) => e);
    expect(error).toBeInstanceOf(TronGridRateLimitError);
    // TronGridRateLimitError extends TronGridHttpError so legacy checks still match.
    expect(error).toBeInstanceOf(TronGridHttpError);
  });

  it('raises a non-retryable TronGridHttpError immediately on 4xx (not 429/403)', async () => {
    const { mock, calls } = buildFetchMock([{ status: 400, body: {}, statusText: 'Bad Request' }]);
    const client = new TronGridClient('https://full', 'https://solid', '', mock, {
      sleepFn: noSleep,
    });
    const error = await client.listTrc20({ address: 'TDeposit' }).catch((e: unknown) => e);
    expect(error).toBeInstanceOf(TronGridHttpError);
    expect(error).not.toBeInstanceOf(TronGridRateLimitError);
    expect(calls).toHaveLength(1); // no retry on a non-retryable 4xx
  });
});

describe('TronGridClient resilience — 429/secondary-key failover + retry (WP10, 08 §3.5/§3.6)', () => {
  it('fails over to the secondary key immediately on a 429 (separate pool)', async () => {
    const { mock, calls } = buildFetchMock([
      { status: 429, body: { error: 'rate' }, statusText: 'Too Many Requests' },
      { status: 200, body: { data: [], meta: { fingerprint: null } } },
    ]);
    const client = new TronGridClient('https://full', 'https://solid', 'primary-key', mock, {
      apiKeySecondary: 'secondary-key',
      sleepFn: noSleep,
    });
    const result = await client.listTrc20({ address: 'TDeposit' });
    expect(result.records).toEqual([]);
    expect(calls).toHaveLength(2);
    expect(apiKeyOf(calls[0])).toBe('primary-key'); // first try, throttled
    expect(apiKeyOf(calls[1])).toBe('secondary-key'); // immediate failover
  });

  it('retries a 5xx on the same key with bounded backoff', async () => {
    const { mock, calls } = buildFetchMock([
      { status: 503, body: {}, statusText: 'Unavailable' },
      { status: 200, body: { block_header: { raw_data: { number: 1000 } } } },
    ]);
    const client = new TronGridClient('https://full', 'https://solid', 'only-key', mock, {
      maxRetries: 2,
      sleepFn: noSleep,
    });
    const block = await client.getNowSolidBlock();
    expect(block).toBe(1000);
    expect(calls).toHaveLength(2);
    expect(apiKeyOf(calls[0])).toBe('only-key'); // 5xx does NOT rotate keys
    expect(apiKeyOf(calls[1])).toBe('only-key');
  });

  it('gives up with TronGridRateLimitError once both keys are throttled past the budget', async () => {
    const { mock } = buildFetchMock([{ status: 429, body: {}, statusText: 'Too Many Requests' }]);
    const client = new TronGridClient('https://full', 'https://solid', 'k1', mock, {
      apiKeySecondary: 'k2',
      maxRetries: 1,
      sleepFn: noSleep,
    });
    await expect(client.getNowSolidBlock()).rejects.toBeInstanceOf(TronGridRateLimitError);
  });
});

describe('TronGridClient default keys (T171b — Docker secret files, configureTronApiKeys)', () => {
  it('a client built without keys uses the keys the entry point handed over', async () => {
    configureTronApiKeys('file-primary', 'file-secondary');
    try {
      const { mock, calls } = buildFetchMock([
        { status: 429, body: {}, statusText: 'Too Many Requests' },
        { status: 200, body: { block_header: { raw_data: { number: 7 } } } },
      ]);
      const client = new TronGridClient('https://full', 'https://solid', undefined, mock, {
        sleepFn: noSleep,
      });
      expect(await client.getNowSolidBlock()).toBe(7);
      expect(apiKeyOf(calls[0])).toBe('file-primary');
      expect(apiKeyOf(calls[1])).toBe('file-secondary');
    } finally {
      configureTronApiKeys('', '');
    }
  });

  it('is keyless until the entry point hands the keys over', async () => {
    const { mock, calls } = buildFetchMock([
      { status: 200, body: { block_header: { raw_data: { number: 8 } } } },
    ]);
    const client = new TronGridClient('https://full', 'https://solid', undefined, mock);
    expect(await client.getNowSolidBlock()).toBe(8);
    expect(apiKeyOf(calls[0])).toBeUndefined();
  });
});

describe('extractTransferLogEntries — on-chain event index resolution (WP10, 08 §3.4)', () => {
  const CONTRACT = 'TR7NHqjeKQxGTCi8q8ZY4pL8otSzgjLj6t';
  const DEPOSIT = 'TJRyWwFs9wTFGZg3JbrVriFbNfCug5tDeC';
  const OTHER = 'TNPeeaaFB7K9cmo4uQpcU32zGK8G1NYqeL';
  const TRANSFER_TOPIC = 'ddf252ad1be2c89b69c2b068fc378daa952ba7f163c4a11628f55a4df523b3ef';

  function toTopicAddress(base58: string): string {
    return '0'.repeat(24) + TronWeb.address.toHex(base58).slice(2).toLowerCase();
  }

  function transferLog(contract: string, to: string, value: bigint) {
    return {
      address: TronWeb.address.toHex(contract),
      topics: [TRANSFER_TOPIC, toTopicAddress(OTHER), toTopicAddress(to)],
      data: value.toString(16).padStart(64, '0'),
    };
  }

  it('resolves index 0 + decoded value for a single matching transfer', () => {
    const entries = extractTransferLogEntries(
      [transferLog(CONTRACT, DEPOSIT, 100_500_000n)],
      CONTRACT,
      DEPOSIT,
    );
    expect(entries).toEqual([{ index: 0, value: '100500000' }]);
  });

  it('assigns the real log-array position when other events precede the transfer', () => {
    const entries = extractTransferLogEntries(
      [
        // index 0: an Approval (different topic) — ignored
        { address: TronWeb.address.toHex(CONTRACT), topics: ['deadbeef'], data: '00' },
        // index 1: a transfer to a different address — ignored
        transferLog(CONTRACT, OTHER, 5n),
        // index 2: our transfer
        transferLog(CONTRACT, DEPOSIT, 42n),
      ],
      CONTRACT,
      DEPOSIT,
    );
    expect(entries).toEqual([{ index: 2, value: '42' }]);
  });

  it('returns every matching transfer for a multi-transfer transaction', () => {
    const entries = extractTransferLogEntries(
      [transferLog(CONTRACT, DEPOSIT, 10n), transferLog(CONTRACT, DEPOSIT, 20n)],
      CONTRACT,
      DEPOSIT,
    );
    expect(entries).toEqual([
      { index: 0, value: '10' },
      { index: 1, value: '20' },
    ]);
  });

  it('ignores transfers from a different contract', () => {
    const entries = extractTransferLogEntries(
      [transferLog(OTHER, DEPOSIT, 99n)],
      CONTRACT,
      DEPOSIT,
    );
    expect(entries).toEqual([]);
  });
});

describe('TronGridClient.resolveTransferEventIndices()', () => {
  const CONTRACT = 'TR7NHqjeKQxGTCi8q8ZY4pL8otSzgjLj6t';
  const DEPOSIT = 'TJRyWwFs9wTFGZg3JbrVriFbNfCug5tDeC';
  const TRANSFER_TOPIC = 'ddf252ad1be2c89b69c2b068fc378daa952ba7f163c4a11628f55a4df523b3ef';

  it('fetches gettransactioninfobyid logs and returns matching entries', async () => {
    const log = {
      address: TronWeb.address.toHex(CONTRACT),
      topics: [
        TRANSFER_TOPIC,
        '0'.repeat(64),
        '0'.repeat(24) + TronWeb.address.toHex(DEPOSIT).slice(2).toLowerCase(),
      ],
      data: 123n.toString(16).padStart(64, '0'),
    };
    const { mock, calls } = buildFetchMock([{ status: 200, body: { id: 'tx-1', log: [log] } }]);
    const client = new TronGridClient('https://full', 'https://solid', '', mock, {
      sleepFn: noSleep,
    });
    const entries = await client.resolveTransferEventIndices('tx-1', CONTRACT, DEPOSIT);
    expect(entries).toEqual([{ index: 0, value: '123' }]);
    expect(calls[0].url).toBe('https://solid/walletsolidity/gettransactioninfobyid');
  });

  it('throws when the lookup fails — an index-0 guess would be reported twice once the real index resolves', async () => {
    const { mock } = buildFetchMock([{ status: 500, body: {}, statusText: 'Server Error' }]);
    const client = new TronGridClient('https://full', 'https://solid', '', mock, {
      maxRetries: 0,
      sleepFn: noSleep,
    });
    await expect(client.resolveTransferEventIndices('tx-x', CONTRACT, DEPOSIT)).rejects.toThrow(
      TronGridHttpError,
    );
  });

  it('returns null when the solidity node does not know the transaction yet — its answer is {}', async () => {
    const { mock } = buildFetchMock([{ status: 200, body: {} }]);
    const client = new TronGridClient('https://full', 'https://solid', '', mock, {
      sleepFn: noSleep,
    });
    const entries = await client.resolveTransferEventIndices('tx-x', CONTRACT, DEPOSIT);
    expect(entries).toBeNull();
  });

  it('returns [] — final — when the node knows the transaction but no log matches', async () => {
    const { mock } = buildFetchMock([{ status: 200, body: { id: 'tx-x' } }]);
    const client = new TronGridClient('https://full', 'https://solid', '', mock, {
      sleepFn: noSleep,
    });
    const entries = await client.resolveTransferEventIndices('tx-x', CONTRACT, DEPOSIT);
    expect(entries).toEqual([]);
  });
});

/**
 * Fetch mock routed by endpoint: `/v1/accounts/` answers the account read,
 * `/wallet/triggerconstantcontract` answers balanceOf per contract (from the
 * request body). Records every call so tests can count TronGrid requests.
 */
function buildBalanceFetchMock(options: {
  account: { status: number; body: unknown };
  balanceOf?: Record<string, { status: number; body: unknown }>;
}): { mock: typeof fetch; calls: FetchInvocation[] } {
  const calls: FetchInvocation[] = [];
  const mock: typeof fetch = async (input, init) => {
    const url = typeof input === 'string' ? input : (input as URL).toString();
    calls.push({ url, init });
    let step: { status: number; body: unknown };
    if (url.includes('/v1/accounts/')) {
      step = options.account;
    } else if (url.endsWith('/wallet/triggerconstantcontract')) {
      const body = JSON.parse(String(init?.body ?? '{}')) as { contract_address?: string };
      const scripted = options.balanceOf?.[body.contract_address ?? ''];
      if (!scripted) throw new Error(`unexpected balanceOf for ${body.contract_address}`);
      step = scripted;
    } else {
      throw new Error(`unexpected url ${url}`);
    }
    return new Response(JSON.stringify(step.body), {
      status: step.status,
      statusText: step.status === 200 ? 'OK' : 'ERR',
      headers: { 'content-type': 'application/json' },
    });
  };
  return { mock, calls };
}

/** The S18 deposit and Nile USDT measured on 2026-12-13 (T172k). */
const S18_DEPOSIT = 'TKqTu5vNAWHZQpHcn6E3fj3ipPJ5CpRYKd';
const NILE_USDT = 'TXYZopYRdj2D9XRtbG411XZZ3kM5VkAeBf';
const USDC_CONTRACT = 'TEkxiTehnzSmSe2XqrBj4w32RUN966rdz8';

/** A `triggerconstantcontract` answer for balanceOf = <value> (Nile's real shape). */
function balanceOfAnswer(value: bigint): { status: number; body: unknown } {
  return {
    status: 200,
    body: {
      result: { result: true },
      energy_used: 935,
      constant_result: [value.toString(16).padStart(64, '0')],
      transaction: { ret: [{}] },
    },
  };
}

const UNACTIVATED = { status: 200, body: { data: [], success: true, meta: { page_size: 1 } } };

const BALANCE_OF_ENDPOINT = 'wallet.triggerconstantcontract.balanceof';

/** Current value of skinora_blockchain_tron_api_errors_total{endpoint,error_type} (0 when unset). */
async function apiErrorCount(endpoint: string, errorType: string): Promise<number> {
  return (
    (await tronApiErrorsTotal.get()).values.find(
      (v) => v.labels.endpoint === endpoint && v.labels.error_type === errorType,
    )?.value ?? 0
  );
}

describe('TronGridClient.getAccountBalances() — T76 reconciliation', () => {
  it('returns trx balance and trc20 contract→raw map from /v1/accounts/{addr}', async () => {
    const { mock, calls } = buildFetchMock([
      {
        status: 200,
        body: {
          success: true,
          data: [
            {
              address: 'TDeposit',
              balance: 123_456_789,
              trc20: [{ TUSDT: '100500000' }, { TUSDC: '50000000' }],
            },
          ],
        },
      },
    ]);
    const client = new TronGridClient('https://full', 'https://solid', '', mock);
    const snapshot = await client.getAccountBalances('TDeposit', ['TUSDT', 'TUSDC']);
    expect(snapshot.address).toBe('TDeposit');
    expect(snapshot.trx).toBe('123456789');
    expect(snapshot.trc20).toEqual({ TUSDT: '100500000', TUSDC: '50000000' });
    expect(calls).toHaveLength(1); // both tokens listed → no contract read
    expect(calls[0].url).toBe('https://full/v1/accounts/TDeposit');
    expect(calls[0].init?.method).toBe('GET');
  });

  it('with no token asked for, data: [] is TRX 0 and nothing else', async () => {
    const { mock, calls } = buildFetchMock([UNACTIVATED]);
    const client = new TronGridClient('https://full', 'https://solid', '', mock);
    const snapshot = await client.getAccountBalances('TUntouched');
    expect(snapshot.trx).toBe('0');
    expect(snapshot.trc20).toEqual({});
    expect(calls).toHaveLength(1);
  });

  it('coerces string balance fields into a stable string representation', async () => {
    const { mock } = buildFetchMock([
      { status: 200, body: { success: true, data: [{ balance: '99', trc20: [] }] } },
    ]);
    const client = new TronGridClient('https://full', 'https://solid', '', mock);
    const snapshot = await client.getAccountBalances('TDeposit');
    expect(snapshot.trx).toBe('99');
  });

  it('reads an omitted TRX balance (TronGrid leaves it out at 0) as 0', async () => {
    const { mock } = buildFetchMock([
      { status: 200, body: { success: true, data: [{ trc20: [{ TUSDT: '7' }] }] } },
    ]);
    const client = new TronGridClient('https://full', 'https://solid', '', mock);
    const snapshot = await client.getAccountBalances('TDeposit', ['TUSDT']);
    expect(snapshot.trx).toBe('0');
    expect(snapshot.trc20).toEqual({ TUSDT: '7' });
  });

  it('ignores malformed trc20 entries of tokens nobody asked for', async () => {
    const { mock } = buildFetchMock([
      {
        status: 200,
        body: {
          success: true,
          data: [
            {
              balance: 0,
              // Mix of valid and malformed: only the well-formed entries
              // survive; none of the malformed ones is a requested token.
              trc20: [{ TUSDT: '100' }, null, { TNULL: null }, 'junk', { TNEG: '-5' }],
            },
          ],
        },
      },
    ]);
    const client = new TronGridClient('https://full', 'https://solid', '', mock);
    const snapshot = await client.getAccountBalances('TDeposit', ['TUSDT']);
    expect(snapshot.trc20).toEqual({ TUSDT: '100' });
  });

  it('raises TronGridHttpError on upstream 5xx after the retry budget', async () => {
    const { mock } = buildFetchMock([{ status: 503, body: {}, statusText: 'Unavailable' }]);
    const client = new TronGridClient('https://full', 'https://solid', '', mock, {
      maxRetries: 1,
      sleepFn: noSleep,
    });
    await expect(client.getAccountBalances('TDeposit')).rejects.toBeInstanceOf(TronGridHttpError);
  });
});

describe('TronGridClient.getAccountBalances() — T172k unactivated address and error ≠ zero', () => {
  it('reads every requested token from its contract when TronGrid answers data: [] (S18: 51.77 USDT)', async () => {
    const { mock, calls } = buildBalanceFetchMock({
      account: UNACTIVATED,
      balanceOf: {
        [NILE_USDT]: balanceOfAnswer(51_770_000n),
        [USDC_CONTRACT]: balanceOfAnswer(0n),
      },
    });
    const client = new TronGridClient('https://full', 'https://solid', '', mock);

    const snapshot = await client.getAccountBalances(S18_DEPOSIT, [NILE_USDT, USDC_CONTRACT]);

    expect(snapshot).toEqual({
      address: S18_DEPOSIT,
      trx: '0',
      trc20: { [NILE_USDT]: '51770000', [USDC_CONTRACT]: '0' },
    });
    expect(calls).toHaveLength(3); // account + one balanceOf per token
  });

  it('sends the read-only balanceOf call Nile answered on 2026-12-13 (owner = the queried address)', async () => {
    const { mock, calls } = buildBalanceFetchMock({
      account: UNACTIVATED,
      balanceOf: { [NILE_USDT]: balanceOfAnswer(51_770_000n) },
    });
    const client = new TronGridClient('https://full', 'https://solid', '', mock);

    await client.getAccountBalances(S18_DEPOSIT, [NILE_USDT]);

    const call = calls[1];
    expect(call.url).toBe('https://full/wallet/triggerconstantcontract');
    expect(call.init?.method).toBe('POST');
    expect(JSON.parse(String(call.init?.body))).toEqual({
      owner_address: S18_DEPOSIT,
      contract_address: NILE_USDT,
      function_selector: 'balanceOf(address)',
      // The S18 deposit's 20-byte hex, left-padded to one word — the exact
      // parameter of the Nile probe that returned 51770000.
      parameter: '0'.repeat(24) + '6c3a5d942b2388d54a0b1264b4c5525ad1a871aa',
      visible: true,
    });
  });

  it('an activated address whose list carries the token makes no contract read', async () => {
    const { mock, calls } = buildBalanceFetchMock({
      account: {
        status: 200,
        body: {
          success: true,
          data: [{ balance: 143_101_300, trc20: [{ [NILE_USDT]: '889830000' }] }],
        },
      },
    });
    const client = new TronGridClient('https://full', 'https://solid', '', mock);

    const snapshot = await client.getAccountBalances('TWrbG7F38xPMty4jRhgnBxrfAPtS84KmHK', [
      NILE_USDT,
    ]);

    expect(snapshot.trx).toBe('143101300');
    expect(snapshot.trc20).toEqual({ [NILE_USDT]: '889830000' });
    expect(calls).toHaveLength(1);
  });

  it('an activated address whose list lacks a requested token reads that token from its contract', async () => {
    const { mock, calls } = buildBalanceFetchMock({
      account: {
        status: 200,
        body: { success: true, data: [{ balance: 5, trc20: [{ [NILE_USDT]: '10' }] }] },
      },
      balanceOf: { [USDC_CONTRACT]: balanceOfAnswer(42n) },
    });
    const client = new TronGridClient('https://full', 'https://solid', '', mock);

    const snapshot = await client.getAccountBalances(S18_DEPOSIT, [NILE_USDT, USDC_CONTRACT]);

    expect(snapshot.trc20).toEqual({ [NILE_USDT]: '10', [USDC_CONTRACT]: '42' });
    expect(calls).toHaveLength(2);
    expect(JSON.parse(String(calls[1].init?.body)).contract_address).toBe(USDC_CONTRACT);
  });

  it('a 429 on balanceOf past the retry budget throws — never a silent 0', async () => {
    const { mock } = buildBalanceFetchMock({
      account: UNACTIVATED,
      balanceOf: { [NILE_USDT]: { status: 429, body: {} } },
    });
    const client = new TronGridClient('https://full', 'https://solid', '', mock, {
      maxRetries: 1,
      sleepFn: noSleep,
    });
    await expect(client.getAccountBalances(S18_DEPOSIT, [NILE_USDT])).rejects.toBeInstanceOf(
      TronGridRateLimitError,
    );
  });

  it('a 429 on the account read past the retry budget throws', async () => {
    const { mock } = buildBalanceFetchMock({ account: { status: 429, body: {} } });
    const client = new TronGridClient('https://full', 'https://solid', '', mock, {
      maxRetries: 1,
      sleepFn: noSleep,
    });
    await expect(client.getAccountBalances(S18_DEPOSIT, [NILE_USDT])).rejects.toBeInstanceOf(
      TronGridRateLimitError,
    );
  });

  it('a 5xx on balanceOf past the retry budget throws TronGridHttpError', async () => {
    const { mock } = buildBalanceFetchMock({
      account: UNACTIVATED,
      balanceOf: { [NILE_USDT]: { status: 502, body: {} } },
    });
    const client = new TronGridClient('https://full', 'https://solid', '', mock, {
      maxRetries: 1,
      sleepFn: noSleep,
    });
    await expect(client.getAccountBalances(S18_DEPOSIT, [NILE_USDT])).rejects.toBeInstanceOf(
      TronGridHttpError,
    );
  });

  it.each([
    ['success:false', { success: false, error: 'boom' }],
    ['no success flag', { data: [] }],
    ['no data array', { success: true }],
    ['data is an object', { success: true, data: {} }],
    ['data[0] is not an object', { success: true, data: ['x'] }],
    ['negative TRX balance', { success: true, data: [{ balance: -1 }] }],
    ['fractional TRX balance', { success: true, data: [{ balance: 1.5 }] }],
    ['TRX balance not a number', { success: true, data: [{ balance: 'abc' }] }],
    [
      'requested token with a non-integer value',
      { success: true, data: [{ trc20: [{ [NILE_USDT]: '1.5' }] }] },
    ],
    [
      'requested token with a null value',
      { success: true, data: [{ trc20: [{ [NILE_USDT]: null }] }] },
    ],
    ['non-object body', 'not json object'],
  ])('an unexpected account answer (%s) throws instead of reading 0', async (_label, body) => {
    const { mock, calls } = buildBalanceFetchMock({
      account: { status: 200, body },
      balanceOf: { [NILE_USDT]: balanceOfAnswer(51_770_000n) },
    });
    const client = new TronGridClient('https://full', 'https://solid', '', mock);
    const before = await apiErrorCount('accounts.get', 'unexpected_response');
    await expect(client.getAccountBalances(S18_DEPOSIT, [NILE_USDT])).rejects.toBeInstanceOf(
      TronGridUnexpectedResponseError,
    );
    expect(calls).toHaveLength(1); // no fallback read guesses past a bad answer
    // B4 — counted once, so tron-api-errors-high sees an HTTP 200 that was not an answer.
    expect(await apiErrorCount('accounts.get', 'unexpected_response')).toBe(before + 1);
  });

  it.each([
    [
      'refused (CONTRACT_VALIDATE_ERROR — not a contract, Nile)',
      { result: { code: 'CONTRACT_VALIDATE_ERROR', message: 'Smart contract is not exist.' } },
    ],
    [
      'refused (OTHER_ERROR — owner_address missing, Nile)',
      { result: { code: 'OTHER_ERROR', message: "owner_address isn't set." } },
    ],
    [
      'executed but reverted (message)',
      {
        result: { result: true, message: 'REVERT opcode executed' },
        constant_result: ['00'.repeat(32)],
      },
    ],
    [
      'executed but reverted (ret)',
      {
        result: { result: true },
        constant_result: ['00'.repeat(32)],
        transaction: { ret: [{ ret: 'REVERT' }] },
      },
    ],
    ['no constant_result', { result: { result: true } }],
    ['empty constant_result', { result: { result: true }, constant_result: [] }],
    ['short word', { result: { result: true }, constant_result: ['0315f290'] }],
    ['non-hex word', { result: { result: true }, constant_result: ['zz'.repeat(32)] }],
    [
      'two words',
      { result: { result: true }, constant_result: ['00'.repeat(32), '00'.repeat(32)] },
    ],
    ['empty body', {}],
    [
      'not executed (result.result false) though a word is present',
      { result: { result: false }, constant_result: ['00'.repeat(31) + '2a'] },
    ],
    ['no result flag though a word is present', { constant_result: ['00'.repeat(31) + '2a'] }],
  ])(
    'a balanceOf answer that is not one word (%s) throws instead of reading 0',
    async (_label, body) => {
      const { mock } = buildBalanceFetchMock({
        account: UNACTIVATED,
        balanceOf: { [NILE_USDT]: { status: 200, body } },
      });
      const client = new TronGridClient('https://full', 'https://solid', '', mock);
      const before = await apiErrorCount(BALANCE_OF_ENDPOINT, 'unexpected_response');
      await expect(client.getAccountBalances(S18_DEPOSIT, [NILE_USDT])).rejects.toBeInstanceOf(
        TronGridUnexpectedResponseError,
      );
      // B4 — a refused/reverted balanceOf is HTTP 200: only this counter shows it.
      expect(await apiErrorCount(BALANCE_OF_ENDPOINT, 'unexpected_response')).toBe(before + 1);
    },
  );

  it('B4 — an HTTP failure on balanceOf is counted once as http_<code>, not also as unexpected_response', async () => {
    const { mock } = buildBalanceFetchMock({
      account: UNACTIVATED,
      balanceOf: { [NILE_USDT]: { status: 400, body: {} } },
    });
    const client = new TronGridClient('https://full', 'https://solid', '', mock);
    const http400Before = await apiErrorCount(BALANCE_OF_ENDPOINT, 'http_400');
    const unexpectedBefore = await apiErrorCount(BALANCE_OF_ENDPOINT, 'unexpected_response');
    await expect(client.getAccountBalances(S18_DEPOSIT, [NILE_USDT])).rejects.toBeInstanceOf(
      TronGridHttpError,
    );
    expect(await apiErrorCount(BALANCE_OF_ENDPOINT, 'http_400')).toBe(http400Before + 1);
    expect(await apiErrorCount(BALANCE_OF_ENDPOINT, 'unexpected_response')).toBe(unexpectedBefore);
  });

  it('an unparseable owner address never reaches the node', async () => {
    const { mock, calls } = buildBalanceFetchMock({
      account: UNACTIVATED,
      balanceOf: { [NILE_USDT]: balanceOfAnswer(1n) },
    });
    const client = new TronGridClient('https://full', 'https://solid', '', mock);
    await expect(client.getTrc20BalanceOf(NILE_USDT, 'not-an-address')).rejects.toBeInstanceOf(
      TronGridUnexpectedResponseError,
    );
    expect(calls).toHaveLength(0);
  });

  it('decodes a balance above 2^53 exactly (raw integer string, no float)', async () => {
    const big = 2n ** 64n + 12_345n;
    const { mock } = buildBalanceFetchMock({
      account: UNACTIVATED,
      balanceOf: { [NILE_USDT]: balanceOfAnswer(big) },
    });
    const client = new TronGridClient('https://full', 'https://solid', '', mock);
    const snapshot = await client.getAccountBalances(S18_DEPOSIT, [NILE_USDT]);
    expect(snapshot.trc20[NILE_USDT]).toBe(big.toString());
  });
});
