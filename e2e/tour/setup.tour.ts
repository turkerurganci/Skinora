// T172i UI tour — seeds users/items and drives one transaction per state through the REAL backend.
import { test, expect } from '@playwright/test';
import sql from 'mssql';
import {
  seedHappyPath,
  seedEthereumPayoutAddress,
  ensureAdmin,
  backdateDeadline,
  releaseProtectionAndOpenSettlement,
  seed,
} from '../src/db';
import * as api from '../src/api';
import { db, closeDb, users, tokenFor, writeState } from './lib';

const ITEMS: { key: string; name: string; type: string; exterior: string; catalog: string }[] = [
  {
    key: 'created',
    name: 'AK-47 | Redline (Field-Tested)',
    type: 'Rifle',
    exterior: 'Field-Tested',
    catalog: 'AK47_REDLINE',
  },
  {
    key: 'createdMulti',
    name: 'AWP | Asiimov (Field-Tested)',
    type: 'Sniper Rifle',
    exterior: 'Field-Tested',
    catalog: 'AWP_ASIIMOV',
  },
  {
    key: 'accepted',
    name: 'M4A1-S | Printstream (Minimal Wear)',
    type: 'Rifle',
    exterior: 'Minimal Wear',
    catalog: 'AK47_REDLINE',
  },
  {
    key: 'confirmedTron',
    name: 'USP-S | Kill Confirmed (Minimal Wear)',
    type: 'Pistol',
    exterior: 'Minimal Wear',
    catalog: 'AK47_REDLINE',
  },
  {
    key: 'confirmedEth',
    name: 'Glock-18 | Fade (Factory New)',
    type: 'Pistol',
    exterior: 'Factory New',
    catalog: 'AWP_ASIIMOV',
  },
  {
    key: 'paid',
    name: 'Desert Eagle | Blaze (Factory New)',
    type: 'Pistol',
    exterior: 'Factory New',
    catalog: 'AK47_REDLINE',
  },
  {
    key: 'traded',
    name: 'AK-47 | Fire Serpent (Field-Tested)',
    type: 'Rifle',
    exterior: 'Field-Tested',
    catalog: 'AK47_REDLINE',
  },
  {
    key: 'delivered',
    name: 'AWP | Dragon Lore (Battle-Scarred)',
    type: 'Sniper Rifle',
    exterior: 'Battle-Scarred',
    catalog: 'AWP_ASIIMOV',
  },
  {
    key: 'completed',
    name: 'M4A4 | Howl (Field-Tested)',
    type: 'Rifle',
    exterior: 'Field-Tested',
    catalog: 'AK47_REDLINE',
  },
  {
    key: 'cancelledSeller',
    name: 'P250 | Asiimov (Field-Tested)',
    type: 'Pistol',
    exterior: 'Field-Tested',
    catalog: 'AWP_ASIIMOV',
  },
  {
    key: 'timeoutPayment',
    name: 'Five-SeveN | Hyper Beast (Minimal Wear)',
    type: 'Pistol',
    exterior: 'Minimal Wear',
    catalog: 'AK47_REDLINE',
  },
  {
    key: 'timeoutDelivery',
    name: 'MP9 | Starlight Protector (Minimal Wear)',
    type: 'SMG',
    exterior: 'Minimal Wear',
    catalog: 'AK47_REDLINE',
  },
  {
    key: 'dispute',
    name: 'Galil AR | Chatterbox (Field-Tested)',
    type: 'Rifle',
    exterior: 'Field-Tested',
    catalog: 'AK47_REDLINE',
  },
  {
    key: 'hold',
    name: 'FAMAS | Roll Cage (Minimal Wear)',
    type: 'Rifle',
    exterior: 'Minimal Wear',
    catalog: 'AK47_REDLINE',
  },
  {
    key: 'flagged',
    name: 'StatTrak™ AK-47 | Neon Rider (Factory New)',
    type: 'Rifle',
    exterior: 'Factory New',
    catalog: 'AK47_REDLINE',
  },
  {
    key: 'wrongToken',
    name: 'AUG | Akihabara Accept (Field-Tested)',
    type: 'Rifle',
    exterior: 'Field-Tested',
    catalog: 'AK47_REDLINE',
  },
  {
    key: 'underpaid',
    name: 'SSG 08 | Dragonfire (Minimal Wear)',
    type: 'Sniper Rifle',
    exterior: 'Minimal Wear',
    catalog: 'AWP_ASIIMOV',
  },
  {
    key: 'cancelledBuyer',
    name: 'Nova | Hyper Beast (Field-Tested)',
    type: 'Shotgun',
    exterior: 'Field-Tested',
    catalog: 'AK47_REDLINE',
  },
  {
    key: 'timeoutAccept',
    name: 'MAC-10 | Neon Rider (Minimal Wear)',
    type: 'SMG',
    exterior: 'Minimal Wear',
    catalog: 'AK47_REDLINE',
  },
  {
    key: 'spare',
    name: 'Sawed-Off | The Kraken (Factory New)',
    type: 'Shotgun',
    exterior: 'Factory New',
    catalog: 'AWP_ASIIMOV',
  },
];
const assetOf = (i: number) => String(22220000001 + i);
const classOf = (i: number) => String(910000000 + i);

async function insertUser(
  u: { id: string; steamId: string; name: string },
  opts: { tos: boolean; ma: boolean },
) {
  const p = await db();
  await p
    .request()
    .input('id', sql.UniqueIdentifier, u.id)
    .input('steamId', sql.NVarChar(20), u.steamId)
    .input('name', sql.NVarChar(100), u.name)
    .input('tos', sql.Bit, opts.tos ? 1 : 0)
    .input('ma', sql.Bit, opts.ma ? 1 : 0)
    .query(
      `DELETE FROM Notifications WHERE UserId=@id; DELETE FROM UserWalletAddresses WHERE UserId=@id;
       DELETE FROM MarketplaceAccounts WHERE UserId=@id; DELETE FROM Users WHERE Id=@id;
       INSERT INTO Users (Id, SteamId, SteamDisplayName, PreferredLanguage, MobileAuthenticatorVerified, SteamAccountCreatedAt,
         CompletedTransactionCount, IsDeactivated, IsSuspended, IsDeleted, TosAcceptedVersion, TosAcceptedAt, AgeConfirmedAt, CreatedAt, UpdatedAt)
       VALUES (@id, @steamId, @name, 'tr', @ma, DATEADD(DAY,-400,SYSUTCDATETIME()), 0, 0, 0, 0,
         CASE WHEN @tos=1 THEN '1.0' END, CASE WHEN @tos=1 THEN SYSUTCDATETIME() END, CASE WHEN @tos=1 THEN SYSUTCDATETIME() END,
         SYSUTCDATETIME(), SYSUTCDATETIME());`,
    );
}

test('setup: seed + one transaction per state', async () => {
  test.setTimeout(40 * 60 * 1000);
  // Real rate limits stay on (user-write 20/min); the setup waits them out.
  const realFetch = globalThis.fetch;
  globalThis.fetch = (async (input: RequestInfo | URL, init?: RequestInit) => {
    for (;;) {
      const res = await realFetch(input, init);
      if (res.status !== 429) return res;
      const wait = Number(res.headers.get('retry-after') || '10');
      console.log(`429 on ${String(input)} — waiting ${wait}s`);
      await new Promise((r) => setTimeout(r, (wait + 1) * 1000));
    }
  }) as typeof fetch;
  const p = await db();
  await api.resetFakeSteamState();
  await seedHappyPath();
  await seedEthereumPayoutAddress();
  await ensureAdmin();
  await insertUser(users.fresh, { tos: false, ma: true });
  await insertUser(users.noMa, { tos: true, ma: false });
  await insertUser(users.empty, { tos: true, ma: true });
  await api.setFakeTradeHold(users.noMa.steamId, { active: false });

  // Limits that a 20-transaction tour would trip (harness-style admin settings).
  await p.request().query(`UPDATE SystemSettings SET Value='100', UpdatedAt=SYSUTCDATETIME()
     WHERE [Key] IN ('max_concurrent_transactions','high_volume_count_threshold','cancel_limit_count')`);
  await p
    .request()
    .query(
      `UPDATE SystemSettings SET Value='1000000', UpdatedAt=SYSUTCDATETIME() WHERE [Key]='high_volume_amount_threshold'`,
    );
  // Seller's real-looking display name for the tour.
  await p.request()
    .query(`UPDATE Users SET SteamDisplayName=N'kAzE_trader' WHERE Id='${users.seller.id}';
     UPDATE Users SET SteamDisplayName=N'Mert.cs2' WHERE Id='${users.buyer.id}';`);
  // T172i S4-5 — the tour runs in Turkish. The shared e2e seed stores 'en', and a
  // notification is rendered in the recipient's language when it is created, so
  // without this the whole TR notification list came out in English (a real
  // user's language is synced from the UI on sign-in, before any notification).
  await p.request().query(`UPDATE Users SET PreferredLanguage='tr'
     WHERE Id IN ('${users.seller.id}', '${users.buyer.id}');
     DELETE FROM Notifications WHERE UserId IN ('${users.seller.id}', '${users.buyer.id}');`);

  // Items + price caches.
  for (const it of ITEMS) {
    await p.request().input('name', sql.NVarChar(200), it.name)
      .query(`DELETE FROM ItemPriceCaches WHERE MarketHashName=@name;
        INSERT INTO ItemPriceCaches (Id, MarketHashName, MedianPrice, LowestPrice, FetchedAt, Source, CreatedAt, UpdatedAt)
        VALUES (NEWID(), @name, 100.00, 98.50, SYSUTCDATETIME(), 'STEAM_MARKET', SYSUTCDATETIME(), SYSUTCDATETIME());`);
  }
  const inv = await api.setFakeInventory(seed.sellerSteamId, {
    items: [
      {
        catalog: 'AK47_REDLINE',
        assetId: seed.itemAssetId,
        name: seed.itemMarketHashName,
        marketHashName: seed.itemMarketHashName,
      },
      {
        catalog: 'AWP_ASIIMOV',
        assetId: seed.secondItemAssetId,
        name: seed.secondItemMarketHashName,
        marketHashName: seed.secondItemMarketHashName,
      },
      ...ITEMS.map((it, i) => ({
        catalog: it.catalog,
        assetId: assetOf(i),
        classId: classOf(i),
        name: it.name,
        marketHashName: it.name,
        type: it.type,
        exterior: it.exterior,
      })),
    ],
  } as never);
  expect(inv.ok, JSON.stringify(inv.body)).toBeTruthy();

  const sT = tokenFor(users.seller);
  const bT = tokenFor(users.buyer);
  const aT = tokenFor(users.admin, 'super_admin');
  const ids: Record<string, string> = {};
  const idx = (k: string) => ITEMS.findIndex((x) => x.key === k);

  async function create(k: string, opts: { price?: string; networks?: string[] } = {}) {
    const r = await api.createTransaction(sT, {
      itemAssetId: assetOf(idx(k)),
      stablecoin: 'USDT',
      price: opts.price ?? '100.00',
      paymentTimeoutHours: 1,
      buyerIdentificationMethod: 'STEAM_ID',
      buyerSteamId: seed.buyerSteamId,
      ...(opts.networks ? { acceptedNetworks: opts.networks } : {}),
    });
    expect(r.ok, `create ${k}: ${JSON.stringify(r.body)}`).toBeTruthy();
    ids[k] = String(api.unwrap(r.body).id);
    return ids[k];
  }
  async function accept(k: string, network?: 'TRON' | 'ETHEREUM') {
    const r = await api.acceptTransaction(
      bT,
      ids[k],
      network === 'ETHEREUM' ? seed.buyerEthereumRefundAddress : seed.buyerRefundAddress,
      seed.buyerTradeUrl,
      network,
    );
    expect(r.ok, `accept ${k}: ${JSON.stringify(r.body)}`).toBeTruthy();
  }
  async function ready(k: string) {
    const r = await api.confirmReady(sT, ids[k]);
    expect(r.ok, `ready ${k}: ${JSON.stringify(r.body)}`).toBeTruthy();
  }
  async function pay(k: string, amount?: string) {
    const r = await api.payViaFake(ids[k], amount ? { amount } : undefined);
    expect(r.ok, `pay ${k}: ${JSON.stringify(r.body)}`).toBeTruthy();
  }
  async function waitFor(k: string, status: string, tok = bT, ms = 120_000) {
    const s = await api.pollStatus(tok, ids[k], status, { timeoutMs: ms });
    expect(s, `${k} -> ${status}`).toBe(status);
  }
  const toPaid = async (k: string, network?: 'TRON' | 'ETHEREUM', networks?: string[]) => {
    await create(k, { networks });
    await accept(k, network);
    await ready(k);
    await pay(k);
    await waitFor(k, 'PAYMENT_RECEIVED');
  };

  await create('created');
  await create('createdMulti', { networks: ['TRON', 'ETHEREUM'] });
  await create('accepted');
  await accept('accepted');
  await create('confirmedTron');
  await accept('confirmedTron');
  await ready('confirmedTron');
  await create('confirmedEth', { networks: ['TRON', 'ETHEREUM'] });
  await accept('confirmedEth', 'ETHEREUM');
  await ready('confirmedEth');

  await toPaid('paid');
  await toPaid('traded');
  const tradeT = await api.simulateFakeTrade(
    seed.sellerSteamId,
    seed.buyerSteamId,
    assetOf(idx('traded')),
  );
  expect(tradeT.ok).toBeTruthy();

  await toPaid('delivered');
  const tradeD = await api.simulateFakeTrade(
    seed.sellerSteamId,
    seed.buyerSteamId,
    assetOf(idx('delivered')),
  );
  expect(tradeD.ok).toBeTruthy();
  expect((await api.confirmReceipt(bT, ids.delivered)).ok).toBeTruthy();

  await toPaid('completed', 'ETHEREUM', ['TRON', 'ETHEREUM']);
  const tradeC = await api.simulateFakeTrade(
    seed.sellerSteamId,
    seed.buyerSteamId,
    assetOf(idx('completed')),
  );
  expect(tradeC.ok).toBeTruthy();
  expect((await api.confirmReceipt(bT, ids.completed)).ok).toBeTruthy();
  await waitFor('completed', 'ITEM_DELIVERED');
  await releaseProtectionAndOpenSettlement(ids.completed, api.newAssetIdOf(tradeC));

  await create('cancelledSeller');
  expect(
    (
      await api.cancelTransaction(
        sT,
        ids.cancelledSeller,
        'Fiyati yanlis girdim, yeniden listeleyecegim.',
      )
    ).ok,
  ).toBeTruthy();
  await create('cancelledBuyer');
  await accept('cancelledBuyer');
  const cb = await api.cancelTransaction(
    bT,
    ids.cancelledBuyer,
    'Vazgectim, baska bir esya alacagim.',
  );
  console.log('buyer cancel', cb.status, JSON.stringify(cb.body));

  await create('timeoutAccept');
  await backdateDeadline(ids.timeoutAccept, 'AcceptDeadline');
  await create('timeoutPayment');
  await accept('timeoutPayment');
  await ready('timeoutPayment');
  await backdateDeadline(ids.timeoutPayment, 'PaymentDeadline');

  await toPaid('timeoutDelivery');
  await backdateDeadline(ids.timeoutDelivery, 'DeliveryDeadline');

  await toPaid('dispute');
  await toPaid('hold');
  const hold = await api.applyEmergencyHold(aT, ids.hold, 'Supheli hareket incelemesi (tur).');
  console.log('hold', hold.status, JSON.stringify(hold.body));

  const fl = await api.createTransaction(sT, {
    itemAssetId: assetOf(idx('flagged')),
    stablecoin: 'USDT',
    price: '450.00',
    paymentTimeoutHours: 1,
    buyerIdentificationMethod: 'STEAM_ID',
    buyerSteamId: seed.buyerSteamId,
  });
  console.log('flagged create', fl.status, JSON.stringify(fl.body).slice(0, 300));
  if (fl.ok) ids.flagged = String(api.unwrap(fl.body).id);

  await create('wrongToken');
  await accept('wrongToken');
  await ready('wrongToken');
  const wt = await api.payWrongTokenViaFake(ids.wrongToken);
  console.log('wrong token', wt.status, JSON.stringify(wt.body).slice(0, 200));

  await create('underpaid');
  await accept('underpaid');
  await ready('underpaid');
  const det = await api.getTransaction(bT, ids.underpaid);
  const exp = Number((api.unwrap(det.body).payment as { expectedAmount: string }).expectedAmount);
  const up = await api.payViaFake(ids.underpaid, { amount: (exp - 20).toFixed(6) });
  console.log('underpaid', up.status, JSON.stringify(up.body).slice(0, 200));

  // T172i doğrulama tur 1 — davet ekranı (S07 açık bağlantı) görüntüsü için bir açık
  // bağlantılı işlem; anahtar `inviteToken` (/tr/invite/{inviteToken}).
  await p
    .request()
    .query(
      `UPDATE SystemSettings SET Value='true', UpdatedAt=SYSUTCDATETIME() WHERE [Key]='open_link_enabled'`,
    );
  const ol = await api.createTransaction(sT, {
    itemAssetId: assetOf(idx('spare')),
    stablecoin: 'USDT',
    price: '75.00',
    paymentTimeoutHours: 1,
    buyerIdentificationMethod: 'OPEN_LINK',
  } as never);
  if (ol.ok) {
    const inviteUrl = String((api.unwrap(ol.body) as { inviteUrl?: string }).inviteUrl ?? '');
    ids.inviteToken = inviteUrl.split('/invite/')[1] ?? '';
  } else {
    console.log('open link', ol.status, JSON.stringify(ol.body).slice(0, 200));
  }

  writeState(ids);
  for (const k of ['timeoutAccept', 'timeoutPayment', 'timeoutDelivery']) {
    console.log(
      k,
      await api
        .pollStatus(bT, ids[k], 'CANCELLED_TIMEOUT', { timeoutMs: 60_000 })
        .catch((e) => String(e)),
    );
  }
  console.log(JSON.stringify(ids, null, 2));
  await closeDb();
});
