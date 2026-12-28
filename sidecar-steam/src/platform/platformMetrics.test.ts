import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import client from 'prom-client';

// The prom-client registry is process-wide (one fork runs every file): start
// from an empty one, import metrics.ts fresh, and leave it empty again so a
// later file that imports metrics.ts can register its metrics.
type Metrics = typeof import('../metrics.js');
let metrics: Metrics;
beforeAll(async () => {
  client.register.clear();
  metrics = await import('../metrics.js');
});
afterAll(() => client.register.clear());

/**
 * T172g — contract §5 metrics. The token-expiry gauge publishes NO sample
 * while no token is installed (an unlabelled gauge's reset() would publish 0,
 * which `steam-platform-token-expiring` reads as "expires now").
 */
async function scrape(): Promise<string> {
  return client.register.metrics();
}

function sample(text: string, name: string): string | undefined {
  return text
    .split('\n')
    .find((line) => line.startsWith(`${name} `) || line.startsWith(`${name}{`));
}

describe('platform metrics (T172g)', () => {
  it('token expiry: a value when configured, no sample when not', async () => {
    metrics.observePlatformTokenExpiry(() => 1234.5);
    expect(sample(await scrape(), 'skinora_steam_platform_refresh_token_expires_in_seconds')).toBe(
      'skinora_steam_platform_refresh_token_expires_in_seconds 1234.5',
    );
    metrics.observePlatformTokenExpiry(() => null);
    expect(
      sample(await scrape(), 'skinora_steam_platform_refresh_token_expires_in_seconds'),
    ).toBeUndefined();
    metrics.observePlatformTokenExpiry(() => -5);
    expect(sample(await scrape(), 'skinora_steam_platform_refresh_token_expires_in_seconds')).toBe(
      'skinora_steam_platform_refresh_token_expires_in_seconds -5',
    );
  });

  it('cool-down seconds are read on every scrape', async () => {
    metrics.observePlatformCooldown(() => 42);
    expect(sample(await scrape(), 'skinora_steam_platform_cooldown_seconds')).toBe(
      'skinora_steam_platform_cooldown_seconds 42',
    );
    metrics.observePlatformCooldown(() => 0);
    expect(sample(await scrape(), 'skinora_steam_platform_cooldown_seconds')).toBe(
      'skinora_steam_platform_cooldown_seconds 0',
    );
  });

  it('reads_total keeps the marketplace apart from P2P (T185, 05 §12.12)', async () => {
    metrics.partnerInventoryReadsTotal.inc({ class: 'P2P', result: 'read' });
    metrics.partnerInventoryReadsTotal.inc({ class: 'MARKET_VERIFY', result: 'read' }, 2);
    const text = await scrape();
    const name = 'skinora_steam_partner_inventory_reads_total';
    expect(text).toContain(`${name}{class="P2P",result="read"} 1`);
    expect(text).toContain(`${name}{class="MARKET_VERIFY",result="read"} 2`);
  });

  it('session_up and reads_total{result} carry the contract names and only the result label', async () => {
    metrics.platformSessionUp.set(0);
    metrics.partnerInventoryReadsTotal.inc({ result: 'rate_limited' });
    const text = await scrape();
    expect(sample(text, 'skinora_steam_platform_session_up')).toBe(
      'skinora_steam_platform_session_up 0',
    );
    expect(text).toContain('skinora_steam_partner_inventory_reads_total{result="rate_limited"}');
    expect(() =>
      metrics.partnerInventoryReadsTotal.inc({ result: 'read', token: 'x' } as unknown as {
        result: string;
      }),
    ).toThrow();
  });
});
