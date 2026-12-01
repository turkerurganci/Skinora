import { describe, expect, it } from 'vitest';
import {
  checkTrialStartup,
  DEFAULT_INTERNAL_KEY_PATH,
  TrialStartupError,
  type StartupDeps,
} from './startupGuard.js';

/**
 * T172d T2 — the simulation's own start checks (lock 2). Every refusal names
 * its code; the one good input starts. The values are the ones `.env.trial`
 * feeds the real payment services.
 */

const KEY = 'k'.repeat(64);
const NILE_USDT = 'TXYZopYRdj2D9XRtbG411XZZ3kM5VkAeBf';
const SEPOLIA_USDT = '0x7169d38820dfd117c3fa1f22a697dba58d90ba06';

const GOOD_ENV = {
  NODE_ENV: 'production',
  TRON_NETWORK: 'nile',
  TRON_USDT_CONTRACT: NILE_USDT,
  TRON_USDC_CONTRACT: '',
  ETHEREUM_SIDECAR_BASE_URL: '',
  ETHEREUM_NETWORK: 'sepolia',
};

function deps(over: Partial<StartupDeps> & { files?: Record<string, string | null> } = {}) {
  const files = over.files ?? { [DEFAULT_INTERNAL_KEY_PATH]: KEY };
  return {
    readFile: over.readFile ?? ((p: string) => (p in files ? files[p] : null)),
    exists: over.exists ?? ((p: string) => p in files && p !== DEFAULT_INTERNAL_KEY_PATH),
  };
}

function codeOf(fn: () => unknown): string {
  try {
    fn();
  } catch (err) {
    expect(err).toBeInstanceOf(TrialStartupError);
    return (err as TrialStartupError).code;
  }
  return 'STARTED';
}

describe('trial Steam simulation start checks (T172d lock 2)', () => {
  it('starts on Nile with a Nile USDT contract and the key file', () => {
    const cfg = checkTrialStartup(GOOD_ENV, deps());
    expect(cfg.internalKeySource).toBe('file');
    expect(cfg.internalKey).toBe(KEY);
    expect(cfg.tronNetwork).toBe('nile');
    expect(cfg.ethereumNetwork).toBeNull();
  });

  it('starts with Ethereum open on Sepolia with a Sepolia contract', () => {
    const cfg = checkTrialStartup(
      {
        ...GOOD_ENV,
        ETHEREUM_SIDECAR_BASE_URL: 'http://skinora-ethereum-sidecar:5300',
        ETHEREUM_USDT_CONTRACT: SEPOLIA_USDT,
      },
      deps(),
    );
    expect(cfg.ethereumNetwork).toBe('sepolia');
  });

  it.each([
    ['TRON mainnet', { TRON_NETWORK: 'mainnet' }, 'STEAM_FAKE_NOT_TESTNET'],
    ['TRON network empty', { TRON_NETWORK: '' }, 'STEAM_FAKE_NOT_TESTNET'],
    [
      'TRON USDT empty (= mainnet to the backend)',
      { TRON_USDT_CONTRACT: '' },
      'STEAM_FAKE_MAINNET_CONTRACT',
    ],
    [
      'TRON USDT is the mainnet contract',
      { TRON_USDT_CONTRACT: 'TR7NHqjeKQxGTCi8q8ZY4pL8otSzgjLj6t' },
      'STEAM_FAKE_MAINNET_CONTRACT',
    ],
    [
      'TRON USDC is the mainnet contract',
      { TRON_USDC_CONTRACT: 'TEkxiTehnzSmSe2XqrBj4w32RUN966rdz8' },
      'STEAM_FAKE_MAINNET_CONTRACT',
    ],
    [
      'Ethereum open on mainnet',
      {
        ETHEREUM_SIDECAR_BASE_URL: 'http://skinora-ethereum-sidecar:5300',
        ETHEREUM_NETWORK: 'mainnet',
        ETHEREUM_USDT_CONTRACT: SEPOLIA_USDT,
      },
      'STEAM_FAKE_ETHEREUM_NOT_TESTNET',
    ],
    [
      'Ethereum open with the mainnet USDT (any letter case)',
      {
        ETHEREUM_SIDECAR_BASE_URL: 'http://skinora-ethereum-sidecar:5300',
        ETHEREUM_USDT_CONTRACT: '0xdAC17F958D2ee523a2206206994597C13D831ec7',
      },
      'STEAM_FAKE_MAINNET_CONTRACT',
    ],
    [
      'Ethereum open with no contract',
      { ETHEREUM_SIDECAR_BASE_URL: 'http://skinora-ethereum-sidecar:5300' },
      'STEAM_FAKE_MAINNET_CONTRACT',
    ],
    ['a TRON webhook secret', { BLOCKCHAIN_WEBHOOK_SECRET: 'x' }, 'STEAM_FAKE_FORBIDDEN_INPUT'],
    [
      'an Ethereum webhook secret file',
      { ETHEREUM_WEBHOOK_SECRET_FILE: '/x' },
      'STEAM_FAKE_FORBIDDEN_INPUT',
    ],
    ['a DB password (even empty)', { DB_PASSWORD: '' }, 'STEAM_FAKE_FORBIDDEN_INPUT'],
    ['the internal key as a variable', { INTERNAL_KEY: KEY }, 'SHARED_SECRET_IN_ENV'],
  ])('refuses: %s', (_name, over, code) => {
    expect(codeOf(() => checkTrialStartup({ ...GOOD_ENV, ...over }, deps()))).toBe(code);
  });

  it('refuses a mounted database password or webhook secret file', () => {
    for (const path of [
      '/run/secrets/mssql_sa_password',
      '/run/secrets/blockchain_webhook_secret',
      '/run/secrets/ethereum_webhook_secret',
    ]) {
      const d = deps({ files: { [DEFAULT_INTERNAL_KEY_PATH]: KEY, [path]: 'x' } });
      expect(codeOf(() => checkTrialStartup(GOOD_ENV, d))).toBe('STEAM_FAKE_FORBIDDEN_INPUT');
    }
  });

  it('refuses a missing, short or unreadable key file', () => {
    expect(codeOf(() => checkTrialStartup(GOOD_ENV, deps({ files: {} })))).toBe(
      'INTERNAL_KEY_MISSING',
    );
    expect(
      codeOf(() =>
        checkTrialStartup(GOOD_ENV, deps({ files: { [DEFAULT_INTERNAL_KEY_PATH]: 'short' } })),
      ),
    ).toBe('INTERNAL_KEY_TOO_SHORT');
    expect(
      codeOf(() =>
        checkTrialStartup(
          GOOD_ENV,
          deps({
            readFile: () => {
              throw new Error('EISDIR');
            },
          }),
        ),
      ),
    ).toBe('SHARED_SECRET_UNREADABLE');
  });

  it('never echoes the key in a refusal message', () => {
    try {
      checkTrialStartup({ ...GOOD_ENV, INTERNAL_KEY: KEY }, deps());
    } catch (err) {
      expect((err as Error).message).not.toContain(KEY);
    }
  });
});
