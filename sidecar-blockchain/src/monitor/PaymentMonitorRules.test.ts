import { describe, it, expect } from 'vitest';
import {
  classifyToken,
  confirmationCount,
  formatSpamTokenAmount,
  formatTokenAmount,
  isFinalized,
  isIncomingFor,
  isTransferRecord,
  type StablecoinAllowlist,
} from './PaymentMonitorRules.js';

const USDT = 'TR7NHqjeKQxGTCi8q8ZY4pL8otSzgjLj6t';
const USDC = 'TEkxiTehnzSmSe2XqrBj4w32RUN966rdz8';
const RANDOM_TOKEN = 'TXXXXSpamtokenContractAddressXXXXX';

const allowlist: StablecoinAllowlist = { USDT, USDC };

describe('isTransferRecord()', () => {
  it.each([
    ['Transfer', true],
    ['Approval', false],
    ['Authorization', false],
    ['transfer', false],
    ['', false],
  ] as const)('type=%s => %s', (type, expected) => {
    expect(isTransferRecord(type)).toBe(expected);
  });
});

describe('classifyToken()', () => {
  it('returns expected when contract matches expected', () => {
    expect(classifyToken({ contractAddress: USDT, expectedContract: USDT, allowlist })).toEqual({
      kind: 'expected',
    });
  });

  it('returns wrong_token for USDC when expected is USDT', () => {
    expect(classifyToken({ contractAddress: USDC, expectedContract: USDT, allowlist })).toEqual({
      kind: 'wrong_token',
      symbol: 'USDC',
    });
  });

  it('returns wrong_token for USDT when expected is USDC', () => {
    expect(classifyToken({ contractAddress: USDT, expectedContract: USDC, allowlist })).toEqual({
      kind: 'wrong_token',
      symbol: 'USDT',
    });
  });

  it('returns spam_token for unknown contract', () => {
    expect(
      classifyToken({ contractAddress: RANDOM_TOKEN, expectedContract: USDT, allowlist }),
    ).toEqual({ kind: 'spam_token' });
  });

  // T145 (06 §1.4) — contract comparison is canonical.
  it('does not fold the case of a TRON contract (base58 is case-significant)', () => {
    expect(
      classifyToken({ contractAddress: USDT.toLowerCase(), expectedContract: USDT, allowlist }),
    ).toEqual({ kind: 'spam_token' });
  });

  it('matches an EVM contract in any letter case', () => {
    const evmAllowlist: StablecoinAllowlist = {
      USDT: '0xdAC17F958D2ee523a2206206994597C13D831ec7',
      USDC: '0xA0b86991c6218b36c1d19D4a2e9Eb0cE3606eB48',
    };
    expect(
      classifyToken({
        contractAddress: '0xdac17f958d2ee523a2206206994597c13d831ec7',
        expectedContract: evmAllowlist.USDT,
        allowlist: evmAllowlist,
      }),
    ).toEqual({ kind: 'expected' });
    expect(
      classifyToken({
        contractAddress: '0xa0b86991c6218b36c1d19d4a2e9eb0ce3606eb48',
        expectedContract: evmAllowlist.USDT,
        allowlist: evmAllowlist,
      }),
    ).toEqual({ kind: 'wrong_token', symbol: 'USDC' });
  });

  it('ignores allowlist entries with empty contract address', () => {
    const partialAllowlist: StablecoinAllowlist = { USDT, USDC: '' };
    // The contract is the same as the empty USDC slot — must not be classified as wrong_token USDC.
    expect(
      classifyToken({
        contractAddress: RANDOM_TOKEN,
        expectedContract: USDT,
        allowlist: partialAllowlist,
      }),
    ).toEqual({ kind: 'spam_token' });
  });
});

describe('isFinalized() and confirmationCount()', () => {
  it('returns true when delta meets minConfirmations', () => {
    expect(isFinalized({ currentSolidBlock: 120, txBlock: 100, minConfirmations: 20 })).toBe(true);
    expect(isFinalized({ currentSolidBlock: 121, txBlock: 100, minConfirmations: 20 })).toBe(true);
  });

  it('returns false when delta is one short', () => {
    expect(isFinalized({ currentSolidBlock: 119, txBlock: 100, minConfirmations: 20 })).toBe(false);
  });

  it('returns 0 confirmation count for negative deltas (defensive)', () => {
    expect(confirmationCount({ currentSolidBlock: 50, txBlock: 100 })).toBe(0);
  });

  it('confirmationCount equals delta when positive', () => {
    expect(confirmationCount({ currentSolidBlock: 130, txBlock: 100 })).toBe(30);
  });
});

describe('formatTokenAmount()', () => {
  it.each([
    ['100500000', 6, '100.500000'],
    ['1', 6, '0.000001'],
    ['0', 6, '0.000000'],
    ['50000000', 6, '50.000000'],
    ['1000000000000', 6, '1000000.000000'],
    ['7', 2, '0.07'],
    ['7', 0, '7'],
  ])('raw=%s decimals=%d => %s', (raw, decimals, expected) => {
    expect(formatTokenAmount(raw, decimals)).toBe(expected);
  });

  it('throws on non-numeric value', () => {
    expect(() => formatTokenAmount('abc', 6)).toThrow();
  });

  it('throws on negative decimals', () => {
    expect(() => formatTokenAmount('1', -1)).toThrow();
  });
});

describe('formatSpamTokenAmount()', () => {
  it.each([
    ['1000000000000', 6, '1000000.000000'],
    ['7', 0, '7'],
    ['1', 19, `0.${'0'.repeat(18)}1`],
    ['1', 255, `0.${'0'.repeat(254)}1`],
  ])('raw=%s decimals=%d => %s', (raw, decimals, expected) => {
    expect(formatSpamTokenAmount(raw, decimals)).toBe(expected);
  });

  it.each([
    ['abc', 6],
    ['', 6],
    ['-1', 6],
    ['1', 256],
    ['1', -1],
    ['1', 1.5],
  ])('raw=%s decimals=%d gives no amount', (raw, decimals) => {
    expect(formatSpamTokenAmount(raw, decimals)).toBeNull();
  });

  it.each([5, 0, null, undefined, {}])('raw=%s, not a text, gives no amount', (raw) => {
    expect(formatSpamTokenAmount(raw as string, 6)).toBeNull();
    expect(formatSpamTokenAmount(raw as string, 0)).toBeNull();
  });
});

describe('formatTokenAmount() keeps its limit for the platform tokens', () => {
  it('throws above 18 decimals', () => {
    expect(() => formatTokenAmount('1', 19)).toThrow();
  });
});

describe('isIncomingFor()', () => {
  it('returns true when record.to matches the deposit address', () => {
    const record = {
      transaction_id: 'a',
      from: 'TQ8fxJKG9RbGaq9HkonU4gu1S2eWJM1PM2',
      to: 'TR7NHqjeKQxGTCi8q8ZY4pL8otSzgjLj6t',
      type: 'Transfer',
      value: '1',
      block_timestamp: 0,
      token_info: { address: USDT },
    };
    expect(isIncomingFor(record, 'TR7NHqjeKQxGTCi8q8ZY4pL8otSzgjLj6t')).toBe(true);
    expect(isIncomingFor(record, 'TQ8fxJKG9RbGaq9HkonU4gu1S2eWJM1PM2')).toBe(false);
  });

  // T145 (06 §1.4) — canonical comparison: exact for base58, case-folded for EVM.
  it('does not fold the case of a TRON deposit address', () => {
    const record = {
      transaction_id: 'a',
      from: 'TQ8fxJKG9RbGaq9HkonU4gu1S2eWJM1PM2',
      to: 'TR7NHqjeKQxGTCi8q8ZY4pL8otSzgjLj6t',
      type: 'Transfer',
      value: '1',
      block_timestamp: 0,
      token_info: { address: USDT },
    };
    expect(isIncomingFor(record, 'tr7nhqjekqxgtci8q8zy4pl8otszgjlj6t')).toBe(false);
  });

  it('matches an EVM deposit address in any letter case', () => {
    const record = {
      transaction_id: 'a',
      from: '0x5aaeb6053f3e94c9b9a09f33669435e7ef1beaed',
      to: '0xdac17f958d2ee523a2206206994597c13d831ec7',
      type: 'Transfer',
      value: '1',
      block_timestamp: 0,
      token_info: { address: USDT },
    };
    expect(isIncomingFor(record, '0xdAC17F958D2ee523a2206206994597C13D831ec7')).toBe(true);
  });
});
