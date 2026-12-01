import { existsSync, readFileSync } from 'fs';

/**
 * T172d — the trial Steam simulation's own start checks (lock 2 of 3; lock 1
 * is the compose guard, lock 3 the backend's `SteamSidecar:AllowSimulated`).
 *
 * The simulation answers the backend's Steam reads, and those reads are the
 * delivery and settlement evidence that releases money. It may therefore run
 * only where the money is test money. It cannot ask a chain which network it is
 * on — it has no chain client at all (import-graph test) — so it reads the SAME
 * `.env.trial` values that feed the real payment services: `TRON_NETWORK`, the
 * TRON token contract, and, when Ethereum is open, `ETHEREUM_NETWORK` and its
 * contract. One source, so "the simulation thinks testnet while the payment
 * service is on mainnet" cannot happen.
 *
 * It also refuses inputs it must never hold: webhook secrets (Steam has no
 * webhook since T132/T133 — a secret here could only sign a fake payment) and
 * the database password (the Steam surface reads no database).
 *
 * The internal key is read ONLY from its Docker secret file — the same file
 * the backend reads (`/run/secrets/steam_sidecar_internal_key`, T171a). Unlike
 * the real service there is no development path: this entry point exists only
 * for the trial, so an `INTERNAL_KEY` variable always stops it.
 *
 * Messages carry names, paths and codes only — never a value.
 */

export const DEFAULT_INTERNAL_KEY_PATH = '/run/secrets/steam_sidecar_internal_key';
export const MIN_INTERNAL_KEY_LENGTH = 32;

/** TRON networks the simulation may run beside. */
export const TRON_TESTNETS: readonly string[] = ['nile', 'shasta'];
/** The one Ethereum network it may run beside when Ethereum is open. */
export const ETHEREUM_TESTNET = 'sepolia';

/** Mainnet token contracts — mirrors of the backend's KnownStablecoinContracts. */
export const TRON_MAINNET_CONTRACTS: readonly string[] = [
  'TR7NHqjeKQxGTCi8q8ZY4pL8otSzgjLj6t', // USDT
  'TEkxiTehnzSmSe2XqrBj4w32RUN966rdz8', // USDC
];
export const ETHEREUM_MAINNET_CONTRACTS: readonly string[] = [
  '0xdac17f958d2ee523a2206206994597c13d831ec7', // USDT
  '0xa0b86991c6218b36c1d19d4a2e9eb0ce3606eb48', // USDC
];

/** Variables that must not reach the simulation at all (set, even empty). */
export const FORBIDDEN_ENV: readonly string[] = [
  'BLOCKCHAIN_WEBHOOK_SECRET',
  'BLOCKCHAIN_WEBHOOK_SECRET_FILE',
  'ETHEREUM_WEBHOOK_SECRET',
  'ETHEREUM_WEBHOOK_SECRET_FILE',
  'WEBHOOK_SECRET',
  'WEBHOOK_SECRET_FILE',
  'DB_PASSWORD',
  'DB_PASSWORD_FILE',
  'MSSQL_SA_PASSWORD',
  'MSSQL_SA_PASSWORD_FILE',
  'SA_PASSWORD',
  'INTERNAL_KEY',
];

/** Docker secret files that must not be mounted into the simulation. */
export const FORBIDDEN_MOUNTED_FILES: readonly string[] = [
  '/run/secrets/blockchain_webhook_secret',
  '/run/secrets/ethereum_webhook_secret',
  '/run/secrets/mssql_sa_password',
];

export type TrialStartupErrorCode =
  | 'STEAM_FAKE_FORBIDDEN_INPUT'
  | 'SHARED_SECRET_IN_ENV'
  | 'STEAM_FAKE_NOT_TESTNET'
  | 'STEAM_FAKE_ETHEREUM_NOT_TESTNET'
  | 'STEAM_FAKE_MAINNET_CONTRACT'
  | 'SHARED_SECRET_UNREADABLE'
  | 'INTERNAL_KEY_MISSING'
  | 'INTERNAL_KEY_TOO_SHORT'
  | 'STEAM_FAKE_STATE_CORRUPT';

export class TrialStartupError extends Error {
  constructor(
    readonly code: TrialStartupErrorCode,
    message: string,
  ) {
    super(`${code}: ${message}`);
    this.name = 'TrialStartupError';
  }
}

export interface TrialStartupConfig {
  readonly internalKey: string;
  readonly internalKeySource: 'file';
  readonly internalKeyPath: string;
  readonly tronNetwork: string;
  /** `null` while Ethereum is closed (ETHEREUM_SIDECAR_BASE_URL empty). */
  readonly ethereumNetwork: string | null;
}

type Env = Readonly<Record<string, string | undefined>>;

export interface StartupDeps {
  /** Trimmed content, `null` when absent or empty; throws when unreadable. */
  readFile: (path: string) => string | null;
  exists: (path: string) => boolean;
}

/** Same contract as the real service's config/secretFile.ts. */
export function readSecretFile(path: string): string | null {
  let raw: string;
  try {
    raw = readFileSync(path, 'utf8');
  } catch (err) {
    if ((err as NodeJS.ErrnoException).code === 'ENOENT') return null;
    throw new Error(`Secret file ${path} exists but cannot be read: ${(err as Error).message}`);
  }
  const value = raw.trim();
  return value.length > 0 ? value : null;
}

export const DEFAULT_DEPS: StartupDeps = { readFile: readSecretFile, exists: existsSync };

const trimmed = (value: string | undefined): string => (value ?? '').trim();

/** All checks, in order; the first failure throws a {@link TrialStartupError}. */
export function checkTrialStartup(env: Env, deps: StartupDeps = DEFAULT_DEPS): TrialStartupConfig {
  // 1 — inputs the Steam surface must never hold.
  for (const name of FORBIDDEN_ENV) {
    if (Object.prototype.hasOwnProperty.call(env, name) && env[name] !== undefined) {
      if (name === 'INTERNAL_KEY') {
        throw new TrialStartupError(
          'SHARED_SECRET_IN_ENV',
          `INTERNAL_KEY is set as an environment variable — the trial Steam simulation reads ` +
            `the internal key only from its Docker secret file (${DEFAULT_INTERNAL_KEY_PATH}).`,
        );
      }
      throw new TrialStartupError(
        'STEAM_FAKE_FORBIDDEN_INPUT',
        `${name} reached the trial Steam simulation. It needs no webhook secret and no ` +
          `database password — remove it from the overlay (DEPLOY_RUNBOOK §K.9).`,
      );
    }
  }
  for (const path of FORBIDDEN_MOUNTED_FILES) {
    if (deps.exists(path)) {
      throw new TrialStartupError(
        'STEAM_FAKE_FORBIDDEN_INPUT',
        `${path} is mounted into the trial Steam simulation — it may mount only ` +
          `steam_sidecar_internal_key.`,
      );
    }
  }

  // 2 — test networks only, read from the values that feed the payment services.
  const tronNetwork = trimmed(env.TRON_NETWORK).toLowerCase();
  if (!TRON_TESTNETS.includes(tronNetwork)) {
    throw new TrialStartupError(
      'STEAM_FAKE_NOT_TESTNET',
      `TRON_NETWORK is '${tronNetwork || '(empty)'}' — the Steam simulation runs only beside ` +
        `${TRON_TESTNETS.join(' / ')}.`,
    );
  }
  checkContracts(
    'TRON',
    env.TRON_USDT_CONTRACT,
    env.TRON_USDC_CONTRACT,
    TRON_MAINNET_CONTRACTS,
    false,
  );

  let ethereumNetwork: string | null = null;
  if (trimmed(env.ETHEREUM_SIDECAR_BASE_URL) !== '') {
    ethereumNetwork = trimmed(env.ETHEREUM_NETWORK).toLowerCase();
    if (ethereumNetwork !== ETHEREUM_TESTNET) {
      throw new TrialStartupError(
        'STEAM_FAKE_ETHEREUM_NOT_TESTNET',
        `Ethereum is open (ETHEREUM_SIDECAR_BASE_URL set) on ETHEREUM_NETWORK=` +
          `'${ethereumNetwork || '(empty)'}' — the Steam simulation runs only beside ${ETHEREUM_TESTNET}.`,
      );
    }
    checkContracts(
      'ETHEREUM',
      env.ETHEREUM_USDT_CONTRACT,
      env.ETHEREUM_USDC_CONTRACT,
      ETHEREUM_MAINNET_CONTRACTS,
      true,
    );
  }

  // 3 — the internal key, from the shared Docker secret file only.
  const path = trimmed(env.INTERNAL_KEY_FILE) || DEFAULT_INTERNAL_KEY_PATH;
  let key: string | null;
  try {
    key = deps.readFile(path);
  } catch {
    throw new TrialStartupError(
      'SHARED_SECRET_UNREADABLE',
      `The internal key secret ${path} exists but cannot be read as a file.`,
    );
  }
  if (key === null) {
    throw new TrialStartupError(
      'INTERNAL_KEY_MISSING',
      `The internal key file ${path} is missing or empty — the simulation does not start without it.`,
    );
  }
  if (key.length < MIN_INTERNAL_KEY_LENGTH) {
    throw new TrialStartupError(
      'INTERNAL_KEY_TOO_SHORT',
      `The internal key must be at least ${MIN_INTERNAL_KEY_LENGTH} characters.`,
    );
  }

  return {
    internalKey: key,
    internalKeySource: 'file',
    internalKeyPath: path,
    tronNetwork,
    ethereumNetwork,
  };
}

/**
 * USDT is the token the platform takes on every network, so it must be set and
 * must not be the mainnet contract (empty means "mainnet" to the backend —
 * StablecoinContractOptions falls back to the mainnet constant). USDC may stay
 * empty (Nile carries USDT only, DEPLOY_RUNBOOK §B) but, when set, must not be
 * mainnet either.
 */
function checkContracts(
  network: 'TRON' | 'ETHEREUM',
  usdt: string | undefined,
  usdc: string | undefined,
  mainnet: readonly string[],
  caseInsensitive: boolean,
): void {
  const norm = (v: string) => (caseInsensitive ? v.toLowerCase() : v);
  const isMainnet = (v: string) => mainnet.some((m) => norm(m) === norm(v));
  const usdtValue = trimmed(usdt);
  const usdcValue = trimmed(usdc);
  const prefix = network === 'TRON' ? 'TRON' : 'ETHEREUM';
  if (usdtValue === '' || isMainnet(usdtValue)) {
    throw new TrialStartupError(
      'STEAM_FAKE_MAINNET_CONTRACT',
      `${prefix}_USDT_CONTRACT is ${usdtValue === '' ? 'empty (= the mainnet contract to the backend)' : 'the mainnet contract'} — ` +
        `the Steam simulation runs only beside a test network token.`,
    );
  }
  if (usdcValue !== '' && isMainnet(usdcValue)) {
    throw new TrialStartupError(
      'STEAM_FAKE_MAINNET_CONTRACT',
      `${prefix}_USDC_CONTRACT is the mainnet contract — the Steam simulation runs only beside test network tokens.`,
    );
  }
}
