import { readFileSync, readdirSync, statSync } from 'node:fs';
import { join, relative, resolve } from 'node:path';
import { describe, expect, it } from 'vitest';

/**
 * T172g — acceptance criterion 2 / plan §2 "Teklif gönderme yolunun
 * olmadığının testi" (2) and (3): no code path sends, creates or cancels a
 * trade offer, and the session cookies never reach the `steamcommunity`
 * library (which has write methods — removed from the dependencies in T224,
 * and forbidden here so that it does not come back).
 *
 * Static: the production sources (`src/**` without the tests — the tests name
 * the forbidden URLs on purpose, to prove they are refused) and package.json.
 */
const SIDECAR_ROOT = resolve(__dirname, '../..');
const SRC = join(SIDECAR_ROOT, 'src');

function productionSources(dir: string, out: string[] = []): string[] {
  for (const entry of readdirSync(dir)) {
    const path = join(dir, entry);
    if (statSync(path).isDirectory()) productionSources(path, out);
    else if (entry.endsWith('.ts') && !entry.endsWith('.test.ts')) out.push(path);
  }
  return out;
}

const FORBIDDEN_IN_SOURCE = [
  'tradeoffer/new/send',
  'TradeOfferManager',
  'steam-tradeoffer-manager',
  'steam-totp',
  'setCookies(',
];

const FORBIDDEN_PACKAGES = [
  'steam-tradeoffer-manager',
  'steam-totp',
  'steam-user',
  'steamcommunity',
];

describe('no trade offer is ever sent (T172g)', () => {
  const files = productionSources(SRC);

  it('scans the real sources', () => {
    const names = files.map((f) => relative(SRC, f).replace(/\\/g, '/'));
    expect(names).toContain('platform/PartnerInventoryFetcher.ts');
    expect(names).toContain('platform/PlatformHttpClient.ts');
    expect(names).toContain('index.ts');
  });

  it.each(FORBIDDEN_IN_SOURCE)('no production source contains %j', (needle) => {
    const hits = files
      .filter((f) => readFileSync(f, 'utf8').includes(needle))
      .map((f) => relative(SRC, f));
    expect(hits).toEqual([]);
  });

  it('package.json depends on no offer-sending / authenticator package', () => {
    const pkg = JSON.parse(readFileSync(join(SIDECAR_ROOT, 'package.json'), 'utf8')) as Record<
      string,
      Record<string, string> | undefined
    >;
    const declared = Object.keys({
      ...pkg.dependencies,
      ...pkg.devDependencies,
      ...pkg.optionalDependencies,
      ...pkg.peerDependencies,
    });
    expect(declared.filter((d) => FORBIDDEN_PACKAGES.includes(d))).toEqual([]);
  });

  it('the cookie header is built in exactly one place — the allowlisted client', () => {
    const hits = files
      .filter((f) => /steamLoginSecure=\$\{|Cookie:/.test(readFileSync(f, 'utf8')))
      .map((f) => relative(SRC, f).replace(/\\/g, '/'));
    expect(hits).toEqual(['platform/PlatformHttpClient.ts']);
  });

  it('no SteamCommunity instance is built with options and no client is given cookies', () => {
    const offenders: string[] = [];
    for (const f of files) {
      const text = readFileSync(f, 'utf8');
      if (/new SteamCommunity\((?!\))/.test(text)) offenders.push(`${relative(SRC, f)}: options`);
      if (/\.(setCookies|loggedIn|oAuthLogin|login)\(/.test(text)) offenders.push(relative(SRC, f));
    }
    expect(offenders).toEqual([]);
  });
});
