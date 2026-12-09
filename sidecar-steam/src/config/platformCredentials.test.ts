import { describe, expect, it } from 'vitest';
import { CredentialError } from './providerCredentials.js';
import {
  DEFAULT_PLATFORM_REFRESH_TOKEN_PATH,
  PlatformCredentialInvalidError,
  loadPlatformRefreshToken,
  readRefreshTokenClaims,
} from './platformCredentials.js';

/**
 * T172g — the platform account's refresh token comes from its Docker secret
 * file (plan §1, config/providerCredentials.ts pattern). No real token is used:
 * the JWTs below are built here, unsigned.
 */
const NOW = new Date('2026-12-09T00:00:00Z');
const PLATFORM_STEAM_ID = '76561198592067949';

function jwt(payload: Record<string, unknown>): string {
  const part = (v: unknown) => Buffer.from(JSON.stringify(v)).toString('base64url');
  return `${part({ typ: 'JWT', alg: 'EdDSA' })}.${part(payload)}.c2lnbmF0dXJl`;
}

const VALID = jwt({
  iss: 'steam',
  sub: PLATFORM_STEAM_ID,
  aud: ['web', 'renew', 'derive'],
  exp: Math.floor(NOW.getTime() / 1000) + 200 * 86_400,
});

type Files = Record<string, string | null | Error>;
function reader(files: Files) {
  return (path: string): string | null => {
    const entry = files[path];
    if (entry instanceof Error) throw entry;
    return entry ?? null;
  };
}
const MOUNTED: Files = { [DEFAULT_PLATFORM_REFRESH_TOKEN_PATH]: VALID };

function refusal(fn: () => unknown): CredentialError {
  try {
    fn();
  } catch (err) {
    expect(err).toBeInstanceOf(CredentialError);
    return err as CredentialError;
  }
  throw new Error('expected a refusal');
}

describe('loadPlatformRefreshToken (T172g)', () => {
  it('reads the token from /run/secrets/steam_platform_refresh_token', () => {
    expect(DEFAULT_PLATFORM_REFRESH_TOKEN_PATH).toBe('/run/secrets/steam_platform_refresh_token');
    const loaded = loadPlatformRefreshToken({ NODE_ENV: 'production' }, reader(MOUNTED), NOW);
    expect(loaded.configured).toBe(true);
    if (!loaded.configured) return;
    expect(loaded.refreshToken).toBe(VALID);
    expect(loaded.source).toBe('file');
    expect(loaded.steamId).toBe(PLATFORM_STEAM_ID);
    expect(loaded.expiresAt.getTime()).toBe(NOW.getTime() + 200 * 86_400_000);
  });

  it('honours STEAM_PLATFORM_REFRESH_TOKEN_FILE', () => {
    const loaded = loadPlatformRefreshToken(
      { NODE_ENV: 'production', STEAM_PLATFORM_REFRESH_TOKEN_FILE: '/elsewhere/token' },
      reader({ '/elsewhere/token': VALID }),
      NOW,
    );
    expect(loaded.configured && loaded.path).toBe('/elsewhere/token');
  });

  it('no file (or an empty one) is NOT an error — the session is not configured (K6)', () => {
    const cases: Files[] = [{}, { [DEFAULT_PLATFORM_REFRESH_TOKEN_PATH]: null }];
    for (const files of cases) {
      const loaded = loadPlatformRefreshToken({ NODE_ENV: 'production' }, reader(files), NOW);
      expect(loaded).toEqual({
        configured: false,
        source: 'none',
        path: DEFAULT_PLATFORM_REFRESH_TOKEN_PATH,
      });
    }
  });

  it.each(['development', 'test'])('reads the variable when NODE_ENV=%s', (nodeEnv) => {
    const loaded = loadPlatformRefreshToken(
      { NODE_ENV: nodeEnv, STEAM_PLATFORM_REFRESH_TOKEN: VALID },
      reader({}),
      NOW,
    );
    expect(loaded.configured && loaded.source).toBe('env');
  });

  it.each(['production', 'staging', '', undefined, 'Development'])(
    'refuses the variable when NODE_ENV is %j, without echoing it',
    (nodeEnv) => {
      const err = refusal(() =>
        loadPlatformRefreshToken(
          { NODE_ENV: nodeEnv, STEAM_PLATFORM_REFRESH_TOKEN: VALID },
          reader({}),
          NOW,
        ),
      );
      expect(err.code).toBe('CREDENTIAL_IN_ENV');
      expect(err.message).not.toContain(VALID);
    },
  );

  it('file and variable together → CREDENTIAL_AMBIGUOUS', () => {
    const err = refusal(() =>
      loadPlatformRefreshToken(
        { NODE_ENV: 'development', STEAM_PLATFORM_REFRESH_TOKEN: VALID },
        reader(MOUNTED),
        NOW,
      ),
    );
    expect(err.code).toBe('CREDENTIAL_AMBIGUOUS');
    expect(err.message).not.toContain(VALID);
  });

  it('a mount that cannot be read (Docker directory) → CREDENTIAL_UNREADABLE', () => {
    const err = refusal(() =>
      loadPlatformRefreshToken(
        { NODE_ENV: 'production' },
        reader({ [DEFAULT_PLATFORM_REFRESH_TOKEN_PATH]: new Error('EISDIR') }),
        NOW,
      ),
    );
    expect(err.code).toBe('CREDENTIAL_UNREADABLE');
    expect(err).not.toBeInstanceOf(PlatformCredentialInvalidError);
  });

  it.each([
    ['not a JWT', 'not-a-jwt'],
    ['two parts', 'a.b'],
    ['payload not JSON', 'eyJ0eXAiOiJKV1QifQ.bm90LWpzb24.c2ln'],
    [
      'a MobileApp token (no "web")',
      jwt({ sub: PLATFORM_STEAM_ID, aud: ['mobile', 'renew', 'derive'], exp: 4_000_000_000 }),
    ],
    [
      'an access token (no "derive")',
      jwt({ sub: PLATFORM_STEAM_ID, aud: ['web'], exp: 4_000_000_000 }),
    ],
    ['no SteamID subject', jwt({ sub: 'x', aud: ['web', 'derive'], exp: 4_000_000_000 })],
    ['no exp', jwt({ sub: PLATFORM_STEAM_ID, aud: ['web', 'derive'] })],
    [
      'an expired token',
      jwt({
        sub: PLATFORM_STEAM_ID,
        aud: ['web', 'derive'],
        exp: Math.floor(NOW.getTime() / 1000) - 1,
      }),
    ],
  ])('%s → CREDENTIAL_INVALID, without echoing it', (_label, token) => {
    const err = refusal(() =>
      loadPlatformRefreshToken(
        { NODE_ENV: 'production' },
        reader({ [DEFAULT_PLATFORM_REFRESH_TOKEN_PATH]: token }),
        NOW,
      ),
    );
    expect(err).toBeInstanceOf(PlatformCredentialInvalidError);
    expect(err.code).toBe('CREDENTIAL_INVALID');
    if (token.length > 20) expect(err.message).not.toContain(token);
  });

  it('readRefreshTokenClaims accepts a single-string audience only when it is complete', () => {
    expect(() =>
      readRefreshTokenClaims(jwt({ sub: PLATFORM_STEAM_ID, aud: 'web', exp: 4_000_000_000 }), NOW),
    ).toThrow(PlatformCredentialInvalidError);
  });
});
