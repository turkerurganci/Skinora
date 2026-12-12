// T172i UI tour — part D: probe whether a seller can accept their own STEAM_ID listing, and see it in the UI.
import { test } from '@playwright/test';
import * as api from '../src/api';
import { seed } from '../src/db';
import { DESKTOP, db, closeDb, loggedInContext, shot, tokenFor, users, watch } from './lib';

test('D: self-trade probe', async ({ browser }) => {
  const p = await db();
  const r = await p
    .request()
    .query(
      `SELECT TOP 1 CAST(Id AS varchar(40)) id FROM Transactions WHERE SellerId=BuyerId AND Status='CREATED' ORDER BY CreatedAt DESC`,
    );
  const id = r.recordset[0]?.id as string;
  console.log('self tx', id);
  const ctx = await loggedInContext(browser, users.seller, DESKTOP);
  const page = await ctx.newPage();
  const w = watch(page);
  await page.goto(`/tr/transactions/${id}`, { waitUntil: 'networkidle' });
  await page.waitForTimeout(1000);
  await shot(page, 'D-selftrade-seller-view', w);
  const sT = tokenFor(users.seller);
  const det = await api.getTransaction(sT, id);
  const d = api.unwrap(det.body);
  console.log(
    'role/canAccept',
    JSON.stringify({ role: d.role ?? d.viewerRole, available: d.availableActions ?? d.actions }),
  );
  const acc = await api.acceptTransaction(
    sT,
    id,
    seed.buyerRefundAddress,
    'https://steamcommunity.com/tradeoffer/new/?partner=39734332&token=SELFTOKEN',
  );
  console.log('self accept', acc.status, JSON.stringify(acc.body).slice(0, 400));
  await page.reload({ waitUntil: 'networkidle' });
  await page.waitForTimeout(1000);
  await shot(page, 'D-selftrade-after-accept', w);
  await ctx.close();
  await closeDb();
});
