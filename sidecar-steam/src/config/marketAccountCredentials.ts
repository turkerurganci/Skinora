import { CredentialError } from './providerCredentials.js';
import {
  PlatformCredentialInvalidError,
  loadSteamRefreshToken,
  type PlatformRefreshToken,
  type RefreshTokenSpec,
} from './platformCredentials.js';
import { readSecretFile } from './secretFile.js';

/**
 * T187 — the refresh token of the marketplace's own Steam reading account
 * (08 §11.2). Same kind of token and same secret-file pattern as the platform
 * account's (platformCredentials.ts, DEPLOY_RUNBOOK §Q.8).
 *
 * The account is optional: without a usable token the marketplace reads
 * anonymously. A missing, empty, unreadable or invalid file therefore never
 * stops the service. A token in a plain variable outside development, or given
 * twice, does — that is a leaked or ambiguous secret, not a missing account.
 *
 * Neither the token nor the account's SteamID is put into a message.
 */
export const DEFAULT_MARKET_REFRESH_TOKEN_PATH = '/run/secrets/steam_market_refresh_token';

const MARKET_TOKEN: RefreshTokenSpec = {
  label: 'marketplace refresh token',
  variable: 'STEAM_MARKET_REFRESH_TOKEN',
  defaultPath: DEFAULT_MARKET_REFRESH_TOKEN_PATH,
  loginTool:
    'the login tool as the marketplace account (platformLogin.ts --out …/steam_market_refresh_token.txt)',
  runbook: 'DEPLOY_RUNBOOK §Q.8',
};

export interface ConfiguredMarketAccount {
  status: 'configured';
  refreshToken: string;
  /** Used only to keep the account from reading its own inventory. Never log it. */
  steamId: string;
  expiresAt: Date;
  source: 'file' | 'env';
}

export type MarketAccountCredential =
  | ConfiguredMarketAccount
  | { status: 'not_configured' }
  | { status: 'unusable'; reason: string };

/** `platformSteamId` — the platform account, which must not be used here as well. */
export function loadMarketAccountCredential(
  env: Readonly<Record<string, string | undefined>>,
  platformSteamId: string | null,
  readFile: (path: string) => string | null = readSecretFile,
  now: Date = new Date(),
): MarketAccountCredential {
  let token: PlatformRefreshToken;
  try {
    token = loadSteamRefreshToken(MARKET_TOKEN, env, readFile, now);
    // An `exp` beyond the range of a Date passes the expiry check there.
    if (token.configured && Number.isNaN(token.expiresAt.getTime())) {
      throw new PlatformCredentialInvalidError(
        `The ${MARKET_TOKEN.label} carries an impossible expiry (exp) — log in again with ${MARKET_TOKEN.loginTool} (${MARKET_TOKEN.runbook}).`,
      );
    }
  } catch (err) {
    if (
      err instanceof PlatformCredentialInvalidError ||
      (err instanceof CredentialError && err.code === 'CREDENTIAL_UNREADABLE')
    ) {
      return { status: 'unusable', reason: `${err.code}: ${err.message}` };
    }
    throw err;
  }
  if (!token.configured) return { status: 'not_configured' };
  if (token.steamId === platformSteamId) {
    return {
      status: 'unusable',
      reason:
        'the token belongs to the platform account; marketplace reads must not use up its limit',
    };
  }
  const { refreshToken, steamId, expiresAt, source } = token;
  return { status: 'configured', refreshToken, steamId, expiresAt, source };
}
