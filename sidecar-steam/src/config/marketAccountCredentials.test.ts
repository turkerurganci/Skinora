import { describe, expect, it } from 'vitest';
import {
  DEFAULT_MARKET_REFRESH_TOKEN_PATH,
  loadMarketAccountCredential,
} from './marketAccountCredentials.js';

/** T187 — the marketplace account's secret file. */
const NOW = new Date('2026-12-28T00:00:00Z');
const ACCOUNT = '76561198000000099';
const part = (v: unknown) => Buffer.from(JSON.stringify(v)).toString('base64url');
const token = (exp = 4_000_000_000) =>
  `${part({ typ: 'JWT' })}.${part({ sub: ACCOUNT, aud: ['web', 'derive'], exp })}.c2ln`;
const load = (
  file: string | null | Error,
  env: Record<string, string> = {},
  platformSteamId: string | null = null,
) => {
  const paths: string[] = [];
  const read = (path: string) => {
    paths.push(path);
    if (file instanceof Error) throw file;
    return file;
  };
  return { paths, result: loadMarketAccountCredential(env, platformSteamId, read, NOW) };
};

describe('loadMarketAccountCredential (T187)', () => {
  it('reads the token from its own secret file; the path can be overridden', () => {
    const { paths, result } = load(token());
    expect(paths).toEqual([DEFAULT_MARKET_REFRESH_TOKEN_PATH]);
    expect(result).toMatchObject({ status: 'configured', steamId: ACCOUNT, source: 'file' });
    expect(load(token(), { STEAM_MARKET_REFRESH_TOKEN_FILE: '/x' }).paths).toEqual(['/x']);
  });

  it('no file or an empty one: not configured', () => {
    expect(load(null).result).toEqual({ status: 'not_configured' });
  });

  it.each([
    ['a directory at the mount', new Error('EISDIR'), 'CREDENTIAL_UNREADABLE'],
    ['not a JWT', 'garbage', 'CREDENTIAL_INVALID'],
    ['an expired token', token(1_700_000_000), 'CREDENTIAL_INVALID'],
    ['an expiry that is no date', token(1e15), 'CREDENTIAL_INVALID'],
  ])('%s: unusable, never thrown; the reason names neither token nor account', (_l, file, code) => {
    const { result } = load(file);
    expect(result).toMatchObject({ status: 'unusable', reason: expect.stringContaining(code) });
    expect(JSON.stringify(result)).not.toContain(ACCOUNT);
    expect(JSON.stringify(result)).not.toContain(token(1_700_000_000));
  });

  it.each([
    ['not a JWT', 'garbage'],
    ['expired', token(1_700_000_000)],
    ['an expiry that is no date', token(1e15)],
  ])('%s: the reason names this account and its own login step', (_l, file) => {
    const { result } = load(file);
    const reason = result.status === 'unusable' ? result.reason : '';
    expect(reason).toContain('The marketplace refresh token');
    expect(reason).toContain('DEPLOY_RUNBOOK §Q.8');
    expect(reason).not.toMatch(/platform (refresh token|login tool|account)|Platform Steam/);
    if (file !== 'garbage') expect(reason).toContain('--out …/steam_market_refresh_token.txt');
  });

  it('refuses the platform account: marketplace reads must not use up its limit', () => {
    const { result } = load(token(), {}, ACCOUNT);
    expect(result.status).toBe('unusable');
    expect(JSON.stringify(result)).not.toContain(ACCOUNT);
  });

  it('a plain variable outside development, or the token given twice, throws', () => {
    const env = { STEAM_MARKET_REFRESH_TOKEN: token() };
    expect(() => load(null, env)).toThrow(/STEAM_MARKET_REFRESH_TOKEN is set/);
    expect(() => load(token(), { ...env, NODE_ENV: 'test' })).toThrow(/provided twice/);
    expect(load(null, { ...env, NODE_ENV: 'test' }).result).toMatchObject({ source: 'env' });
  });
});
