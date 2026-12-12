// T172i UI tour — part C: transaction detail per state x role x viewport; interactive forms; error states.
import { test } from '@playwright/test';
import { DESKTOP, MOBILE, loggedInContext, readState, shot, watch, users } from './lib';

test('C: transaction states', async ({ browser }) => {
  test.setTimeout(45 * 60 * 1000);
  const ids = readState();
  const both: [string, { width: number; height: number }][] = [
    ['d', DESKTOP],
    ['m', MOBILE],
  ];

  const skipStates = process.env.TOUR_C_FROM === '4';
  // 1) Every state, both roles, both viewports, TR.
  if (!skipStates)
    for (const [role, u] of [
      ['seller', users.seller],
      ['buyer', users.buyer],
    ] as const) {
      for (const [vpName, vp] of both) {
        const ctx = await loggedInContext(browser, u, vp);
        const page = await ctx.newPage();
        const w = watch(page);
        for (const [k, id] of Object.entries(ids)) {
          await page
            .goto(`/tr/transactions/${id}`, { waitUntil: 'networkidle' })
            .catch(() => undefined);
          await page.waitForTimeout(900);
          await shot(page, `C-${k}-${role}-tr-${vpName}`, w);
        }
        await ctx.close();
      }
    }
  // 2) EN pass for the money-relevant states (desktop buyer + seller).
  if (!skipStates)
    for (const [role, u] of [
      ['seller', users.seller],
      ['buyer', users.buyer],
    ] as const) {
      const ctx = await loggedInContext(browser, u, DESKTOP);
      const page = await ctx.newPage();
      const w = watch(page);
      for (const k of [
        'created',
        'createdMulti',
        'accepted',
        'confirmedTron',
        'confirmedEth',
        'paid',
        'delivered',
        'completed',
        'timeoutDelivery',
        'hold',
        'flagged',
        'wrongToken',
        'underpaid',
      ]) {
        if (!ids[k]) continue;
        await page
          .goto(`/en/transactions/${ids[k]}`, { waitUntil: 'networkidle' })
          .catch(() => undefined);
        await page.waitForTimeout(900);
        await shot(page, `C-${k}-${role}-en-d`, w);
      }
      await ctx.close();
    }
  // 3) A third party.
  if (!skipStates) {
    const ctx = await loggedInContext(browser, users.empty, DESKTOP);
    const page = await ctx.newPage();
    const w = watch(page);
    for (const k of ['created', 'paid']) {
      await page.goto(`/tr/transactions/${ids[k]}`, { waitUntil: 'networkidle' });
      await page.waitForTimeout(900);
      await shot(page, `C-${k}-thirdparty-tr-d`, w);
    }
    await ctx.close();
  }
  // 4) Buyer accept form: validation (empty submit, bad address, bad trade URL), network choice.
  for (const [vpName, vp] of both) {
    const ctx = await loggedInContext(browser, users.buyer, vp);
    const page = await ctx.newPage();
    const w = watch(page);
    await page.goto(`/tr/transactions/${ids.createdMulti}`, { waitUntil: 'networkidle' });
    await page.waitForTimeout(900);
    await page
      .getByTestId('accept-submit')
      .click({ trial: false })
      .catch(() => undefined);
    await page.waitForTimeout(600);
    await shot(page, `C-accept-empty-submit-${vpName}`, w);
    await page
      .getByTestId('accept-network-TRON')
      .check()
      .catch(() => undefined);
    await page.waitForTimeout(500);
    await page
      .getByTestId('accept-refund-input')
      .fill('TXyz123notvalid')
      .catch(() => undefined);
    await page
      .getByTestId('accept-trade-url-input')
      .fill('https://steamcommunity.com/tradeoffer/new/?partner=1&token=abc')
      .catch(() => undefined);
    await page
      .getByTestId('accept-submit')
      .click()
      .catch(() => undefined);
    await page.waitForTimeout(1200);
    await shot(page, `C-accept-invalid-${vpName}`, w);
    const eth = page.getByTestId('accept-network-ETHEREUM');
    if (await eth.count()) {
      await eth.check().catch(() => eth.click());
      await page.waitForTimeout(800);
      await page
        .getByTestId('accept-refund-input')
        .fill('0x5aaeb6053f3e94c9b9a09f33669435e7ef1beaed')
        .catch(() => undefined);
      await page.waitForTimeout(800);
      await shot(page, `C-accept-eth-lowercase-${vpName}`, w);
    }
    await ctx.close();
  }
  // 5) Cancel modal (seller, CREATED) and dispute modal (buyer, PAYMENT_RECEIVED) — opened, not submitted.
  for (const [vpName, vp] of both) {
    const ctx = await loggedInContext(browser, users.seller, vp);
    const page = await ctx.newPage();
    const w = watch(page);
    await page.goto(`/tr/transactions/${ids.created}`, { waitUntil: 'networkidle' });
    await page.waitForTimeout(900);
    await page
      .getByRole('button', { name: /İptal|Cancel/ })
      .first()
      .click()
      .catch(() => undefined);
    await page.waitForTimeout(700);
    await shot(page, `C-cancel-modal-seller-${vpName}`, w, false);
    await ctx.close();
    const bctx = await loggedInContext(browser, users.buyer, vp);
    const bp = await bctx.newPage();
    const bw = watch(bp);
    await bp.goto(`/tr/transactions/${ids.dispute}`, { waitUntil: 'networkidle' });
    await bp.waitForTimeout(900);
    await bp
      .getByRole('button', { name: /İtiraz|Dispute/ })
      .first()
      .click()
      .catch(() => undefined);
    await bp.waitForTimeout(700);
    await shot(bp, `C-dispute-modal-buyer-${vpName}`, bw, false);
    await bctx.close();
  }
  // 6) Error / slow states via page.route (TAKLIT): 500, 401, 429, network abort, slow 6 s.
  const modes: [string, (r: import('@playwright/test').Route) => Promise<void>][] = [
    [
      '500',
      (r) =>
        r.fulfill({
          status: 500,
          contentType: 'application/json',
          body: JSON.stringify({
            success: false,
            data: null,
            error: { code: 'INTERNAL_ERROR', message: 'An unexpected error occurred.' },
          }),
        }),
    ],
    [
      '401',
      (r) =>
        r.fulfill({
          status: 401,
          contentType: 'application/json',
          body: JSON.stringify({
            success: false,
            data: null,
            error: { code: 'UNAUTHORIZED', message: 'Unauthorized' },
          }),
        }),
    ],
    [
      '429',
      (r) =>
        r.fulfill({
          status: 429,
          headers: { 'Retry-After': '30' },
          contentType: 'application/json',
          body: JSON.stringify({
            success: false,
            data: null,
            error: {
              code: 'RATE_LIMIT_EXCEEDED',
              message: 'Rate limit exceeded. Please retry after the indicated period.',
            },
          }),
        }),
    ],
    ['offline', (r) => r.abort('internetdisconnected')],
  ];
  for (const [mode, handler] of modes) {
    for (const [target, path] of [
      ['tx', `/tr/transactions/${ids.confirmedTron}`],
      ['dash', '/tr/dashboard'],
    ] as const) {
      const ctx = await loggedInContext(browser, users.buyer, DESKTOP);
      const page = await ctx.newPage();
      const w = watch(page);
      await page.route('**/api/v1/**', handler);
      await page.goto(path, { waitUntil: 'domcontentloaded' }).catch(() => undefined);
      await page.waitForTimeout(5000);
      await shot(page, `C-err-${mode}-${target}-d`, w, false);
      await ctx.close();
    }
  }
  {
    const ctx = await loggedInContext(browser, users.buyer, MOBILE);
    const page = await ctx.newPage();
    const w = watch(page);
    await page.route('**/api/v1/**', async (r) => {
      await new Promise((res) => setTimeout(res, 6000));
      await r.continue();
    });
    await page.goto(`/tr/transactions/${ids.confirmedTron}`, { waitUntil: 'domcontentloaded' });
    await page.waitForTimeout(2000);
    await shot(page, `C-slow-tx-loading-m`, w, false);
    await page.goto('/tr/dashboard', { waitUntil: 'domcontentloaded' });
    await page.waitForTimeout(2000);
    await shot(page, `C-slow-dash-loading-m`, w, false);
    await ctx.close();
  }
  // 7) Non-existent transaction id.
  {
    const ctx = await loggedInContext(browser, users.buyer, DESKTOP);
    const page = await ctx.newPage();
    const w = watch(page);
    await page.goto('/tr/transactions/00000000-0000-0000-0000-000000000000', {
      waitUntil: 'networkidle',
    });
    await page.waitForTimeout(1500);
    await shot(page, `C-tx-notfound-d`, w, false);
    await page.goto('/tr/transactions/abc', { waitUntil: 'networkidle' });
    await page.waitForTimeout(1500);
    await shot(page, `C-tx-badid-d`, w, false);
    await ctx.close();
  }
});
