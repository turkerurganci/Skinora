import { canonicalAddress } from '../address/canonicalAddress.js';
import { checksummedEvmAddress } from '../address/evmAddress.js';
import { SidecarError } from '../errors/SidecarError.js';
import { ETHEREUM_CHAINS, MAINNET_TOKEN_CONTRACTS, type EthereumChainName } from '../network.js';
import { readSecretFile } from './secretFile.js';
import {
  INTERNAL_KEY_SPEC,
  WEBHOOK_SECRET_SPEC,
  resolveSharedSecret,
  type SharedSecretSource,
} from './sharedSecrets.js';
import {
  RPC_BACKUP_URL_SPEC,
  RPC_PRIMARY_URL_SPEC,
  resolveCredential,
} from './providerCredentials.js';
import { TOKEN_DECIMALS, parseLimit } from '../transfer/units.js';

/**
 * Configuration of the Ethereum service (T150 — 05 §3.3a, §3.5; 08 §3.7).
 *
 * <para>
 * <b>Fail closed at startup.</b> {@link loadConfig} throws a {@link ConfigError}
 * on anything the service must not run without: the internal key (05 §3.4 —
 * "iç anahtarsız açılmaz", 08 §3.7.2), its own seed (K7), a primary RPC
 * provider, and well-formed values for everything that is set. index.ts turns
 * the throw into a non-zero exit, so a misconfigured signer never listens.
 * </para>
 *
 * <para>
 * <b>Secrets are files, not variables.</b> The seed and the two signing keys
 * are Docker secrets (`*_FILE` paths, default `/run/secrets/...`). Since
 * T171a so are the internal key and the webhook secret (config/sharedSecrets.ts
 * — the variables only under NODE_ENV=development|test); since T171b so are
 * the RPC URLs, which carry the provider's API key (config/providerCredentials.ts).
 * </para>
 */

export class ConfigError extends SidecarError {
  constructor(code: string, message: string) {
    super(message, code, false);
    this.name = 'ConfigError';
  }
}

export interface RpcProviderSettings {
  /** Label used in logs and metrics — never the URL, which carries the API key. */
  readonly name: string;
  readonly url: string;
  /** Widest `eth_getLogs` block range the provider accepts (08 §3.7.4: Alchemy Free 10, Chainstack Developer 100). */
  readonly maxBlockRange: number;
  /** Most addresses (or topic values) in one search position (08 §3.7.4: 1,000, geth's LogQueryLimit). */
  readonly maxAddressesPerQuery: number;
}

export interface EthereumServiceConfig {
  readonly port: number;
  readonly nodeEnv: string;
  readonly internalKey: string;
  /** HMAC secret for webhooks to the backend (05 §3.3a). Read now, used from T151 on; '' = not set. */
  readonly webhookHmacKey: string;
  /** T171a — where the two shared secrets came from (logged at startup; never a value). */
  readonly sharedSecretSources: {
    readonly internalKey: SharedSecretSource;
    readonly webhookSecret: SharedSecretSource;
  };
  /** T171b — where the two RPC URLs came from (logged at startup; never a value). */
  readonly credentialSources: {
    readonly rpcPrimaryUrl: SharedSecretSource;
    readonly rpcBackupUrl: SharedSecretSource;
  };
  readonly backendUrl: string;
  readonly chain: EthereumChainName;
  readonly chainId: number;
  /** BIP-39 phrase of the Ethereum seed (K7). Never logged. */
  readonly hdMnemonic: string;
  /** Hot wallet signing key (payout, cold transfer — T152), or null while not provisioned. */
  readonly hotWalletKey: string | null;
  /** Fuel wallet signing key (gas top-ups — T153), or null while not provisioned. */
  readonly fuelWalletKey: string | null;
  /** Canonical (lowercase) — same value the backend reads (ETHEREUM_HOT_WALLET_ADDRESS). */
  readonly hotWalletAddress: string | null;
  readonly coldWalletAddress: string | null;
  /** Canonical token contracts; '' = not configured (a testnet without T159's USDT copy yet). */
  readonly tokenContracts: { readonly USDT: string; readonly USDC: string };
  readonly rpc: {
    readonly providers: readonly RpcProviderSettings[];
    readonly timeoutMs: number;
    readonly failoverCooldownMs: number;
  };
  readonly finality: {
    /** How often the finalized head is read (08 §3.7.4: 30 s). */
    readonly pollIntervalMs: number;
    /** Finalized block older than this → unhealthy and alarm (08 §3.7.8: 30 min). */
    readonly stallThresholdSeconds: number;
  };
  /** Outbound sends (T152 — 08 §3.7.6, §3.7.7). */
  readonly transfers: {
    /** Durable journal of signed transactions (a Docker volume); the service does not start without it. */
    readonly journalDir: string;
    /** Raw USDT units; null = not configured → payouts / refunds refused (fail closed). */
    readonly maxSingleTransferUnits: bigint | null;
    /** Raw USDT units; null = not configured → payouts refused (fail closed). */
    readonly maxDailyOutflowUnits: bigint | null;
    /** T172b — raw USDT units; null = not configured → deposit refunds wait (fail closed). */
    readonly maxDailyDepositRefundUnits: bigint | null;
    /** Fuel caps in wei (T153 sends fuel; the signer enforces them); null = fuel refused. */
    readonly fuelMaxSingleWei: bigint | null;
    readonly fuelMaxDailyWei: bigint | null;
    /** Wait that raises the fee-cap alarm (08 §3.7.7: 3 h). */
    readonly waitAlarmSeconds: number;
    /** Keeper cadence: re-broadcast, fee bump, finality, conflict check. */
    readonly keeperIntervalMs: number;
    /** A head-of-line send not mined after this long is re-signed with higher fees. */
    readonly bumpAfterSeconds: number;
    /**
     * Operator acknowledgements of nonces the journal does not hold
     * (`ETHEREUM_JOURNAL_ACKNOWLEDGED_NONCES` = `0xaddr:N[,0xaddr:N]`):
     * canonical address → nonce up to which the chain is accounted for. Empty
     * by default; set only by the DEPLOY_RUNBOOK §D journal-behind-chain step.
     */
    readonly journalAcknowledgedNonces: ReadonlyMap<string, number>;
  };
  /**
   * T153 — ETH floors of the two gas-paying wallets (08 §3.7.5, T142: 0.06
   * each) and how often they are read; alert `ethereum-wallet-eth-low`.
   * Parity with the backend's `blockchain.ethereum.{fuel,hot}_wallet_eth_balance_minimum`
   * (DEPLOY_RUNBOOK §D).
   */
  readonly walletBalances: {
    readonly fuelFloorWei: bigint;
    readonly hotFloorWei: bigint;
    readonly intervalMs: number;
  };
  /** T151 — the payment monitor (08 §3.7.4). */
  readonly monitor: {
    /** How often the monitor looks for new finalized blocks (it reads the FinalityTracker's head). */
    readonly tickIntervalMs: number;
    /** Blocks a re-armed / possibly funded deposit is read back (7,200 ≈ 24 h). */
    readonly restartLookbackBlocks: number;
    /** Deposits registered this long after start are treated as re-armed by the backend's reconciler. */
    readonly rearmWindowMs: number;
    /** Most past blocks read back per tick (bounds a restart's catch-up burst). */
    readonly catchUpBlocksPerTick: number;
  };
  /** T151 — balance reconciliation (08 §3.7.4 "Bakiye mutabakatı"). */
  readonly reconciliation: {
    readonly intervalMs: number;
    /** Compute units per second the paced reads may spend (Alchemy Free allows 300). */
    readonly cuPerSecond: number;
    /** Older finalized head → round skipped: state that deep may need archive access (25 min). */
    readonly maxFinalizedAgeSeconds: number;
  };
  /** T151 — how often USDT's fee / pause / deprecation switches are re-read (08 §3.7.1). */
  readonly usdtStatusIntervalMs: number;
  /** T180 (08 §11.7) — the primary provider's monthly plan in compute units; the quota alarms compare with it. */
  readonly rpcMonthlyCuBudget: number;
  readonly shutdownTimeoutMs: number;
}

/** Default journal location — the `ethereum_tx_journal` volume in docker-compose.yml. */
export const DEFAULT_TX_JOURNAL_DIR = '/var/lib/skinora-ethereum/tx-journal';

/** T153 — the wallets' ETH floor (T142: 0.06 ETH). */
export const DEFAULT_WALLET_ETH_FLOOR = '0.06';

/** An ETH amount with a default (a floor, not a cap: unset takes the default). */
function ethAmount(env: Env, name: string, fallback: string): bigint {
  return limit(env, name, 18) ?? (parseLimit(fallback, 18) as bigint);
}

function limit(env: Env, name: string, decimals: number): bigint | null {
  const raw = value(env, name);
  if (raw === '') return null;
  const parsed = parseLimit(raw, decimals);
  if (parsed === null) {
    throw new ConfigError(
      'INVALID_CONFIG',
      `${name} must be a positive decimal with at most ${decimals} fraction digits, got "${raw}".`,
    );
  }
  return parsed;
}

export const DEFAULT_SECRET_PATHS = {
  hdMnemonic: '/run/secrets/ethereum_hd_mnemonic',
  hotWalletKey: '/run/secrets/ethereum_hot_wallet_private_key',
  fuelWalletKey: '/run/secrets/ethereum_fuel_wallet_private_key',
} as const;

/** Internal key length floor — the runbook's `openssl rand -hex 32` is 64 characters. */
export const MIN_INTERNAL_KEY_LENGTH = 32;

type Env = Readonly<Record<string, string | undefined>>;
type MountedFileReader = (path: string) => string | null;

function value(env: Env, name: string): string {
  return (env[name] ?? '').trim();
}

function positiveInt(env: Env, name: string, fallback: number): number {
  const raw = value(env, name);
  if (raw === '') return fallback;
  if (!/^\d+$/.test(raw) || Number(raw) <= 0) {
    throw new ConfigError(
      'INVALID_CONFIG',
      `${name} must be a positive whole number, got "${raw}".`,
    );
  }
  return Number(raw);
}

/** PORT: 0..65535 (0 = any free port, used by the startup tests). */
/** `0xaddr:N[,0xaddr:N]` → canonical address → N. Malformed refuses to start. */
function acknowledgedNonces(env: Env, name: string): ReadonlyMap<string, number> {
  const raw = value(env, name);
  const out = new Map<string, number>();
  if (raw === '') return out;
  for (const part of raw.split(',')) {
    const match = /^\s*(0x[0-9a-fA-F]{40}):(\d{1,15})\s*$/.exec(part);
    if (!match || checksummedEvmAddress(match[1]) === null) {
      throw new ConfigError(
        'INVALID_CONFIG',
        `${name} must be a comma-separated list of 0xaddress:nonce, got "${part.trim()}".`,
      );
    }
    const address = canonicalAddress(match[1]);
    if (out.has(address)) {
      throw new ConfigError('INVALID_CONFIG', `${name} names ${address} twice.`);
    }
    out.set(address, Number(match[2]));
  }
  return out;
}

function listenPort(env: Env): number {
  const raw = value(env, 'PORT');
  if (raw === '') return 5300;
  if (!/^\d+$/.test(raw) || Number(raw) > 65535) {
    throw new ConfigError('INVALID_CONFIG', `PORT must be a port number, got "${raw}".`);
  }
  return Number(raw);
}

function optionalAddress(env: Env, name: string): string | null {
  const raw = value(env, name);
  if (raw === '') return null;
  if (checksummedEvmAddress(raw) === null) {
    throw new ConfigError(
      'INVALID_CONFIG',
      `${name} is not an Ethereum address (0x + 40 hex; mixed case must carry a valid EIP-55 checksum).`,
    );
  }
  return canonicalAddress(raw);
}

function providerFrom(
  env: Env,
  prefix: 'PRIMARY' | 'BACKUP',
  url: string,
  defaults: { maxBlockRange: number },
) {
  if (url === '') return null;
  let parsed: URL;
  try {
    parsed = new URL(url);
  } catch {
    // The URL itself is not echoed: provider URLs carry the API key.
    throw new ConfigError('INVALID_CONFIG', `ETHEREUM_RPC_${prefix}_URL is not a URL.`);
  }
  if (parsed.protocol !== 'https:' && parsed.protocol !== 'http:') {
    throw new ConfigError('INVALID_CONFIG', `ETHEREUM_RPC_${prefix}_URL must be http(s).`);
  }
  const settings: RpcProviderSettings = {
    name: value(env, `ETHEREUM_RPC_${prefix}_NAME`) || prefix.toLowerCase(),
    url,
    maxBlockRange: positiveInt(
      env,
      `ETHEREUM_RPC_${prefix}_MAX_BLOCK_RANGE`,
      defaults.maxBlockRange,
    ),
    maxAddressesPerQuery: positiveInt(env, `ETHEREUM_RPC_${prefix}_MAX_ADDRESSES`, 1000),
  };
  return settings;
}

function signingKey(raw: string | null, name: string): string | null {
  if (raw === null) return null;
  const hex = raw.startsWith('0x') || raw.startsWith('0X') ? raw.slice(2) : raw;
  if (!/^[0-9a-fA-F]{64}$/.test(hex)) {
    // The value is never echoed — only that it is malformed.
    throw new ConfigError('INVALID_SIGNING_KEY', `${name} is not a 32-byte hex private key.`);
  }
  return '0x' + hex.toLowerCase();
}

/**
 * T163 — a secret that exists but is not a readable file stops the service
 * with a code that says so. The usual cause is measured (Docker Desktop +
 * Compose v5.1.0, 2026-10-21): compose starts a service whose secret SOURCE
 * file is missing and Docker creates an empty directory at the mount point —
 * before T163 that surfaced as an anonymous STARTUP_FAILED.
 */
function readMountedSecret(
  readMounted: MountedFileReader,
  path: string,
  label: string,
): string | null {
  try {
    return readMounted(path);
  } catch {
    throw new ConfigError(
      'SECRET_UNREADABLE',
      `${label} ${path} exists but cannot be read as a file. A missing source file makes Docker create a DIRECTORY at the mount point — create the file (secrets/README.md) and remove the directory.`,
    );
  }
}

export function loadConfig(
  env: Env,
  readMounted: MountedFileReader = readSecretFile,
): EthereumServiceConfig {
  // T171a — both shared secrets from their Docker secret files (the same files
  // the backend reads); the variables only under NODE_ENV=development|test.
  const fail = (code: string, message: string) => new ConfigError(code, message);
  const internal = resolveSharedSecret(INTERNAL_KEY_SPEC, env, readMounted, fail);
  const webhook = resolveSharedSecret(WEBHOOK_SECRET_SPEC, env, readMounted, fail);

  const internalKey = internal.value;
  if (internalKey === '') {
    throw new ConfigError(
      'INTERNAL_KEY_MISSING',
      `The internal key is not set (${internal.path}; INTERNAL_KEY only in development) — the Ethereum service does not start without it (05 §3.4, 08 §3.7.2).`,
    );
  }
  if (internalKey.length < MIN_INTERNAL_KEY_LENGTH) {
    throw new ConfigError(
      'INTERNAL_KEY_TOO_SHORT',
      `The internal key must be at least ${MIN_INTERNAL_KEY_LENGTH} characters (openssl rand -hex 32).`,
    );
  }
  // The webhook secret may be absent (payments are then not reported and
  // /health says acceptsPayments=false, T151); when set it carries the same
  // 32-character floor as the internal key.
  if (webhook.value !== '' && webhook.value.length < MIN_INTERNAL_KEY_LENGTH) {
    throw new ConfigError(
      'WEBHOOK_SECRET_TOO_SHORT',
      `The webhook secret must be at least ${MIN_INTERNAL_KEY_LENGTH} characters (openssl rand -hex 32).`,
    );
  }

  const chainRaw = value(env, 'ETHEREUM_NETWORK') || 'sepolia';
  if (!(chainRaw in ETHEREUM_CHAINS)) {
    throw new ConfigError(
      'INVALID_CONFIG',
      `ETHEREUM_NETWORK must be one of ${Object.keys(ETHEREUM_CHAINS).join(', ')}, got "${chainRaw}".`,
    );
  }
  const chain = chainRaw as EthereumChainName;

  const mnemonicPath = value(env, 'ETHEREUM_HD_MNEMONIC_FILE') || DEFAULT_SECRET_PATHS.hdMnemonic;
  const hdMnemonic = readMountedSecret(readMounted, mnemonicPath, 'The Ethereum seed secret');
  if (hdMnemonic === null) {
    throw new ConfigError(
      'HD_WALLET_NOT_CONFIGURED',
      `The Ethereum seed secret is missing or empty (${mnemonicPath}) — the service does not start without its own seed (11 §F8 K7).`,
    );
  }

  const hotWalletKey = signingKey(
    readMountedSecret(
      readMounted,
      value(env, 'ETHEREUM_HOT_WALLET_PRIVATE_KEY_FILE') || DEFAULT_SECRET_PATHS.hotWalletKey,
      'The hot wallet key secret',
    ),
    'The hot wallet key secret',
  );
  const fuelWalletKey = signingKey(
    readMountedSecret(
      readMounted,
      value(env, 'ETHEREUM_FUEL_WALLET_PRIVATE_KEY_FILE') || DEFAULT_SECRET_PATHS.fuelWalletKey,
      'The fuel wallet key secret',
    ),
    'The fuel wallet key secret',
  );

  // T171b — the URLs carry the provider's API key: Docker secret files, the
  // variables only under NODE_ENV=development|test.
  const primaryUrl = resolveCredential(RPC_PRIMARY_URL_SPEC, env, readMounted, fail);
  const backupUrl = resolveCredential(RPC_BACKUP_URL_SPEC, env, readMounted, fail);
  const primary = providerFrom(env, 'PRIMARY', primaryUrl.value, { maxBlockRange: 10 });
  if (primary === null) {
    throw new ConfigError(
      'RPC_NOT_CONFIGURED',
      `The primary RPC URL is not set (${primaryUrl.path}; ETHEREUM_RPC_PRIMARY_URL only in development) — the service needs at least its primary RPC provider (08 §3.7.1).`,
    );
  }
  const backup = providerFrom(env, 'BACKUP', backupUrl.value, { maxBlockRange: 100 });
  if (backup !== null && backup.name === primary.name) {
    throw new ConfigError(
      'INVALID_CONFIG',
      'ETHEREUM_RPC_PRIMARY_NAME and ETHEREUM_RPC_BACKUP_NAME must differ (they label the metrics).',
    );
  }

  const usdt = optionalAddress(env, 'ETHEREUM_USDT_CONTRACT');
  const usdc = optionalAddress(env, 'ETHEREUM_USDC_CONTRACT');
  const onMainnet = chain === 'mainnet';
  const tokenContracts = {
    USDT: usdt ?? (onMainnet ? canonicalAddress(MAINNET_TOKEN_CONTRACTS.USDT) : ''),
    USDC: usdc ?? (onMainnet ? canonicalAddress(MAINNET_TOKEN_CONTRACTS.USDC) : ''),
  };

  return {
    port: listenPort(env),
    nodeEnv: value(env, 'NODE_ENV') || 'development',
    internalKey,
    webhookHmacKey: webhook.value,
    sharedSecretSources: { internalKey: internal.source, webhookSecret: webhook.source },
    credentialSources: { rpcPrimaryUrl: primaryUrl.source, rpcBackupUrl: backupUrl.source },
    backendUrl: value(env, 'BACKEND_URL') || 'http://skinora-backend:5000',
    chain,
    chainId: ETHEREUM_CHAINS[chain].chainId,
    hdMnemonic,
    hotWalletKey,
    fuelWalletKey,
    hotWalletAddress: optionalAddress(env, 'ETHEREUM_HOT_WALLET_ADDRESS'),
    coldWalletAddress: optionalAddress(env, 'ETHEREUM_COLD_WALLET_ADDRESS'),
    tokenContracts,
    rpc: {
      providers: backup ? [primary, backup] : [primary],
      timeoutMs: positiveInt(env, 'ETHEREUM_RPC_TIMEOUT_MS', 8000),
      failoverCooldownMs: positiveInt(env, 'ETHEREUM_RPC_FAILOVER_COOLDOWN_MS', 30_000),
    },
    finality: {
      pollIntervalMs: positiveInt(env, 'ETHEREUM_FINALIZED_POLL_INTERVAL_MS', 30_000),
      stallThresholdSeconds: positiveInt(env, 'ETHEREUM_FINALIZED_STALL_SECONDS', 1800),
    },
    transfers: {
      journalDir: value(env, 'ETHEREUM_TX_JOURNAL_DIR') || DEFAULT_TX_JOURNAL_DIR,
      maxSingleTransferUnits: limit(env, 'ETHEREUM_MAX_SINGLE_TRANSFER_USDT', TOKEN_DECIMALS),
      maxDailyOutflowUnits: limit(env, 'ETHEREUM_MAX_DAILY_OUTFLOW_USDT', TOKEN_DECIMALS),
      // T172b — the signer's 24-hour cap on refunds leaving deposits (proje
      // sahibi kararı 2026-10-23). Unset = every deposit refund waits.
      maxDailyDepositRefundUnits: limit(
        env,
        'ETHEREUM_DEPOSIT_REFUND_DAILY_LIMIT_USDT',
        TOKEN_DECIMALS,
      ),
      fuelMaxSingleWei: limit(env, 'ETHEREUM_FUEL_MAX_SINGLE_ETH', 18),
      fuelMaxDailyWei: limit(env, 'ETHEREUM_FUEL_MAX_DAILY_ETH', 18),
      waitAlarmSeconds: positiveInt(env, 'ETHEREUM_FEE_CAP_WAIT_ALARM_SECONDS', 10_800),
      keeperIntervalMs: positiveInt(env, 'ETHEREUM_OUTGOING_KEEPER_INTERVAL_MS', 30_000),
      bumpAfterSeconds: positiveInt(env, 'ETHEREUM_FEE_BUMP_AFTER_SECONDS', 300),
      journalAcknowledgedNonces: acknowledgedNonces(env, 'ETHEREUM_JOURNAL_ACKNOWLEDGED_NONCES'),
    },
    walletBalances: {
      fuelFloorWei: ethAmount(env, 'ETHEREUM_FUEL_WALLET_MIN_ETH', DEFAULT_WALLET_ETH_FLOOR),
      hotFloorWei: ethAmount(env, 'ETHEREUM_HOT_WALLET_MIN_ETH', DEFAULT_WALLET_ETH_FLOOR),
      intervalMs: positiveInt(env, 'ETHEREUM_WALLET_BALANCE_INTERVAL_MS', 300_000),
    },
    monitor: {
      tickIntervalMs: positiveInt(env, 'ETHEREUM_MONITOR_TICK_MS', 15_000),
      restartLookbackBlocks: positiveInt(env, 'ETHEREUM_MONITOR_RESTART_LOOKBACK_BLOCKS', 7200),
      rearmWindowMs: positiveInt(env, 'ETHEREUM_MONITOR_REARM_WINDOW_MS', 300_000),
      catchUpBlocksPerTick: positiveInt(env, 'ETHEREUM_MONITOR_CATCH_UP_BLOCKS_PER_TICK', 500),
    },
    reconciliation: {
      // T180 — every 6 h (proje sahibi kararı, 2026-12-27): the free plan's
      // 30 M CU a month does not carry an hourly round (08 §11.6).
      intervalMs: positiveInt(env, 'ETHEREUM_RECONCILIATION_INTERVAL_MS', 21_600_000),
      cuPerSecond: positiveInt(env, 'ETHEREUM_RECONCILIATION_CU_PER_SECOND', 200),
      maxFinalizedAgeSeconds: positiveInt(
        env,
        'ETHEREUM_RECONCILIATION_MAX_FINALIZED_AGE_SECONDS',
        1500,
      ),
    },
    usdtStatusIntervalMs: positiveInt(env, 'ETHEREUM_USDT_STATUS_INTERVAL_MS', 600_000),
    rpcMonthlyCuBudget: positiveInt(env, 'ETHEREUM_RPC_MONTHLY_CU_BUDGET', 30_000_000),
    shutdownTimeoutMs: 10_000,
  };
}

/** Host of a provider URL — what logs may show (the path and query carry the API key). */
export function providerHost(url: string): string {
  try {
    return new URL(url).host;
  } catch {
    return '(invalid url)';
  }
}
