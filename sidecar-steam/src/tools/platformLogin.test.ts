import { mkdtempSync, readFileSync, readdirSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { afterAll, describe, expect, it } from 'vitest';
import { PlatformCredentialInvalidError } from '../config/platformCredentials.js';
import { parseArgs, writeTokenFile } from './platformLogin.js';

/**
 * T172g — the one-off login tool (plan §1). Only its pure parts are tested: it
 * is never run here (no Steam login, no terminal). Importing it must not start
 * a login (`require.main === module` guard).
 */
const dir = mkdtempSync(join(tmpdir(), 'platform-login-'));
afterAll(() => rmSync(dir, { recursive: true, force: true }));

function jwt(payload: Record<string, unknown>): string {
  const part = (v: unknown) => Buffer.from(JSON.stringify(v)).toString('base64url');
  return `${part({ typ: 'JWT' })}.${part(payload)}.c2ln`;
}

describe('platformLogin tool (T172g)', () => {
  it('needs --out; --qr is optional; anything else is refused', () => {
    expect(parseArgs(['--out', '/out/token.txt'])).toEqual({ out: '/out/token.txt', qr: false });
    expect(parseArgs(['--qr', '--out', 'x'])).toEqual({ out: 'x', qr: true });
    expect(() => parseArgs([])).toThrow(/Usage/);
    expect(() => parseArgs(['--password', 'x', '--out', 'y'])).toThrow(/Unknown argument/);
  });

  it('writes the token alone (no newline, no temp file left) and returns only the claims', () => {
    const token = jwt({
      sub: '76561198592067949',
      aud: ['web', 'renew', 'derive'],
      exp: Math.floor(Date.now() / 1000) + 86_400,
    });
    const out = join(dir, 'steam_platform_refresh_token.txt');
    const claims = writeTokenFile(out, token);
    expect(readFileSync(out, 'utf8')).toBe(token);
    expect(claims.steamId).toBe('76561198592067949');
    expect(readdirSync(dir)).toEqual(['steam_platform_refresh_token.txt']);
  });

  it('refuses to write a token the service would refuse (e.g. a MobileApp token)', () => {
    const out = join(dir, 'refused.txt');
    expect(() =>
      writeTokenFile(
        out,
        jwt({ sub: '76561198592067949', aud: ['mobile', 'derive'], exp: 4_000_000_000 }),
      ),
    ).toThrow(PlatformCredentialInvalidError);
    expect(readdirSync(dir)).not.toContain('refused.txt');
  });
});
