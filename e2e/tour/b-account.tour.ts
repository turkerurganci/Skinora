// T172i UI tour — part B: logged-in pages without a specific transaction state.
import { test, type Page } from '@playwright/test';
import { DESKTOP, MOBILE, loggedInContext, shot, watch, users, type TourUser } from './lib';

const PAGES: [string, string][] = [
  ['dashboard', '/dashboard'],
  ['txlist', '/transactions'],
  ['notifications', '/notifications'],
  ['profile', '/profile'],
  ['settings', '/settings'],
  ['public-other', '/users/76561198000000061'],
  ['new', '/transactions/new'],
];

async function visitAll(
  browser: import('@playwright/test').Browser,
  u: TourUser,
  tag: string,
  locs: string[],
  vps: [string, { width: number; height: number }][],
) {
  for (const [vpName, vp] of vps) {
    for (const loc of locs) {
      const ctx = await loggedInContext(browser, u, vp);
      const page = await ctx.newPage();
      const w = watch(page);
      for (const [name, path] of PAGES) {
        await page.goto(`/${loc}${path}`, { waitUntil: 'networkidle' }).catch(() => undefined);
        await page.waitForTimeout(800);
        await shot(page, `B-${tag}-${name}-${loc}-${vpName}`, w);
      }
      await ctx.close();
    }
  }
}

async function wizard(page: Page, w: ReturnType<typeof watch>, tag: string) {
  await page.goto('/tr/transactions/new', { waitUntil: 'networkidle' });
  await page.waitForTimeout(1500);
  await shot(page, `B-${tag}-wiz1`, w);
  const items = page.locator('[role="radiogroup"] > *');
  const n = await items.count();
  if (n === 0) return;
  await items.nth(n - 1).click();
  await page.waitForTimeout(500);
  await shot(page, `B-${tag}-wiz1-selected`, w);
  await page
    .getByRole('button', { name: /İleri|Devam|Next/ })
    .last()
    .click()
    .catch(() => undefined);
  await page.waitForTimeout(800);
  await shot(page, `B-${tag}-wiz2-empty`, w);
  // invalid price first (form validation)
  await page
    .locator('#price')
    .fill('0.5')
    .catch(() => undefined);
  await page
    .getByRole('button', { name: /İleri|Devam|Next/ })
    .last()
    .click()
    .catch(() => undefined);
  await page.waitForTimeout(500);
  await shot(page, `B-${tag}-wiz2-invalid`, w);
  await page
    .locator('#price')
    .fill('100')
    .catch(() => undefined);
  await page.waitForTimeout(500);
  await shot(page, `B-${tag}-wiz2-filled`, w);
  await page
    .getByRole('button', { name: /İleri|Devam|Next/ })
    .last()
    .click()
    .catch(() => undefined);
  await page.waitForTimeout(800);
  await shot(page, `B-${tag}-wiz3`, w);
  const steam = page.locator('input[placeholder="76561198XXXXXXXXX"]');
  if (await steam.count()) {
    await steam.fill('12345');
    await page
      .getByRole('button', { name: /İleri|Devam|Next/ })
      .last()
      .click()
      .catch(() => undefined);
    await page.waitForTimeout(500);
    await shot(page, `B-${tag}-wiz3-invalid`, w);
    await steam.fill('76561198000000061');
  }
  await page
    .getByRole('button', { name: /İleri|Devam|Next/ })
    .last()
    .click()
    .catch(() => undefined);
  await page.waitForTimeout(800);
  await shot(page, `B-${tag}-wiz4`, w);
}

test('B: account pages', async ({ browser }) => {
  test.setTimeout(40 * 60 * 1000);
  const both: [string, { width: number; height: number }][] = [
    ['d', DESKTOP],
    ['m', MOBILE],
  ];
  await visitAll(browser, users.seller, 'seller', ['tr', 'en'], both);
  await visitAll(browser, users.buyer, 'buyer', ['tr'], [['d', DESKTOP]]);
  await visitAll(browser, users.empty, 'empty', ['tr'], both);
  await visitAll(browser, users.noMa, 'noma', ['tr'], [['d', DESKTOP]]);
  // ES / ZH samples for the seller dashboard + new.
  for (const loc of ['es', 'zh']) {
    const ctx = await loggedInContext(browser, users.seller, DESKTOP);
    const page = await ctx.newPage();
    const w = watch(page);
    for (const [name, path] of PAGES.filter(([n]) =>
      ['dashboard', 'new', 'settings'].includes(n),
    )) {
      await page.goto(`/${loc}${path}`, { waitUntil: 'networkidle' });
      await page.waitForTimeout(800);
      await shot(page, `B-seller-${name}-${loc}-d`, w);
    }
    await ctx.close();
  }
  // Fresh user: ToS / 18+ modal.
  for (const [vpName, vp] of both) {
    const ctx = await loggedInContext(browser, users.fresh, vp);
    const page = await ctx.newPage();
    const w = watch(page);
    await page.goto('/tr/dashboard', { waitUntil: 'networkidle' });
    await page.waitForTimeout(1500);
    await shot(page, `B-fresh-dashboard-tr-${vpName}`, w, false);
    await page.goto('/tr/transactions/new', { waitUntil: 'networkidle' });
    await page.waitForTimeout(1500);
    await shot(page, `B-fresh-new-tr-${vpName}`, w, false);
    await ctx.close();
  }
  // Wizard walk (seller, desktop + mobile).
  for (const [vpName, vp] of both) {
    const ctx = await loggedInContext(browser, users.seller, vp);
    const page = await ctx.newPage();
    const w = watch(page);
    await wizard(page, w, `seller-${vpName}`);
    await ctx.close();
  }
});
