// T172i UI tour — part B2: new transaction wizard walk (seller), validation, real submit, double-click.
import { test, type Page } from '@playwright/test';
import { DESKTOP, MOBILE, loggedInContext, shot, watch, users } from './lib';

const NEXT = /İleri|Next/;

async function next(page: Page) {
  await page
    .getByRole('button', { name: NEXT })
    .last()
    .click({ timeout: 4000 })
    .catch(() => undefined);
  await page.waitForTimeout(800);
}

test('B2: wizard', async ({ browser }) => {
  test.setTimeout(20 * 60 * 1000);
  for (const [vpName, vp] of [
    ['d', DESKTOP],
    ['m', MOBILE],
  ] as const) {
    const ctx = await loggedInContext(browser, users.seller, vp);
    const page = await ctx.newPage();
    const w = watch(page);
    const tag = `seller-${vpName}`;
    await page.goto('/tr/transactions/new', { waitUntil: 'networkidle' });
    await page.waitForTimeout(1500);
    await shot(page, `B2-${tag}-wiz1`, w);
    // search box
    const search = page.locator('input[type="search"], input[placeholder]').first();
    await search.fill('zzzz').catch(() => undefined);
    await page.waitForTimeout(500);
    await shot(page, `B2-${tag}-wiz1-search-empty`, w, false);
    await search.fill('').catch(() => undefined);
    const items = page.locator('[role="radiogroup"] > *');
    const n = await items.count();
    if (n === 0) {
      await ctx.close();
      continue;
    }
    await items.nth(n - 1).click();
    await page.waitForTimeout(500);
    await shot(page, `B2-${tag}-wiz1-selected`, w);
    await next(page);
    await page.locator('#price').fill('0.5');
    await page.locator('#price').blur();
    await page.waitForTimeout(600);
    await shot(page, `B2-${tag}-wiz2-invalid`, w);
    await page.locator('#price').fill('12000');
    await page.locator('#price').blur();
    await page.waitForTimeout(600);
    await shot(page, `B2-${tag}-wiz2-toohigh`, w, false);
    await page.locator('#price').fill('100');
    await page.locator('#price').blur();
    await page.waitForTimeout(600);
    await shot(page, `B2-${tag}-wiz2-filled`, w);
    await next(page);
    await shot(page, `B2-${tag}-wiz3`, w);
    const steam = page.locator('input[placeholder="76561198XXXXXXXXX"]');
    if (await steam.count()) {
      await steam.fill('12345');
      await steam.blur();
      await next(page);
      await shot(page, `B2-${tag}-wiz3-invalid`, w);
      await steam.fill('76561198000000060');
      await steam.blur();
      await next(page);
      await shot(page, `B2-${tag}-wiz3-self`, w);
      if (process.env.TOUR_SELF === '1') {
        // Submit with the seller's own id: what does the backend say, and how is it shown?
        await page
          .getByRole('button', { name: /İşlemi Başlat|Start/ })
          .last()
          .click()
          .catch(() => undefined);
        await page.waitForTimeout(2500);
        await shot(page, `B2-${tag}-self-submit`, w);
      }
      await page
        .getByRole('button', { name: /Geri|Back/ })
        .last()
        .click()
        .catch(() => undefined);
      await page.waitForTimeout(600);
      await steam.fill('76561198000000061');
      await steam.blur();
    }
    await next(page);
    await shot(page, `B2-${tag}-wiz4`, w);
    if (vpName === 'd') {
      // Real submit with a double click (duplicate-submit check).
      const submit = page.getByRole('button', { name: /Oluştur|Başlat|Create/ }).last();
      await submit.dblclick({ timeout: 4000 }).catch(() => undefined);
      await page.waitForTimeout(3000);
      await shot(page, `B2-${tag}-after-submit`, w);
    }
    await ctx.close();
  }
});
