import { readSecretFile } from './secretFile.js';
import { envSecretsAllowed } from './sharedSecrets.js';
import { CredentialError } from './providerCredentials.js';

/**
 * T172g — the platform Steam account's refresh token (plan §1, owner decision
 * K1: a `WebBrowser` refresh token from steam-session; no password and no
 * mobile-authenticator secret is ever stored). Same pattern as
 * config/providerCredentials.ts (T171b, DEPLOY_RUNBOOK §L.9).
 *
 * <para>
 * <b>The token</b> is the Docker secret file `steam_platform_refresh_token`,
 * mounted ONLY into this service. `STEAM_PLATFORM_REFRESH_TOKEN_FILE`
 * overrides the path. The `STEAM_PLATFORM_REFRESH_TOKEN` variable is read only
 * when `NODE_ENV` is exactly `development` or `test`; anywhere else it stops the
 * service (`CREDENTIAL_IN_ENV`). File and variable together:
 * `CREDENTIAL_AMBIGUOUS`. A path that exists but is not a readable file:
 * `CREDENTIAL_UNREADABLE`.
 * </para>
 *
 * <para>
 * <b>Missing or empty file = not configured</b> (owner decision K6): the
 * service starts, the partner-inventory route answers 503
 * `PLATFORM_SESSION_NOT_CONFIGURED`, `/health` reports `degraded`. Everything
 * else the service does (seller-side inventory reads, trade-hold, limited
 * account) keeps working.
 * </para>
 *
 * <para>
 * <b>Format.</b> Steam's refresh token is a JWT whose `aud` lists the platform
 * audience (`web` for WebBrowser — steam-session README
 * "EAuthTokenPlatformType") and `derive` (what steam-session itself uses to
 * tell a refresh token from an access token — `LoginSession.refreshToken`
 * setter). Not a JWT, no `web` / `derive` audience, no SteamID subject or an
 * `exp` in the past: {@link PlatformCredentialInvalidError}
 * (`CREDENTIAL_INVALID`). The JWT signature is NOT checked here (Steam checks
 * it); this is a deployment sanity check, not authentication.
 * </para>
 *
 * <para><b>Never echoed.</b> Messages carry names, paths and sources only —
 * never the token or any part of it.</para>
 */

export const DEFAULT_PLATFORM_REFRESH_TOKEN_PATH = '/run/secrets/steam_platform_refresh_token';

/** SteamID64 of an individual account (the token's `sub`). */
const STEAM_ID64 = /^7656119[0-9]{10}$/;

/**
 * `CREDENTIAL_INVALID` for the platform token. A subclass so the entry point
 * can tell it apart: an invalid / expired token does NOT stop the service
 * (K6 — a token that expired while the container was down must not take the
 * seller-side reads with it); the session starts `down` instead.
 */
export class PlatformCredentialInvalidError extends CredentialError {
  constructor(message: string) {
    super('CREDENTIAL_INVALID', message);
    this.name = 'PlatformCredentialInvalidError';
  }
}

export type PlatformTokenSource = 'file' | 'env';

export type PlatformRefreshToken =
  | { readonly configured: false; readonly source: 'none'; readonly path: string }
  | {
      readonly configured: true;
      /** The token itself. Never log it. */
      readonly refreshToken: string;
      readonly source: PlatformTokenSource;
      readonly path: string;
      /** The platform account (the token's `sub`) — not a secret. */
      readonly steamId: string;
      /** The token's `exp`. */
      readonly expiresAt: Date;
    };

type Env = Readonly<Record<string, string | undefined>>;
type MountedFileReader = (path: string) => string | null;

interface TokenClaims {
  steamId: string;
  expiresAt: Date;
}

/**
 * The claims of a Steam refresh token, or a {@link PlatformCredentialInvalidError}.
 * Exported for the session (which re-checks `exp` while running) and tests.
 * `spec` names the account and its login in the messages.
 */
export function readRefreshTokenClaims(
  token: string,
  now: Date,
  spec: RefreshTokenSpec = PLATFORM_TOKEN,
): TokenClaims {
  const { label, loginTool, runbook } = spec;
  const parts = token.split('.');
  if (parts.length !== 3 || parts.some((p) => p.length === 0)) {
    throw new PlatformCredentialInvalidError(
      `The ${label} is not a JWT (three dot-separated parts) — run the login tool again (${runbook}).`,
    );
  }
  let payload: unknown;
  try {
    payload = JSON.parse(Buffer.from(parts[1], 'base64url').toString('utf8'));
  } catch {
    throw new PlatformCredentialInvalidError(`The ${label} payload is not JSON (not shown).`);
  }
  if (payload === null || typeof payload !== 'object') {
    throw new PlatformCredentialInvalidError(`The ${label} payload is not an object.`);
  }
  const claims = payload as { aud?: unknown; exp?: unknown; sub?: unknown };
  const aud = Array.isArray(claims.aud)
    ? claims.aud
    : typeof claims.aud === 'string'
      ? [claims.aud]
      : [];
  if (!aud.includes('web')) {
    throw new PlatformCredentialInvalidError(
      `The ${label} is not a WebBrowser token (audience "web" missing) — log in with ${loginTool}, which asks for a WebBrowser token.`,
    );
  }
  if (!aud.includes('derive')) {
    throw new PlatformCredentialInvalidError(
      `The ${label.replace(' refresh', '')} is an access token, not a refresh token (audience "derive" missing).`,
    );
  }
  if (typeof claims.sub !== 'string' || !STEAM_ID64.test(claims.sub)) {
    throw new PlatformCredentialInvalidError(`The ${label} carries no SteamID64 subject.`);
  }
  if (typeof claims.exp !== 'number' || !Number.isFinite(claims.exp)) {
    throw new PlatformCredentialInvalidError(`The ${label} carries no expiry (exp).`);
  }
  const expiresAt = new Date(claims.exp * 1000);
  if (expiresAt.getTime() <= now.getTime()) {
    throw new PlatformCredentialInvalidError(
      `The ${label} expired at ${expiresAt.toISOString()} — log in again with ${loginTool} (${runbook}).`,
    );
  }
  return { steamId: claims.sub, expiresAt };
}

/** Where one account's refresh token comes from, and what messages call it. */
export interface RefreshTokenSpec {
  readonly label: string;
  /** The development-only variable; `<variable>_FILE` overrides the path. */
  readonly variable: string;
  readonly defaultPath: string;
  /** How a message names the login tool, and the runbook section to follow. */
  readonly loginTool: string;
  readonly runbook: string;
}

const PLATFORM_TOKEN: RefreshTokenSpec = {
  label: 'platform refresh token',
  variable: 'STEAM_PLATFORM_REFRESH_TOKEN',
  defaultPath: DEFAULT_PLATFORM_REFRESH_TOKEN_PATH,
  loginTool: 'the platform login tool',
  runbook: 'DEPLOY_RUNBOOK "Platform Steam hesabı"',
};

/** Reads the platform refresh token. Throws a {@link CredentialError}. */
export function loadPlatformRefreshToken(
  env: Env,
  readFile: MountedFileReader = readSecretFile,
  now: Date = new Date(),
): PlatformRefreshToken {
  return loadSteamRefreshToken(PLATFORM_TOKEN, env, readFile, now);
}

/** The same rules for any reading account (T187: marketAccountCredentials.ts). */
export function loadSteamRefreshToken(
  spec: RefreshTokenSpec,
  env: Env,
  readFile: MountedFileReader,
  now: Date,
): PlatformRefreshToken {
  const { label, variable } = spec;
  const path = (env[`${variable}_FILE`] ?? '').trim() || spec.defaultPath;
  const fromEnv = (env[variable] ?? '').trim();
  if (fromEnv !== '' && !envSecretsAllowed(env.NODE_ENV)) {
    throw new CredentialError(
      'CREDENTIAL_IN_ENV',
      `${variable} is set as an environment variable. Outside development ` +
        `(NODE_ENV=development|test) the ${label} is read only from its Docker ` +
        `secret file (${path}) — remove the variable (DEPLOY_RUNBOOK §L.9).`,
    );
  }
  let fromFile: string | null;
  try {
    fromFile = readFile(path);
  } catch {
    throw new CredentialError(
      'CREDENTIAL_UNREADABLE',
      `The ${label} secret ${path} exists but cannot be read as a file. A missing ` +
        `source file makes Docker create a DIRECTORY at the mount point — create the file ` +
        `(secrets/README.md) and remove the directory.`,
    );
  }
  if (fromFile !== null && fromEnv !== '') {
    throw new CredentialError(
      'CREDENTIAL_AMBIGUOUS',
      `The ${label} is provided twice (${path} and ${variable}) — keep one.`,
    );
  }
  const token = fromFile ?? fromEnv;
  if (token === '') return { configured: false, source: 'none', path };
  const claims = readRefreshTokenClaims(token, now, spec);
  return {
    configured: true,
    refreshToken: token,
    source: fromFile !== null ? 'file' : 'env',
    path,
    steamId: claims.steamId,
    expiresAt: claims.expiresAt,
  };
}
