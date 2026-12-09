import { afterAll, beforeAll, beforeEach, describe, expect, it } from 'vitest';
import type { Server } from 'http';
import type { AddressInfo } from 'net';
import { buildApp } from './app.js';
import { decodeItemCertificate } from './itemCertificate.js';
import {
  exportSteamState,
  getInventory,
  importSteamState,
  inventoryResponse,
  partnerInventoryResponse,
  resetSteamState,
  reverseTrade,
  setInventory,
  simulateTrade,
  type FakeInventoryItem,
} from './inventoryStore.js';
import { isPlatformSessionDown, isRateLimited } from './partnerState.js';

/**
 * T172g — trade protection, the item trace and the partner-inventory read on the
 * e2e entry point (store functions + the `/__e2e/steam/*` levers + the backend
 * route). The trial entry point is covered in trialSteam.test.ts.
 */

const SELLER = '76561198000000201';
const BUYER = '76561198000000202';
const OTHER = '76561198000000203';
const TOKEN = 'AbC-12_x';
const DAY = 24 * 60 * 60 * 1000;

let server: Server;
let base: string;

beforeAll(async () => {
  server = buildApp('STEAM').listen(0, '127.0.0.1');
  await new Promise<void>((resolve) => server.once('listening', () => resolve()));
  base = `http://127.0.0.1:${(server.address() as AddressInfo).port}`;
});

afterAll(() => {
  server.close();
});

beforeEach(() => resetSteamState());

async function post(route: string, body: unknown) {
  const res = await fetch(`${base}${route}`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(body),
  });
  return { status: res.status, body: (await res.json()) as Record<string, any> };
}

async function get(route: string) {
  const res = await fetch(`${base}${route}`);
  return { status: res.status, body: (await res.json()) as Record<string, any> };
}

function certOf(item: { assetProperties?: { propertyId: number; stringValue?: string | null }[] }) {
  const hex = item.assetProperties?.find((p) => p.propertyId === 6)?.stringValue;
  return hex ? decodeItemCertificate(hex) : undefined;
}

function contexts(body: Record<string, any>): { 16: any[]; 2: any[] } {
  const of = (id: number) => body.contexts.find((c: any) => c.contextId === id).assets;
  return { 16: of(16), 2: of(2) };
}

function seedSeller() {
  setInventory(SELLER, { items: [{ catalog: 'AK47_REDLINE' }, { catalog: 'AWP_ASIIMOV' }] });
}

describe('item trace and certificate', () => {
  it('gives every seeded item properties 1 / 2 / 6 whose certificate carries its asset id', () => {
    seedSeller();
    for (const item of getInventory(SELLER).items) {
      expect(item.assetProperties?.map((p) => p.propertyId)).toEqual([1, 2, 6]);
      const cert = certOf(item)!;
      expect(cert.fields.itemId).toBe(item.assetId);
      expect(cert.fields).toMatchObject({
        defindex: item.trace!.defindex,
        paintindex: item.trace!.paintindex,
        paintwearBits: item.trace!.paintwearBits,
        paintseed: item.trace!.paintseed,
      });
      const pattern = item.assetProperties!.find((p) => p.propertyId === 1)!;
      expect(pattern.intValue).toBe(String(item.trace!.paintseed));
    }
  });

  it('derives different traces for different items, the same for the same asset id', () => {
    setInventory(SELLER, {
      items: [
        { catalog: 'AK47_REDLINE' },
        { catalog: 'AK47_REDLINE', assetId: '777' },
        { assetId: '901', classId: '55' },
      ],
    });
    const [a, b, c] = getInventory(SELLER).items.map((it) => it.trace!);
    expect([a.paintseed, a.paintwearBits]).not.toEqual([b.paintseed, b.paintwearBits]);
    expect(a).toMatchObject({ defindex: 7, paintindex: 282 });
    expect(b).toMatchObject({ defindex: 7, paintindex: 282 });
    expect(c.defindex).toBeGreaterThan(0);
    resetSteamState();
    setInventory(OTHER, { items: [{ catalog: 'AK47_REDLINE' }] });
    expect(getInventory(OTHER).items[0].trace).toEqual(a);
  });

  it('keeps the trace and re-encodes the certificate with the NEW asset id on a trade', () => {
    seedSeller();
    const before = getInventory(SELLER).items[0];
    const res = simulateTrade(SELLER, BUYER, before.assetId);
    expect(res.ok).toBe(true);
    if (!res.ok) return;
    const after = getInventory(BUYER).items[0];
    expect(after.assetId).toBe(res.newAssetId);
    expect(after.assetId).not.toBe(before.assetId);
    expect(after.trace).toEqual(before.trace);
    expect(certOf(after)!.fields.itemId).toBe(res.newAssetId);
    expect(certOf(after)!.protobuf.equals(certOf(before)!.protobuf)).toBe(false);
    // Every certificate field but the item id is the same.
    expect({ ...certOf(after)!.fields, itemId: '' }).toEqual({
      ...certOf(before)!.fields,
      itemId: '',
    });
  });

  it('seeds an untraceable item (traceable:false) — no certificate, no trace', () => {
    setInventory(BUYER, { items: [{ catalog: 'AK47_REDLINE', traceable: false }] });
    const item = getInventory(BUYER).items[0];
    expect(item.trace).toBeUndefined();
    expect(item.traceable).toBe(false);
    expect(certOf(item)).toBeUndefined();
    const read = partnerInventoryResponse(BUYER, TOKEN);
    expect(contexts(read.body)[2]).toEqual([{ assetId: item.assetId, assetProperties: [] }]);
    // survives export / import as untraceable (no trace is invented on re-load)
    importSteamState(exportSteamState());
    expect(getInventory(BUYER).items[0].trace).toBeUndefined();
  });

  it('seeds a twin: same trace, another asset id, its own certificate', () => {
    seedSeller();
    const source = getInventory(SELLER).items[0];
    setInventory(OTHER, {
      items: [{ catalog: 'AK47_REDLINE', assetId: '424242', twinOf: source.assetId }],
    });
    const twin = getInventory(OTHER).items[0];
    expect(twin.trace).toEqual(source.trace);
    expect(certOf(twin)!.fields.itemId).toBe('424242');
    // within one list too
    setInventory(BUYER, {
      items: [
        { catalog: 'AWP_ASIIMOV', assetId: '1' },
        { catalog: 'AWP_ASIIMOV', assetId: '2', twinOf: '1' },
      ],
    });
    const [x, y] = getInventory(BUYER).items;
    expect(y.trace).toEqual(x.trace);
  });

  it('refuses a bad twin / trace spec', () => {
    expect(() =>
      setInventory(BUYER, { items: [{ catalog: 'AWP_ASIIMOV', twinOf: '999' }] }),
    ).toThrow(/no item with asset id 999/);
    expect(() =>
      setInventory(BUYER, { items: [{ catalog: 'AWP_ASIIMOV', traceable: false, twinOf: '1' }] }),
    ).toThrow(/traceable:false/);
    expect(() =>
      setInventory(BUYER, {
        items: [{ catalog: 'AWP_ASIIMOV', trace: { defindex: 1 } as never }],
      }),
    ).toThrow(/trace.paintindex/);
  });
});

describe('trade protection', () => {
  it('hides a protected item from /api/inventory (not listed, not counted) and shows it in context 16', () => {
    seedSeller();
    const res = simulateTrade(SELLER, BUYER, '11111111001');
    expect(res.ok && res.item.protectedUntil).toBeTruthy();
    const pub = inventoryResponse(BUYER);
    expect(pub.status).toBe(200);
    expect(pub.body).toMatchObject({ items: [], totalCount: 0, tradeableCount: 0 });
    const read = partnerInventoryResponse(BUYER, TOKEN);
    expect(read.status).toBe(200);
    expect(read.body.result).toBe('READ');
    expect((read.body.contexts as any[]).map((c) => c.contextId)).toEqual([16, 2]);
    const ctx = contexts(read.body);
    expect(ctx[16].map((a: any) => a.assetId)).toEqual([res.ok && res.newAssetId]);
    expect(ctx[2]).toEqual([]);
    // contract §2 property shape: all five fields, absent ones null
    expect(ctx[16][0].assetProperties[1]).toEqual({
      propertyId: 2,
      name: 'Wear Rating',
      intValue: null,
      floatValue: expect.stringMatching(/^0\.\d{6}$/),
      stringValue: null,
    });
  });

  it('moves to context 2 by itself when the 7 days pass', () => {
    seedSeller();
    const t0 = new Date('2026-12-10T00:00:00Z');
    simulateTrade(SELLER, BUYER, '11111111001', { now: t0 });
    const justBefore = new Date(t0.getTime() + 7 * DAY - 1000);
    const after = new Date(t0.getTime() + 7 * DAY + 1000);
    expect(contexts(partnerInventoryResponse(BUYER, TOKEN, justBefore).body)[16]).toHaveLength(1);
    expect(inventoryResponse(BUYER, justBefore).body.totalCount).toBe(0);
    expect(contexts(partnerInventoryResponse(BUYER, TOKEN, after).body)[16]).toHaveLength(0);
    expect(contexts(partnerInventoryResponse(BUYER, TOKEN, after).body)[2]).toHaveLength(1);
    expect(inventoryResponse(BUYER, after).body.totalCount).toBe(1);
  });

  it('protectionDays: 0 gives an unprotected copy (context 2, public)', () => {
    seedSeller();
    simulateTrade(SELLER, BUYER, '11111111001', { protectionDays: 0 });
    expect(inventoryResponse(BUYER).body.totalCount).toBe(1);
    expect(contexts(partnerInventoryResponse(BUYER, TOKEN).body)[2]).toHaveLength(1);
    expect(simulateTrade(SELLER, BUYER, '11111111002', { protectionDays: -1 })).toEqual({
      ok: false,
      error: expect.stringMatching(/protectionDays/),
    });
  });

  it('refuses to transfer a protected item; a reversal returns it', () => {
    seedSeller();
    const fwd = simulateTrade(SELLER, BUYER, '11111111001');
    if (!fwd.ok) throw new Error(fwd.error);
    const onward = simulateTrade(BUYER, OTHER, fwd.newAssetId);
    expect(onward.ok).toBe(false);
    expect(!onward.ok && onward.error).toMatch(/trade protected/);
    const back = reverseTrade(BUYER, SELLER, fwd.newAssetId, { newAssetId: '11111111001' });
    expect(back.ok).toBe(true);
    const returned = getInventory(SELLER).items.find((it) => it.assetId === '11111111001')!;
    expect(returned.protectedUntil).toBeUndefined();
    expect(certOf(returned)!.fields.itemId).toBe('11111111001');
    expect(inventoryResponse(SELLER).body.totalCount).toBe(2);
  });

  it('reverse --seller-context 16 keeps the item protected on the seller side', () => {
    seedSeller();
    const fwd = simulateTrade(SELLER, BUYER, '11111111001');
    if (!fwd.ok) throw new Error(fwd.error);
    const back = reverseTrade(BUYER, SELLER, fwd.newAssetId, { sellerContext: 16 });
    if (!back.ok) throw new Error(back.error);
    expect(back.item.protectedUntil).toBe(fwd.item.protectedUntil);
    expect(inventoryResponse(SELLER).body.totalCount).toBe(1);
    const ctx = contexts(partnerInventoryResponse(SELLER, TOKEN).body);
    expect(ctx[16].map((a: any) => a.assetId)).toEqual([back.newAssetId]);
    expect(certOf(ctx[16][0])!.fields.itemId).toBe(back.newAssetId);
    expect(reverseTrade(BUYER, SELLER, 'x', { sellerContext: 3 }).ok).toBe(false);
  });

  it('refuses to reverse an item whose protection is over', () => {
    seedSeller();
    const fwd = simulateTrade(SELLER, BUYER, '11111111001', { protectionDays: 0 });
    if (!fwd.ok) throw new Error(fwd.error);
    const back = reverseTrade(BUYER, SELLER, fwd.newAssetId);
    expect(back.ok).toBe(false);
    expect(!back.ok && back.error).toMatch(/can no longer be reversed/);
  });

  it('does not list a protected item WITHOUT properties in context 16 (measured shape)', () => {
    setInventory(SELLER, { items: [{ catalog: 'AK47_REDLINE', traceable: false }] });
    simulateTrade(SELLER, BUYER, '11111111001');
    expect(contexts(partnerInventoryResponse(BUYER, TOKEN).body)).toEqual({ 16: [], 2: [] });
  });
});

describe('partner-inventory route and levers (/__e2e/steam/*)', () => {
  async function delivered(): Promise<string> {
    await post('/__e2e/steam/inventory', { steamId: SELLER, items: [{ catalog: 'AK47_REDLINE' }] });
    const trade = await post('/__e2e/steam/trade', {
      fromSteamId: SELLER,
      toSteamId: BUYER,
      assetId: '11111111001',
    });
    expect(trade.status).toBe(200);
    expect(trade.body.protectedUntil).toBeTruthy();
    return trade.body.newAssetId as string;
  }

  it('serves context 16 then 2; the public route does not list the protected copy', async () => {
    const asset = await delivered();
    const read = await get(`/api/partner-inventory/${BUYER}?token=${TOKEN}`);
    expect(read.status).toBe(200);
    expect(contexts(read.body)[16].map((a: any) => a.assetId)).toEqual([asset]);
    expect((await get(`/api/inventory/${BUYER}`)).body.totalCount).toBe(0);
  });

  it('trade body protectionDays: 0 → unprotected', async () => {
    await post('/__e2e/steam/inventory', { steamId: SELLER, items: [{ catalog: 'AK47_REDLINE' }] });
    const trade = await post('/__e2e/steam/trade', {
      fromSteamId: SELLER,
      toSteamId: BUYER,
      assetId: '11111111001',
      protectionDays: 0,
    });
    expect(trade.body.protectedUntil).toBeNull();
    expect((await get(`/api/inventory/${BUYER}`)).body.totalCount).toBe(1);
    const bad = await post('/__e2e/steam/trade', {
      fromSteamId: BUYER,
      toSteamId: SELLER,
      assetId: trade.body.newAssetId,
      protectionDays: 'seven',
    });
    expect(bad.status).toBe(400);
  });

  it('expire-protection moves 16 → 2', async () => {
    const asset = await delivered();
    const res = await post('/__e2e/steam/expire-protection', { steamId: BUYER, assetId: asset });
    expect(res.status).toBe(200);
    const ctx = contexts((await get(`/api/partner-inventory/${BUYER}?token=${TOKEN}`)).body);
    expect(ctx).toEqual({ 16: [], 2: [expect.objectContaining({ assetId: asset })] });
    expect((await get(`/api/inventory/${BUYER}`)).body.totalCount).toBe(1);
    expect(
      (await post('/__e2e/steam/expire-protection', { steamId: BUYER, assetId: asset })).status,
    ).toBe(400);
  });

  it('link-invalid: that token → 422 INVALID_LINK (token not echoed); another token reads; link-valid restores', async () => {
    await delivered();
    expect((await post('/__e2e/steam/link-invalid', { steamId: BUYER, token: TOKEN })).status).toBe(
      200,
    );
    const res = await fetch(`${base}/api/partner-inventory/${BUYER}?token=${TOKEN}`);
    const text = await res.text();
    expect(res.status).toBe(422);
    expect(JSON.parse(text)).toMatchObject({ result: 'INVALID_LINK', code: 'TRADE_LINK_INVALID' });
    expect(text).not.toContain(TOKEN);
    expect((await get(`/api/partner-inventory/${BUYER}?token=newToken1`)).status).toBe(200);
    await post('/__e2e/steam/link-valid', { steamId: BUYER, token: TOKEN });
    expect((await get(`/api/partner-inventory/${BUYER}?token=${TOKEN}`)).status).toBe(200);
    expect(
      (await post('/__e2e/steam/link-invalid', { steamId: BUYER, token: 'bad token!' })).status,
    ).toBe(400);
  });

  it('partner-unavailable → 503 UNREADABLE STEAM_UNAVAILABLE for that steamId only', async () => {
    await post('/__e2e/steam/partner-unavailable', { steamId: BUYER, unavailable: true });
    const res = await get(`/api/partner-inventory/${BUYER}?token=${TOKEN}`);
    expect(res.status).toBe(503);
    expect(res.body).toMatchObject({ result: 'UNREADABLE', code: 'STEAM_UNAVAILABLE' });
    expect((await get(`/api/partner-inventory/${SELLER}?token=${TOKEN}`)).status).toBe(200);
    await post('/__e2e/steam/partner-unavailable', { steamId: BUYER, unavailable: false });
    expect((await get(`/api/partner-inventory/${BUYER}?token=${TOKEN}`)).status).toBe(200);
  });

  it('rate-limit → every partner read 503 RATE_LIMITED; 0 clears; the public route is unaffected', async () => {
    const set = await post('/__e2e/steam/rate-limit', { seconds: 60 });
    expect(set.body.rateLimitedUntil).toBeTruthy();
    for (const id of [BUYER, SELLER]) {
      const res = await get(`/api/partner-inventory/${id}?token=${TOKEN}`);
      expect(res.status).toBe(503);
      expect(res.body).toMatchObject({ result: 'UNREADABLE', code: 'RATE_LIMITED' });
    }
    expect((await get(`/api/inventory/${BUYER}`)).status).toBe(200);
    await post('/__e2e/steam/rate-limit', { seconds: 0 });
    expect((await get(`/api/partner-inventory/${BUYER}?token=${TOKEN}`)).status).toBe(200);
    expect((await post('/__e2e/steam/rate-limit', { seconds: -5 })).status).toBe(400);
  });

  it('session-down → 503 PLATFORM_SESSION_DOWN and /health degraded with HTTP 200 (never unhealthy)', async () => {
    await post('/__e2e/steam/session-down', { down: true });
    const res = await get(`/api/partner-inventory/${BUYER}?token=${TOKEN}`);
    expect(res.status).toBe(503);
    expect(res.body).toMatchObject({ result: 'UNREADABLE', code: 'PLATFORM_SESSION_DOWN' });
    const health = await get('/health');
    expect(health.status).toBe(200);
    expect(health.body.checks).toEqual([
      expect.objectContaining({ name: 'steam-platform-session', status: 'degraded' }),
    ]);
    expect(JSON.stringify(health.body)).not.toContain('unhealthy');
    await post('/__e2e/steam/session-down', { down: false });
    expect((await get('/health')).body.checks[0].status).toBe('healthy');
  });

  it('a private / unavailable / no-inventory profile is UNREADABLE, never a guessed READ', async () => {
    for (const visibility of ['PRIVATE', 'UNAVAILABLE', 'NO_INVENTORY']) {
      await post('/__e2e/steam/inventory', { steamId: BUYER, visibility });
      const res = await get(`/api/partner-inventory/${BUYER}?token=${TOKEN}`);
      expect(res.status, visibility).toBe(503);
      expect(res.body.result, visibility).toBe('UNREADABLE');
    }
  });

  it('validates steamId and token (400)', async () => {
    expect((await get(`/api/partner-inventory/123?token=${TOKEN}`)).status).toBe(400);
    expect((await get(`/api/partner-inventory/${BUYER}`)).status).toBe(400);
    expect((await get(`/api/partner-inventory/${BUYER}?token=${'a'.repeat(21)}`)).status).toBe(400);
    expect((await get(`/api/partner-inventory/${BUYER}?token=a%20b`)).status).toBe(400);
  });

  it('reverse lever: protected copy back to the seller; refused once unprotected', async () => {
    const asset = await delivered();
    const res = await post('/__e2e/steam/reverse', {
      fromSteamId: BUYER,
      toSteamId: SELLER,
      assetId: asset,
      newAssetId: '11111111001',
    });
    expect(res.status).toBe(200);
    expect(res.body.newAssetId).toBe('11111111001');
    const seller = (await get(`/api/inventory/${SELLER}`)).body;
    expect(seller.items.map((i: FakeInventoryItem) => i.assetId)).toEqual(['11111111001']);
    expect(certOf(seller.items[0])!.fields.itemId).toBe('11111111001');
    // a trade with protectionDays 0 cannot be reversed
    const t = await post('/__e2e/steam/trade', {
      fromSteamId: SELLER,
      toSteamId: OTHER,
      assetId: '11111111001',
      protectionDays: 0,
    });
    const r2 = await post('/__e2e/steam/reverse', {
      fromSteamId: OTHER,
      toSteamId: SELLER,
      assetId: t.body.newAssetId,
    });
    expect(r2.status).toBe(400);
  });

  it('reset clears the partner levers too; export / import carries them and the item fields', async () => {
    const asset = await delivered();
    await post('/__e2e/steam/link-invalid', { steamId: BUYER, token: TOKEN });
    await post('/__e2e/steam/partner-unavailable', { steamId: OTHER, unavailable: true });
    await post('/__e2e/steam/rate-limit', { seconds: 600 });
    await post('/__e2e/steam/session-down', { down: true });

    const snapshot = exportSteamState();
    expect(JSON.stringify(snapshot)).not.toContain(TOKEN);
    expect(snapshot.invalidTradeTokens[BUYER]).toHaveLength(1);
    expect(snapshot.partnerUnavailable).toEqual([OTHER]);
    expect(snapshot.platformSessionDown).toBe(true);
    const held = snapshot.inventories[BUYER].items.find((it) => it.assetId === asset)!;
    expect(held.protectedUntil).toBeTruthy();
    expect(held.trace).toBeTruthy();

    expect((await post('/__e2e/steam/reset', {})).status).toBe(200);
    expect(isPlatformSessionDown()).toBe(false);
    expect(isRateLimited()).toBe(false);
    expect((await get(`/api/partner-inventory/${OTHER}?token=${TOKEN}`)).status).toBe(200);

    importSteamState(JSON.parse(JSON.stringify(snapshot)));
    expect(exportSteamState()).toEqual(snapshot);
    expect((await get(`/api/partner-inventory/${BUYER}?token=${TOKEN}`)).status).toBe(503);
    await post('/__e2e/steam/session-down', { down: false });
    await post('/__e2e/steam/rate-limit', { seconds: 0 });
    expect((await get(`/api/partner-inventory/${BUYER}?token=${TOKEN}`)).status).toBe(422);
  });

  it('import refuses a damaged partner section and keeps the current state', () => {
    seedSeller();
    const before = exportSteamState();
    for (const bad of [
      { invalidTradeTokens: { [BUYER]: ['not-a-hash'] } },
      { partnerUnavailable: 'x' },
      { rateLimitedUntil: 'yesterday' },
      { platformSessionDown: 'yes' },
    ]) {
      expect(() => importSteamState({ ...before, ...bad })).toThrow();
      expect(exportSteamState()).toEqual(before);
    }
  });
});
