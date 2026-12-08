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
import { decodeItemCertificate } from './itemCertificate.js';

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

/** T172g — asset ids per context of the partner-inventory read. */
async function partnerAssets(
  steamId: string,
  token = 'tok-1',
): Promise<{ 16: string[]; 2: string[] }> {
  const res = await api(`/api/partner-inventory/${steamId}?token=${token}`);
  expect(res.status).toBe(200);
  const body = (await res.json()) as {
    contexts: { contextId: 16 | 2; assets: { assetId: string }[] }[];
  };
  const of = (id: 16 | 2) =>
    body.contexts.find((c) => c.contextId === id)!.assets.map((a) => a.assetId);
  return { 16: of(16), 2: of(2) };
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
    expect(seller.items).toHaveLength(0);
    // T172g: the buyer's copy is trade protected — not in the public inventory
    // (real Steam) but in context 16 of the partner read; once protection ends
    // it is public with the class and instance it left with.
    const hidden = (await (await api(`/api/inventory/${BUYER}?refresh=true`)).json()) as any;
    expect(hidden.items).toHaveLength(0);
    expect(await partnerAssets(BUYER)).toEqual({ 16: [buyerAssetId], 2: [] });
    await control('expire-protection', { steamId: BUYER, asset: buyerAssetId });
    const buyer = (await (await api(`/api/inventory/${BUYER}?refresh=true`)).json()) as any;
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
    // T172g: read both contexts — the delivered copy is protected (context 16).
    const all = async (id: string) => {
      const a = await partnerAssets(id);
      return [...a[16], ...a[2]].sort();
    };
    const buyerBefore = await all(BUYER);
    expect(buyerBefore).toHaveLength(2);
    for (const [command, args] of [
      ['reverse', { seller: SELLER, buyer: BUYER, asset: original, class: '7210001002' }],
      ['sell-on', { buyer: BUYER, to: OTHER, class: '7210001002' }],
    ] as const) {
      const res = await control(command, args);
      expect(res.status, command).toBe(400);
      expect(String(res.body.error), command).toMatch(/holds 2 item\(s\) of class 7210001002/);
    }
    const buyerAfter = await all(BUYER);
    expect(buyerAfter).toEqual(buyerBefore);
    expect(buyerAfter).toContain(buyerAssetId);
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
    // T172g: the buyer's copy is still there, protected (context 16).
    expect(await partnerAssets(BUYER)).toEqual({ 16: [buyerAssetId], 2: [] });
  });

  it('sell-on and wrong-item move what they say', async () => {
    const { buyerAssetId } = await delivered();
    // T172g: Steam does not let a protected item be transferred — sell-on is
    // refused until the protection is over.
    const early = await control('sell-on', { buyer: BUYER, to: OTHER, delivered: buyerAssetId });
    expect(early.status).toBe(400);
    expect(String(early.body.error)).toMatch(/trade protected/);
    await control('expire-protection', { steamId: BUYER, asset: buyerAssetId });
    const sold = await control('sell-on', { buyer: BUYER, to: OTHER, delivered: buyerAssetId });
    expect(sold.status).toBe(200);
    const seed = await control('seed', { steamId: SELLER, catalog: ['AK47_REDLINE_FT'] });
    const asset = seed.body.result.added[0].assetId as string;
    // protection-days 0 keeps the wrong item in the public inventory this test reads.
    const wrong = await control('wrong-item', {
      seller: SELLER,
      buyer: BUYER,
      asset,
      catalog: 'USP_CORTEX_FT',
      'protection-days': '0',
    });
    expect(wrong.status).toBe(200);
    const buyer = (await (await api(`/api/inventory/${BUYER}`)).json()) as any;
    expect(buyer.items.map((i: any) => i.classId)).toEqual(['7210001005']);
  });
});

describe('T172g — trade protection and the partner-inventory read on the trial surface', () => {
  const TOKEN = 'buyerTok_1';

  async function delivered(extra: Record<string, unknown> = {}) {
    const seed = await control('seed', { steamId: SELLER, catalog: ['AWP_ASIIMOV_FT'] });
    const original = seed.body.result.added[0].assetId as string;
    const res = await control('deliver', {
      seller: SELLER,
      buyer: BUYER,
      asset: original,
      ...extra,
    });
    expect(res.status).toBe(200);
    return { original, buyerAssetId: res.body.result.buyerAssetId as string, res };
  }

  function certOf(asset: {
    assetProperties: { propertyId: number; stringValue: string | null }[];
  }) {
    const hex = asset.assetProperties.find((p) => p.propertyId === 6)?.stringValue;
    return hex ? decodeItemCertificate(hex) : undefined;
  }

  async function partnerRead(steamId: string, token = TOKEN) {
    const res = await api(`/api/partner-inventory/${steamId}?token=${token}`);
    return { res, body: (await res.json()) as Record<string, any> };
  }

  it('needs the internal key and marks the answer simulated', async () => {
    const noKey = await fetch(`${steamBase}/api/partner-inventory/${BUYER}?token=${TOKEN}`);
    expect(noKey.status).toBe(401);
    expect(noKey.headers.get(SIMULATED_HEADER)).toBe('1');
    const { res, body } = await partnerRead(BUYER);
    expect(res.status).toBe(200);
    expect(res.headers.get(SIMULATED_HEADER)).toBe('1');
    expect(body).toEqual({
      result: 'READ',
      contexts: [
        { contextId: 16, assets: [] },
        { contextId: 2, assets: [] },
      ],
    });
    const metrics = await (await api('/metrics', null)).text();
    expect(metrics).toContain('route="partner_inventory",status="200"');
  });

  it('deliver: the buyer copy is in context 16 with a certificate of its NEW id, same trace', async () => {
    const { original, buyerAssetId, res } = await delivered();
    expect(res.body.result.protectedUntil).toBeTruthy();
    const { body } = await partnerRead(BUYER);
    const [ctx16, ctx2] = body.contexts;
    expect(ctx16.assets.map((a: any) => a.assetId)).toEqual([buyerAssetId]);
    expect(ctx2.assets).toEqual([]);
    const cert = certOf(ctx16.assets[0])!;
    expect(cert.fields.itemId).toBe(buyerAssetId);
    expect(cert.fields).toMatchObject({ defindex: 9, paintindex: 279 });
    expect(original).not.toBe(buyerAssetId);
  });

  it('deliver --protection-days 0 → context 2 and public; expire-protection moves 16 → 2', async () => {
    const zero = await delivered({ 'protection-days': '0' });
    expect(zero.res.body.result.protectedUntil).toBeNull();
    expect(((await (await api(`/api/inventory/${BUYER}`)).json()) as any).totalCount).toBe(1);

    await control('reset', { confirm: true });
    const { buyerAssetId } = await delivered();
    const noNote = await control(
      'expire-protection',
      { steamId: BUYER, asset: buyerAssetId },
      null,
    );
    expect(noNote.status).toBe(400);
    expect(await partnerAssetsOf(BUYER)).toEqual({ 16: [buyerAssetId], 2: [] });
    const ok = await control('expire-protection', { steamId: BUYER, asset: buyerAssetId });
    expect(ok.status).toBe(200);
    expect(await partnerAssetsOf(BUYER)).toEqual({ 16: [], 2: [buyerAssetId] });
    expect(
      (
        await control('deliver', {
          seller: SELLER,
          buyer: BUYER,
          asset: '1',
          'protection-days': 'x',
        })
      ).status,
    ).toBe(400);
  });

  async function partnerAssetsOf(steamId: string) {
    const { body } = await partnerRead(steamId);
    return {
      16: body.contexts[0].assets.map((a: any) => a.assetId),
      2: body.contexts[1].assets.map((a: any) => a.assetId),
    };
  }

  it('link-invalid / link-valid, and the token never reaches the journal or the state file', async () => {
    await delivered();
    const bad = await control('link-invalid', { steamId: BUYER, token: TOKEN });
    expect(bad.status).toBe(200);
    expect(JSON.stringify(bad.body)).not.toContain(TOKEN);
    const read = await partnerRead(BUYER);
    expect(read.res.status).toBe(422);
    expect(read.body).toMatchObject({ result: 'INVALID_LINK', code: 'TRADE_LINK_INVALID' });
    expect((await partnerRead(BUYER, 'renewedTok')).res.status).toBe(200);
    await control('link-valid', { steamId: BUYER, token: TOKEN });
    expect((await partnerRead(BUYER)).res.status).toBe(200);

    const journal = readFileSync(path.join(dir, 'journal.jsonl'), 'utf8');
    const state = readFileSync(path.join(dir, 'state.json'), 'utf8');
    expect(journal).not.toContain(TOKEN);
    expect(state).not.toContain(TOKEN);
    expect(journal).toMatch(/"token":"sha256:[0-9a-f]{12}"/);
  });

  it('partner-unavailable, rate-limit and session-down (with /health) drive the 503 branches', async () => {
    await control('partner-unavailable', { steamId: BUYER, value: 'on' });
    let read = await partnerRead(BUYER);
    expect(read.res.status).toBe(503);
    expect(read.body).toMatchObject({ result: 'UNREADABLE', code: 'STEAM_UNAVAILABLE' });
    await control('partner-unavailable', { steamId: BUYER, value: 'off' });
    expect((await partnerRead(BUYER)).res.status).toBe(200);

    await control('rate-limit', { seconds: '30' });
    for (const id of [BUYER, SELLER]) {
      read = await partnerRead(id);
      expect(read.res.status).toBe(503);
      expect(read.body.code).toBe('RATE_LIMITED');
    }
    await control('rate-limit', { seconds: '0' });
    expect((await partnerRead(BUYER)).res.status).toBe(200);
    expect((await control('rate-limit', {})).status).toBe(400);

    await control('session-down', { value: 'on' });
    read = await partnerRead(BUYER);
    expect(read.res.status).toBe(503);
    expect(read.body.code).toBe('PLATFORM_SESSION_DOWN');
    const health = await api('/health', null);
    expect(health.status).toBe(200);
    const hb = (await health.json()) as Record<string, any>;
    expect(hb.checks).toEqual([
      expect.objectContaining({ name: 'steam-platform-session', status: 'degraded' }),
    ]);
    await control('session-down', { value: 'off' });
    const healthy = (await (await api('/health', null)).json()) as Record<string, any>;
    expect(healthy).toMatchObject({ status: 'ok', checks: [{ status: 'healthy' }] });
  });

  it('reverse: refuses an unprotected copy; --seller-context 16 lands protected with a re-encoded certificate', async () => {
    const unprotected = await delivered({ 'protection-days': '0' });
    const refused = await control('reverse', {
      seller: SELLER,
      buyer: BUYER,
      asset: unprotected.original,
      delivered: unprotected.buyerAssetId,
    });
    expect(refused.status).toBe(400);
    expect(String(refused.body.error)).toMatch(/can no longer be reversed/);

    await control('reset', { confirm: true });
    const { original, buyerAssetId } = await delivered();
    const res = await control('reverse', {
      seller: SELLER,
      buyer: BUYER,
      asset: original,
      delivered: buyerAssetId,
      'seller-context': '16',
    });
    expect(res.status).toBe(200);
    expect(res.body.result).toMatchObject({ sellerAssetId: original, sellerContext: 16 });
    const seller = await partnerRead(SELLER);
    expect(seller.body.contexts[0].assets.map((a: any) => a.assetId)).toEqual([original]);
    expect(certOf(seller.body.contexts[0].assets[0])!.fields.itemId).toBe(original);
    expect(((await (await api(`/api/inventory/${SELLER}`)).json()) as any).totalCount).toBe(0);
    expect(
      (
        await control('reverse', {
          seller: SELLER,
          buyer: BUYER,
          asset: original,
          delivered: '5',
          'seller-context': '3',
        })
      ).status,
    ).toBe(400);
  });

  it('seed --untraceable gives an item with no certificate; twin copies a trace under a new id', async () => {
    const plain = await control('seed', {
      steamId: OTHER,
      catalog: ['USP_CORTEX_FT'],
      untraceable: true,
    });
    const untraceable = plain.body.result.added[0].assetId as string;
    const otherRead = await partnerRead(OTHER);
    expect(otherRead.body.contexts[1].assets).toEqual([
      { assetId: untraceable, assetProperties: [] },
    ]);
    expect((await control('twin', { steamId: BUYER, asset: untraceable })).status).toBe(400);

    const seed = await control('seed', { steamId: SELLER, catalog: ['AK47_REDLINE_FT'] });
    const source = seed.body.result.added[0].assetId as string;
    const twin = await control('twin', { steamId: BUYER, asset: source });
    expect(twin.status).toBe(200);
    const twinId = twin.body.result.assetId as string;
    expect(twinId).not.toBe(source);
    const a = certOf((await partnerRead(SELLER)).body.contexts[1].assets[0])!;
    const b = certOf((await partnerRead(BUYER)).body.contexts[1].assets[0])!;
    expect(b.fields.itemId).toBe(twinId);
    expect({ ...b.fields, itemId: '' }).toEqual({ ...a.fields, itemId: '' });
  });

  it('the new state survives a restart (protection, invalid link, session-down)', async () => {
    const { buyerAssetId } = await delivered();
    await control('link-invalid', { steamId: BUYER, token: TOKEN });
    await control('session-down', { value: 'on' });
    await stop();
    resetTrialState();
    await start();
    expect((await partnerRead(BUYER)).body.code).toBe('PLATFORM_SESSION_DOWN');
    await control('session-down', { value: 'off' });
    expect((await partnerRead(BUYER)).res.status).toBe(422);
    const fresh = await partnerRead(BUYER, 'otherTok');
    expect(fresh.body.contexts[0].assets.map((a: any) => a.assetId)).toEqual([buyerAssetId]);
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
