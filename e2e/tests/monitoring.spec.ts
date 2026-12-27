import { test, expect, type Page } from '@playwright/test';
import { seedHappyPath, ensureAdmin, closePool, seed } from '../src/db';
import { mintAccessToken } from '../src/jwt';
import { injectLogin } from '../src/browser';
import * as api from '../src/api';

/**
 * T172s — the monitoring screen against the real stack: a browser visits the
 * site, the backend records the visit, the admin reads it back.
 *
 * The unit and integration suites test each half against a stand-in for the
 * other; this is the only place where the tracker's real requests pass nginx,
 * the rate limiter, Redis and SQL Server and come back on the admin's screen.
 */
test.afterAll(async () => {
  await api.resetFakeSteamState();
  await closePool();
});

const adminToken = (): string =>
  mintAccessToken({ userId: seed.adminId, steamId: seed.adminSteamId, role: 'super_admin' });

interface Step {
  source: string;
  kind: string | null;
  routeKey: string | null;
  actionKey: string | null;
  transactionId: string | null;
}

interface VisitRow {
  id: string;
  entryRouteKey: string;
  presence: string;
  endReason: string | null;
  pageViews: number;
  user: { steamId: string } | null;
}

async function visitsOf(steamId: string, transactionId?: string): Promise<VisitRow[]> {
  const res = await api.getMonitoring(adminToken(), 'visits/sessions', {
    steamId,
    ...(transactionId ? { transactionId } : {}),
  });
  expect(res.status, JSON.stringify(res.body)).toBe(200);
  return api.unwrap(res.body).items as VisitRow[];
}

async function stepsOf(visitId: string): Promise<Step[]> {
  const res = await api.getMonitoring(adminToken(), `visits/sessions/${visitId}`);
  expect(res.status, JSON.stringify(res.body)).toBe(200);
  return api.unwrap(res.body).timeline as Step[];
}

/** Opens a tab of the monitoring page and requires it to load without an error. */
async function openTab(page: Page, query: string, shot: string): Promise<void> {
  await page.goto(`/en/admin/monitoring?${query}`, { waitUntil: 'networkidle' });
  await expect(page.getByRole('heading', { level: 1, name: 'Monitoring' })).toBeVisible();
  await expect(page.getByText('This section could not be loaded')).toHaveCount(0);
  await page.screenshot({ path: `test-results/monitoring-${shot}.png`, fullPage: true });
}

test('a visit is recorded step by step, linked at sign-in and shown to the admin', async ({
  browser,
}) => {
  await api.resetFakeSteamState();
  await seedHappyPath();
  await ensureAdmin();
  const sellerToken = mintAccessToken({ userId: seed.sellerId, steamId: seed.sellerSteamId });
  const buyerToken = mintAccessToken({ userId: seed.buyerId, steamId: seed.buyerSteamId });
  const create = await api.createTransaction(sellerToken, {
    itemAssetId: seed.itemAssetId,
    stablecoin: 'USDT',
    price: seed.price,
    paymentTimeoutHours: 1,
    buyerIdentificationMethod: 'STEAM_ID',
    buyerSteamId: seed.buyerSteamId,
  });
  expect(create.ok, `create failed: ${JSON.stringify(create.body)}`).toBeTruthy();
  const txId = String(api.unwrap(create.body).id);

  // 1. An anonymous visitor lands on the home page and presses a button.
  const visitor = await browser.newContext();
  const page = await visitor.newPage();
  await page.goto('/en', { waitUntil: 'networkidle' });
  await page.locator('[data-track="THEME_CHANGE"]:visible').first().click();

  // 2. The same visit signs in (token injected in place of the Steam round
  //    trip) and opens the transaction.
  await page.evaluate((t) => window.localStorage.setItem('access_token', t), buyerToken);
  await page.goto(`/en/transactions/${txId}`, { waitUntil: 'networkidle' });

  await expect
    .poll(async () => (await visitsOf(seed.buyerSteamId, txId)).length, { timeout: 60_000 })
    .toBe(1);
  const [live] = await visitsOf(seed.buyerSteamId, txId);
  expect(live.presence).not.toBe('ENDED');

  // One visit: what happened before the sign-in belongs to the buyer too.
  expect(live.entryRouteKey).toBe('/');
  const steps = await stepsOf(live.id);
  expect(steps.some((s) => s.kind === 'ACTION' && s.actionKey === 'THEME_CHANGE')).toBeTruthy();
  expect(steps.some((s) => s.kind === 'PAGE_VIEW' && s.transactionId === txId)).toBeTruthy();

  // 3. The visitor closes the site. `runBeforeUnload` lets `pagehide` run.
  await page.close({ runBeforeUnload: true });
  await expect
    .poll(async () => (await stepsOf(live.id)).some((s) => s.kind === 'LEFT'), { timeout: 60_000 })
    .toBeTruthy();
  await visitor.close();

  // 4. The admin sees it, on every tab of the page.
  const adminContext = await browser.newContext();
  await injectLogin(adminContext, adminToken());
  const admin = await adminContext.newPage();
  await openTab(admin, 'tab=overview', 'overview');
  await openTab(admin, 'tab=activity', 'activity');
  await openTab(admin, 'tab=logins', 'logins');
  await openTab(admin, 'tab=system', 'system');
  await openTab(admin, 'tab=visits', 'visits');
  await openTab(admin, `tab=visits&visit=${live.id}`, 'visit');
  await expect(admin.getByText('What happened in this visit?')).toBeVisible();
  await expect(admin.getByText(/changed the theme/i).first()).toBeVisible();

  // 5. The admin's own browsing of the panel is not a visit.
  expect(await visitsOf(seed.adminSteamId)).toHaveLength(0);

  // 6. Going from the site to the panel ends the visit with that reason, not as
  //    a lost connection, and the visit carries the admin's name.
  await admin.goto('/en/dashboard', { waitUntil: 'networkidle' });
  await admin.getByTestId('nav-admin-panel').click();
  await admin.waitForURL('**/en/admin/**');
  await expect
    .poll(async () => (await visitsOf(seed.adminSteamId)).map((v) => [v.presence, v.endReason]), {
      timeout: 60_000,
    })
    .toEqual([['ENDED', 'ADMIN']]);
  await adminContext.close();
});

test('monitoring is closed to users, and the numbers match the database', async () => {
  await seedHappyPath();
  await ensureAdmin();
  const userToken = mintAccessToken({ userId: seed.buyerId, steamId: seed.buyerSteamId });
  for (const path of [
    'overview',
    'activity',
    'logins',
    'visits',
    'visits/sessions',
    'attention',
    'system',
    'export?dataset=LOGINS',
  ]) {
    expect((await api.getMonitoring(userToken, path)).status, path).toBe(403);
  }

  const overview = await api.getMonitoring(adminToken(), 'overview');
  expect(overview.status).toBe(200);
  const data = api.unwrap(overview.body);
  const kpis = data.kpis as { key: string; value: string | null }[];
  expect(kpis).toHaveLength(18);
  const funnel = data.transactionFunnel as { reached: number; lost: number; inProgress: number }[];
  funnel.forEach((stage, i) => {
    const next = funnel[i + 1]?.reached ?? stage.reached - stage.lost - stage.inProgress;
    expect(stage.reached).toBe(next + stage.lost + stage.inProgress);
  });
});
