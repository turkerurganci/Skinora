import { describe, expect, it } from 'vitest';
import { TransferSearcher } from './TransferSearcher.js';

/**
 * T179 (⚠ PARA) — the chain search behind the retry tool. A transfer that is
 * there must be found on whatever page it is; a list that cannot be read
 * completely must be an error, because the backend would otherwise send twice.
 */

const USDT = 'TR7NHqjeKQxGTCi8q8ZY4pL8otSzgjLj6t';
const USDC = 'TEkxiTehnzSmSe2XqrBj4w32RUN966rdz8';
const HOT = 'TLa2f6VPqDgRE67v1736s7bJ8Ray5wYjU7';
const SELLER = 'TNPeeaaFB7K9cmo4uQpcU32zGK8G1NYqeL';
const OTHER = 'TJRabPrwbZy45sbavfcjinPJC18kjpRTv8';
const SINCE = 1_798_700_400_000;
const SOLID = 1_798_707_600_000;
const hash = (n: number) => n.toString(16).padStart(64, '0');

function transfer(n: number, change: Record<string, unknown> = {}) {
  return {
    transaction_id: hash(n),
    token_info: { address: USDT, decimals: 6 },
    block_timestamp: SINCE + n,
    from: HOT,
    to: SELLER,
    type: 'Transfer',
    value: '98200000',
    ...change,
  };
}

const page = (data: unknown, fingerprint?: string) => ({
  success: true,
  data,
  meta: { at: 1, page_size: 1, ...(fingerprint ? { fingerprint } : {}) },
});

function searcher(
  pages: Array<{ body: unknown; status?: number } | Error>,
  options: { solid?: number | null; maxPages?: number; calls?: string[] } = {},
) {
  const calls = options.calls ?? [];
  const queue = [...pages];
  return new TransferSearcher({
    fullNodeUrl: 'https://node.test',
    apiKey: 'k',
    tokenContracts: { USDT, USDC },
    maxPages: options.maxPages,
    client: {
      getNowSolidBlockHeader: async () => {
        calls.push('solid');
        return { number: 1, timestampMs: options.solid === undefined ? SOLID : options.solid };
      },
    },
    fetchFn: (async (url: string) => {
      calls.push(url);
      const next = queue.shift();
      if (!next) throw new Error('no more pages');
      if (next instanceof Error) throw next;
      return new Response(JSON.stringify(next.body), { status: next.status ?? 200 });
    }) as unknown as typeof fetch,
  });
}

const request = {
  token: 'USDT' as const,
  from: HOT,
  to: SELLER,
  amountUnits: 98_200_000n,
  sinceMs: SINCE,
};

describe('TransferSearcher', () => {
  it('finds the exact transfer and says up to when it looked', async () => {
    const calls: string[] = [];
    const result = await searcher([{ body: page([transfer(1)]) }], { calls }).search(request);

    expect(result).toEqual({
      matches: [{ txHash: hash(1), blockTimestampMs: SINCE + 1 }],
      solidBlockTimestampMs: SOLID,
    });
    // The solid head first: the list then covers everything up to it.
    expect(calls[0]).toBe('solid');
    const url = new URL(calls[1]);
    expect(url.pathname).toBe(`/v1/accounts/${HOT}/transactions/trc20`);
    expect(Object.fromEntries(url.searchParams)).toEqual({
      only_confirmed: 'true',
      only_from: 'true',
      min_timestamp: String(SINCE),
      limit: '200',
    });
  });

  it('follows every page, also a short one, and collects the matches of all', async () => {
    const calls: string[] = [];
    const result = await searcher(
      [
        { body: page([transfer(1, { to: OTHER })], 'p2') },
        { body: page([], 'p3') },
        { body: page([transfer(3), transfer(4)]) },
      ],
      { calls },
    ).search(request);

    expect(result.matches.map((m) => m.txHash)).toEqual([hash(3), hash(4)]);
    expect(new URL(calls[3]).searchParams.get('fingerprint')).toBe('p3');
  });

  it.each([
    ['another recipient', { to: OTHER }],
    ['another sender', { from: OTHER }],
    ['another token', { token_info: { address: USDC } }],
    ['another amount', { value: '98200001' }],
    ['an approval', { type: 'Approval' }],
  ])('does not match %s', async (_name, change) => {
    const result = await searcher([{ body: page([transfer(1, change)]) }]).search(request);
    expect(result.matches).toEqual([]);
  });

  it('looks for the asked token: USDC moves on its own contract', async () => {
    const usdc = transfer(1, { token_info: { address: USDC } });
    const result = await searcher([{ body: page([usdc, transfer(2)]) }]).search({
      ...request,
      token: 'USDC',
    });
    expect(result.matches.map((m) => m.txHash)).toEqual([hash(1)]);
  });

  it('one contract set for both tokens hides nothing', async () => {
    const both = new TransferSearcher({
      fullNodeUrl: 'https://node.test',
      apiKey: '',
      tokenContracts: { USDT, USDC: USDT },
      client: { getNowSolidBlockHeader: async () => ({ number: 1, timestampMs: SOLID }) },
      fetchFn: (async () =>
        new Response(JSON.stringify(page([transfer(1)])))) as unknown as typeof fetch,
    });
    expect((await both.search(request)).matches).toHaveLength(1);
  });

  it("does not stumble over a foreign token's record of another transfer", async () => {
    const odd = { from: HOT, to: OTHER, type: 'Transfer', token_info: {}, value: null };
    const result = await searcher([{ body: page([odd, transfer(2)]) }]).search(request);
    expect(result.matches.map((m) => m.txHash)).toEqual([hash(2)]);
  });

  /** Doğrulama tur 2, bulgu 1: the contract setting changed after the send. */
  it('finds a transfer of a contract the settings no longer name', async () => {
    const formerContract = OTHER;
    const result = await searcher([
      { body: page([transfer(1, { token_info: { address: formerContract } })]) },
    ]).search(request);
    expect(result.matches.map((m) => m.txHash)).toEqual([hash(1)]);
  });

  it.each([
    ['an HTTP error, even around a list', { body: page([]), status: 500 }],
    ['a 200 answer that is not a success', { body: { success: false, data: [] } }],
    ['a success without a list', { body: { success: true } }],
    ['a list that is not one', { body: page({}) }],
    ['a null body', { body: null }],
    [
      'a page marker that is not text',
      { body: { success: true, data: [], meta: { fingerprint: 7 } } },
    ],
    ['a record without a value', { body: page([transfer(1, { value: undefined })]) }],
    ['a record with a broken recipient', { body: page([transfer(1, { to: 'nope' })]) }],
    ['a record without its token', { body: page([transfer(1, { token_info: undefined })]) }],
    ['a transport failure', new Error('socket hang up')],
  ])('%s is an error, never "nothing found"', async (_name, answer) => {
    await expect(searcher([answer]).search(request)).rejects.toThrow();
  });

  it('a second page that cannot be read fails the whole search', async () => {
    await expect(
      searcher([{ body: page([], 'p2') }, { body: {}, status: 503 }]).search(request),
    ).rejects.toMatchObject({ code: 'TRANSFER_SEARCH_UNREADABLE', retryable: true });
  });

  it('a history longer than the page budget is an error', async () => {
    await expect(
      searcher([{ body: page([], 'p2') }, { body: page([], 'p3') }], { maxPages: 2 }).search(
        request,
      ),
    ).rejects.toMatchObject({ code: 'TRANSFER_SEARCH_UNREADABLE' });
  });

  it('a solid head without a time is an error', async () => {
    await expect(searcher([{ body: page([]) }], { solid: null }).search(request)).rejects.toThrow(
      'no time',
    );
  });
});
