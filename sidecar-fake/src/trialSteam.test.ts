import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { existsSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'fs';
import { tmpdir } from 'os';
import path from 'path';
import type { AddressInfo } from 'net';
import pino from 'pino';
import { startTrialSteam, type TrialServers } from './trialSteam.js';
import { DEFAULT_INTERNAL_KEY_PATH } from './trial/startupGuard.js';
import { resetTrialState } from './trial/trialState.js';
import { SIMULATED_HEADER } from './trial/steamApp.js';

/**
 * T172d — the trial Steam simulation as a running process: import graph (T1),
 * internal key (T3), the simulated header (T4), the listener split (T5),
 * persistence across a restart (T6), the journal and the note rule (T7),
 * reverse with the original / a rotated id (T9) and the real service's
 * validation and 503 branches (T10).
 */

const KEY = 'a'.repeat(64);
const SELLER = '76561198000000101';
const BUYER = '76561198000000102';
const OTHER = '76561198000000103';

const ENV = {
  NODE_ENV: 'production',
  TRON_NETWORK: 'nile',
  TRON_USDT_CONTRACT: 'TXYZopYRdj2D9XRtbG411XZZ3kM5VkAeBf',
};
const DEPS = {
  readFile: (p: string) => (p === DEFAULT_INTERNAL_KEY_PATH ? KEY : null),
  exists: () => false,
};
const silent = pino({ level: 'silent' });

let dir: string;
let servers: TrialServers | undefined;
let steamBase: string;
let controlBase: string;

async function start(): Promise<void> {
  servers = await startTrialSteam({
    env: { ...ENV, STEAM_FAKE_STATE_DIR: dir },
    deps: DEPS,
    steamPort: 0,
    controlPort: 0,
    logger: silent,
  });
  steamBase = `http://127.0.0.1:${(servers.steam.address() as AddressInfo).port}`;
  controlBase = `http://127.0.0.1:${(servers.control.address() as AddressInfo).port}`;
}

async function stop(): Promise<void> {
  await servers?.close();
  servers = undefined;
}

async function control(
  command: string,
  args: Record<string, unknown> = {},
  note: string | null = 'T172d-test',
) {
  const res = await fetch(`${controlBase}/control`, {
    method: 'POST',
    headers: { 'content-type': 'application/json' },
    body: JSON.stringify({ command, args, note: note ?? undefined }),
  });
  return { status: res.status, body: (await res.json()) as Record<string, any> };
}

function api(p: string, key: string | null = KEY, method = 'GET') {
  return fetch(`${steamBase}${p}`, {
    method,
    headers: key === null ? {} : { 'X-Internal-Key': key },
  });
}

beforeEach(async () => {
  dir = mkdtempSync(path.join(tmpdir(), 't172d-steam-fake-'));
  resetTrialState();
  await start();
});

afterEach(async () => {
  await stop();
  rmSync(dir, { recursive: true, force: true });
});

describe('T1 — the trial entry point loads only the Steam surface', () => {
  // Walks the relative imports from trialSteam.ts (and the packages they use).
  function graph(): { files: Set<string>; packages: Set<string> } {
    const files = new Set<string>();
    const packages = new Set<string>();
    const visit = (file: string) => {
      if (files.has(file)) return;
      files.add(file);
      const src = readFileSync(file, 'utf8');
      for (const m of src.matchAll(
        /(?:from|import)\s+['"]([^'"]+)['"]|require\(['"]([^'"]+)['"]\)/g,
      )) {
        const spec = m[1] ?? m[2];
        if (spec.startsWith('.')) {
          visit(path.resolve(path.dirname(file), spec.replace(/\.js$/, '.ts')));
        } else {
          packages.add(spec);
        }
      }
    };
    visit(path.join(__dirname, 'trialSteam.ts'));
    return { files, packages };
  }

  it('reaches no blockchain, payment, webhook, database or e2e control module', () => {
    const { files, packages } = graph();
    const rel = [...files].map((f) => path.relative(__dirname, f).replace(/\\/g, '/'));
    for (const forbidden of [
      'routes/paymentControl.ts',
      'routes/blockchain.ts',
      'routes/control.ts',
      'routes/steam.ts',
      'blockchainState.ts',
      'db.ts',
      'webhookClient.ts',
      'webhookEnvelopes.ts',
      'hmac.ts',
      'networks.ts',
      'config.ts',
      'app.ts',
      'index.ts',
    ]) {
      expect(rel, `trialSteam.ts must not reach ${forbidden}`).not.toContain(forbidden);
    }
    expect([...packages]).not.toContain('mssql');
    // Sanity: the walk really followed the graph.
    expect(rel).toContain('trial/steamApp.ts');
    expect(rel).toContain('inventoryStore.ts');
  });
});

describe('T3/T4 — internal key and the simulated header', () => {
  it('refuses /api without or with a wrong key; /health and /metrics need none', async () => {
    expect((await api(`/api/inventory/${SELLER}`, null)).status).toBe(401);
    expect((await api(`/api/inventory/${SELLER}`, 'b'.repeat(64))).status).toBe(401);
    expect((await api(`/api/inventory/${SELLER}`, KEY.slice(1))).status).toBe(401);
    expect((await api(`/api/inventory/${SELLER}`)).status).toBe(200);
    expect((await api('/health', null)).status).toBe(200);
    expect((await api('/metrics', null)).status).toBe(200);
  });

  it('marks every answer — success, refusal, health, metrics, 404 — as simulated', async () => {
    for (const res of [
      await api(`/api/inventory/${SELLER}`),
      await api(`/api/inventory/${SELLER}`, null),
      await api(`/api/trade-hold/${SELLER}?accessToken=t`),
      await api(`/api/account-limited/${SELLER}`),
      await api('/health', null),
      await api('/metrics', null),
      await api('/nope', null),
    ]) {
      expect(res.headers.get(SIMULATED_HEADER)).toBe('1');
    }
    const health = (await (await api('/health', null)).json()) as Record<string, unknown>;
    expect(health).toMatchObject({ status: 'ok', service: 'skinora-steam-fake', simulated: true });
    const metrics = await (await api('/metrics', null)).text();
    expect(metrics).toContain('skinora_steam_fake_active 1');
  });
});

describe('T5 — control listener only on loopback; nothing of it on 5100', () => {
  it('binds the control listener to 127.0.0.1 and the backend surface to all interfaces', () => {
    expect((servers!.control.address() as AddressInfo).address).toBe('127.0.0.1');
    expect((servers!.steam.address() as AddressInfo).address).toBe('0.0.0.0');
  });

  it('answers no control or e2e path on the backend surface', async () => {
    for (const p of [
      '/control',
      '/__e2e/steam/reset',
      '/__e2e/steam/inventory',
      '/__e2e/payment/confirm',
    ]) {
      const res = await fetch(`${steamBase}${p}`, {
        method: 'POST',
        headers: { 'content-type': 'application/json', 'X-Internal-Key': KEY },
        body: JSON.stringify({ command: 'reset', args: { confirm: true }, note: 'x' }),
      });
      expect(res.status, p).toBe(404);
    }
    // No blockchain route either.
    expect((await api('/api/wallet/derive', KEY, 'POST')).status).toBe(404);
  });
});

describe('T6 — the state survives a restart', () => {
  it('serves the same inventory after the process is rebuilt', async () => {
    const seeded = await control('seed', { steamId: SELLER, catalog: ['AK47_REDLINE_FT'] });
    expect(seeded.status).toBe(200);
    const before = await (await api(`/api/inventory/${SELLER}`)).json();
    await stop();
    resetTrialState(); // the in-memory state is gone, like a new container
    await start();
    const after = await (await api(`/api/inventory/${SELLER}`)).json();
    expect(after).toEqual(before);
    expect((after as { items: unknown[] }).items).toHaveLength(1);
  });

  it.each([
    ['truncated JSON', '{"version":1,"inventories":{"x":'],
    ['valid JSON, unknown version', '{"version":999}'],
    ['valid JSON, malformed hold list', '{"version":1,"tradeHoldUnavailable":"x"}'],
  ])(
    'does not start on a damaged state file: %s (no silent empty inventory)',
    async (_c, content) => {
      await control('seed', { steamId: SELLER, catalog: ['AK47_REDLINE_FT'] });
      await stop();
      writeFileSync(path.join(dir, 'state.json'), content);
      await expect(
        startTrialSteam({
          env: { ...ENV, STEAM_FAKE_STATE_DIR: dir },
          deps: DEPS,
          steamPort: 0,
          controlPort: 0,
          logger: silent,
        }),
      ).rejects.toMatchObject({ code: 'STEAM_FAKE_STATE_CORRUPT' });
    },
  );
});

describe('T7 — journal and the note rule', () => {
  it('refuses a write without a note and journals the refusal', async () => {
    const res = await control('seed', { steamId: SELLER, catalog: ['AK47_REDLINE_FT'] }, null);
    expect(res.status).toBe(400);
    expect(String(res.body.error)).toMatch(/--note/);
    const inv = (await (await api(`/api/inventory/${SELLER}`)).json()) as { items: unknown[] };
    expect(inv.items).toHaveLength(0);
    const journal = (await control('journal', { tail: 5 })).body.entries as Record<
      string,
      unknown
    >[];
    expect(journal.at(-1)).toMatchObject({ command: 'seed', ok: false });
  });

  it('adds one line per write, reads add none, and reset never shortens it', async () => {
    const file = path.join(dir, 'journal.jsonl');
    const lines = () =>
      existsSync(file) ? readFileSync(file, 'utf8').trim().split('\n').length : 0;
    await control('seed', { steamId: SELLER, catalog: ['AK47_REDLINE_FT'] }, 'S5.1');
    await control('hold', { steamId: BUYER, ma: 'off' }, 'S5.2');
    expect(lines()).toBe(2);
    await control('state', {}, null);
    await control('catalog', {}, null);
    expect(lines()).toBe(2);
    await control('reset', { confirm: true }, 'cleanup');
    expect(lines()).toBe(3);
    const entries = readFileSync(file, 'utf8')
      .trim()
      .split('\n')
      .map((l) => JSON.parse(l));
    expect(entries[0]).toMatchObject({ command: 'seed', note: 'S5.1', ok: true });
    expect(entries[2]).toMatchObject({ command: 'reset', note: 'cleanup', ok: true });
    const metrics = await (await api('/metrics', null)).text();
    expect(metrics).toContain('skinora_steam_fake_control_commands_total{command="seed"} 1');
  });
});

describe('T9 — deliver and reverse with the original or a rotated id', () => {
  async function delivered() {
    const seed = await control('seed', { steamId: SELLER, catalog: ['AWP_ASIIMOV_FT'] });
    const original = seed.body.result.added[0].assetId as string;
    const deliver = await control('deliver', { seller: SELLER, buyer: BUYER, asset: original });
    expect(deliver.status).toBe(200);
    return { original, buyerAssetId: deliver.body.result.buyerAssetId as string };
  }

  it('deliver moves the asset under a new id, class and instance kept', async () => {
    const { original, buyerAssetId } = await delivered();
    expect(buyerAssetId).not.toBe(original);
    const seller = (await (await api(`/api/inventory/${SELLER}?refresh=true`)).json()) as any;
    const buyer = (await (await api(`/api/inventory/${BUYER}?refresh=true`)).json()) as any;
    expect(seller.items).toHaveLength(0);
    expect(buyer.items).toHaveLength(1);
    expect(buyer.items[0]).toMatchObject({
      assetId: buyerAssetId,
      classId: '7210001002',
      instanceId: '0',
    });
    expect(buyer.items[0].name).toBe('[TAKLİT] AWP | Asiimov (Field-Tested)');
  });

  it('reverse returns the item under the ORIGINAL id by default', async () => {
    const { original, buyerAssetId } = await delivered();
    const res = await control('reverse', {
      seller: SELLER,
      buyer: BUYER,
      asset: original,
      delivered: buyerAssetId,
    });
    expect(res.body.result).toMatchObject({ sellerAssetId: original, originalIdKept: true });
    const seller = (await (await api(`/api/inventory/${SELLER}`)).json()) as any;
    expect(seller.items.map((i: any) => i.assetId)).toEqual([original]);
  });

  it('reverse --rotate returns it under a new id', async () => {
    const { original } = await delivered();
    const res = await control('reverse', {
      seller: SELLER,
      buyer: BUYER,
      asset: original,
      class: '7210001002',
      rotate: true,
    });
    expect(res.status).toBe(200);
    expect(res.body.result.sellerAssetId).not.toBe(original);
    expect(res.body.result.originalIdKept).toBe(false);
  });

  // S4-2 (T172d bağımsız kontrol): the --class fallback refuses ambiguity rather than guessing.
  it('reverse / sell-on with --class refuse when the buyer holds more than one item of it', async () => {
    const { original, buyerAssetId } = await delivered();
    const extra = await control('add', { steamId: BUYER, catalog: ['AWP_ASIIMOV_FT'] });
    expect(extra.status).toBe(200);
    const buyerBefore = (await (await api(`/api/inventory/${BUYER}`)).json()) as any;
    expect(buyerBefore.items).toHaveLength(2);
    for (const [command, args] of [
      ['reverse', { seller: SELLER, buyer: BUYER, asset: original, class: '7210001002' }],
      ['sell-on', { buyer: BUYER, to: OTHER, class: '7210001002' }],
    ] as const) {
      const res = await control(command, args);
      expect(res.status, command).toBe(400);
      expect(String(res.body.error), command).toMatch(/holds 2 item\(s\) of class 7210001002/);
    }
    const buyerAfter = (await (await api(`/api/inventory/${BUYER}`)).json()) as any;
    expect(buyerAfter.items.map((i: any) => i.assetId).sort()).toEqual(
      buyerBefore.items.map((i: any) => i.assetId).sort(),
    );
    expect(buyerAfter.items.map((i: any) => i.assetId)).toContain(buyerAssetId);
    const seller = (await (await api(`/api/inventory/${SELLER}`)).json()) as any;
    expect(seller.items).toHaveLength(0);
  });

  // S4-2 (T172d bağımsız kontrol): returning under an id the seller already holds is refused.
  it('reverse refuses when the seller already holds the asset id it would return under', async () => {
    const { buyerAssetId } = await delivered();
    const seed = await control('add', { steamId: SELLER, catalog: ['AK47_REDLINE_FT'] });
    const held = seed.body.result.added[0].assetId as string;
    const res = await control('reverse', {
      seller: SELLER,
      buyer: BUYER,
      asset: held,
      delivered: buyerAssetId,
    });
    expect(res.status).toBe(400);
    expect(String(res.body.error)).toMatch(new RegExp(`already holds asset ${held}`));
    const seller = (await (await api(`/api/inventory/${SELLER}`)).json()) as any;
    expect(seller.items.map((i: any) => `${i.assetId}:${i.classId}`)).toEqual([
      `${held}:7210001001`,
    ]);
    const buyer = (await (await api(`/api/inventory/${BUYER}`)).json()) as any;
    expect(buyer.items.map((i: any) => i.assetId)).toEqual([buyerAssetId]);
  });

  it('sell-on and wrong-item move what they say', async () => {
    const { buyerAssetId } = await delivered();
    const sold = await control('sell-on', { buyer: BUYER, to: OTHER, delivered: buyerAssetId });
    expect(sold.status).toBe(200);
    const seed = await control('seed', { steamId: SELLER, catalog: ['AK47_REDLINE_FT'] });
    const asset = seed.body.result.added[0].assetId as string;
    const wrong = await control('wrong-item', {
      seller: SELLER,
      buyer: BUYER,
      asset,
      catalog: 'USP_CORTEX_FT',
    });
    expect(wrong.status).toBe(200);
    const buyer = (await (await api(`/api/inventory/${BUYER}`)).json()) as any;
    expect(buyer.items.map((i: any) => i.classId)).toEqual(['7210001005']);
  });
});

describe('T10 — the real service validation and 503 branches', () => {
  it('requires accessToken on trade-hold and rejects a bad refresh / steamId', async () => {
    expect((await api(`/api/trade-hold/${SELLER}`)).status).toBe(400);
    expect((await api(`/api/inventory/${SELLER}?refresh=bogus`)).status).toBe(400);
    expect((await api('/api/inventory/123')).status).toBe(400);
  });

  it('drives trade-hold / limited unavailable to 503 and back', async () => {
    await control('hold', { steamId: SELLER, ma: 'unavailable' });
    await control('limited', { steamId: SELLER, value: 'unavailable' });
    expect((await api(`/api/trade-hold/${SELLER}?accessToken=t`)).status).toBe(503);
    expect((await api(`/api/account-limited/${SELLER}`)).status).toBe(503);
    await control('hold', { steamId: SELLER, ma: 'off' });
    await control('limited', { steamId: SELLER, value: 'on' });
    expect(await (await api(`/api/trade-hold/${SELLER}?accessToken=t`)).json()).toMatchObject({
      active: false,
    });
    expect(await (await api(`/api/account-limited/${SELLER}`)).json()).toMatchObject({
      limited: true,
    });
  });

  it('serves the NO_INVENTORY 404 and the PRIVATE 422', async () => {
    await control('visibility', { steamId: SELLER, value: 'no-inventory' });
    const res = await api(`/api/inventory/${SELLER}`);
    expect(res.status).toBe(404);
    expect(await res.json()).toMatchObject({
      visibility: 'NO_INVENTORY',
      code: 'INVENTORY_NOT_FOUND',
    });
    await control('visibility', { steamId: SELLER, value: 'private' });
    expect((await api(`/api/inventory/${SELLER}`)).status).toBe(422);
  });

  it('seeded items carry asset properties and the [TAKLİT] name', async () => {
    await control('seed', { steamId: SELLER, catalog: ['DEAGLE_BLAZE_FN'] });
    const inv = (await (await api(`/api/inventory/${SELLER}`)).json()) as any;
    expect(inv.items[0].name.startsWith('[TAKLİT] ')).toBe(true);
    expect(inv.items[0].marketHashName).toBe('Desert Eagle | Blaze (Factory New)');
    const wear = inv.items[0].assetProperties.find((p: any) => p.name === 'Wear Rating');
    expect(Number(wear.floatValue)).toBeLessThan(0.07);
  });
});
