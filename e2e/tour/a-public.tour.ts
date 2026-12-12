// T172i UI tour — part A: visitor (no login) pages, auth/*, legal, 404; TR+EN full, ES+ZH sample.
import { test } from '@playwright/test';
import { DESKTOP, MOBILE, loggedInContext, shot, watch } from './lib';

const PAGES: [string, string][] = [
  ['home', ''],
  ['login', '/auth/login'],
  ['callback', '/auth/callback'],
  ['agegate', '/auth/age-gate'],
  ['ma', '/auth/mobile-authenticator'],
  ['geoblock', '/auth/geo-block'],
  ['sanctions', '/auth/sanctions'],
  ['suspended', '/auth/suspended'],
  ['terms', '/terms'],
  ['privacy', '/privacy'],
  ['support', '/support'],
  ['404', '/bu-sayfa-yok'],
  ['dashboard-anon', '/dashboard'],
  ['tx-anon', '/transactions/f78fe12b-c130-4d9a-99c8-01ee60d3c4c4'],
  ['invite-anon', '/invite/abc123'],
  ['user-public-anon', '/users/76561198000000060'],
];

test('A: public pages', async ({ browser }) => {
  test.setTimeout(30 * 60 * 1000);
  for (const [vpName, vp] of [
    ['d', DESKTOP],
    ['m', MOBILE],
  ] as const) {
    for (const loc of ['tr', 'en']) {
      const ctx = await loggedInContext(browser, null, vp);
      const page = await ctx.newPage();
      const w = watch(page);
      for (const [name, path] of PAGES) {
        await page.goto(`/${loc}${path}`, { waitUntil: 'networkidle' }).catch(() => undefined);
        await shot(page, `A-${name}-${loc}-${vpName}`, w);
      }
      await ctx.close();
    }
  }
  // ES + ZH samples: home + login + tx-anon at desktop, home at mobile.
  for (const loc of ['es', 'zh']) {
    const ctx = await loggedInContext(browser, null, DESKTOP);
    const page = await ctx.newPage();
    const w = watch(page);
    for (const [name, path] of PAGES.filter(([n]) =>
      ['home', 'login', 'terms', '404'].includes(n),
    )) {
      await page.goto(`/${loc}${path}`, { waitUntil: 'networkidle' }).catch(() => undefined);
      await shot(page, `A-${name}-${loc}-d`, w);
    }
    await ctx.close();
    const mctx = await loggedInContext(browser, null, MOBILE);
    const mp = await mctx.newPage();
    const mw = watch(mp);
    await mp.goto(`/${loc}`, { waitUntil: 'networkidle' });
    await shot(mp, `A-home-${loc}-m`, mw);
    await mctx.close();
  }
  // Root without locale + accept-language behaviour.
  const ctx = await loggedInContext(browser, null, DESKTOP, 'tr-TR');
  const page = await ctx.newPage();
  const w = watch(page);
  await page.goto('/', { waitUntil: 'networkidle' });
  await shot(page, `A-root-trbrowser-d`, w, false);
  await ctx.close();
});
