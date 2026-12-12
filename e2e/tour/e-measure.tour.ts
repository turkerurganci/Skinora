// T172i UI tour — part E: DOM measurements backing visual findings.
import fs from 'node:fs';
import path from 'node:path';
import { test } from '@playwright/test';
import { DESKTOP, MOBILE, TOUR_DIR, loggedInContext, readState, shot, watch, users } from './lib';

function contrast(fg: number[], bg: number[]): number {
  const L = (c: number[]) => {
    const [r, g, b] = c.map((v) => {
      const s = v / 255;
      return s <= 0.03928 ? s / 12.92 : ((s + 0.055) / 1.055) ** 2.4;
    });
    return 0.2126 * r + 0.7152 * g + 0.0722 * b;
  };
  const [a, b] = [L(fg), L(bg)].sort((x, y) => y - x);
  return (a + 0.05) / (b + 0.05);
}

test('E: measurements', async ({ browser }) => {
  test.setTimeout(15 * 60 * 1000);
  const out: Record<string, unknown> = {};
  const ids = readState();

  // 1) Requests fired by one dashboard load (seller) and by one tx detail load.
  {
    const ctx = await loggedInContext(browser, users.seller, DESKTOP);
    const page = await ctx.newPage();
    const reqs: string[] = [];
    page.on('request', (r) => {
      if (r.url().includes('/api/v1/'))
        reqs.push(r.method() + ' ' + r.url().replace(/^https?:\/\/[^/]+/, ''));
    });
    await page.goto('/tr/dashboard', { waitUntil: 'networkidle' });
    await page.waitForTimeout(3000);
    out.dashboardRequests = { count: reqs.length, list: [...reqs] };
    reqs.length = 0;
    await page.goto(`/tr/transactions/${ids.confirmedTron}`, { waitUntil: 'networkidle' });
    await page.waitForTimeout(3000);
    out.txDetailRequests = { count: reqs.length, list: [...reqs] };
    reqs.length = 0;
    await page.waitForTimeout(30000);
    out.txDetailIdle30s = { count: reqs.length, list: [...new Set(reqs)] };
    // font + header badge overlap
    await page.goto('/tr/dashboard', { waitUntil: 'networkidle' });
    out.bodyFont = await page.evaluate(() => getComputedStyle(document.body).fontFamily);
    out.title = await page.title();
    out.badge = await page.evaluate(() => {
      const link = document.querySelector('a[href$="/notifications"]');
      const badge = link?.querySelector('span.absolute');
      const label = link?.querySelectorAll('span')[1];
      if (!badge || !label) return null;
      const a = badge.getBoundingClientRect();
      const b = label.getBoundingClientRect();
      return {
        badge: [a.left, a.right, a.top, a.bottom],
        label: [b.left, b.right, b.top, b.bottom],
        overlapPx: Math.max(0, b.right - a.left),
      };
    });
    // contrast samples on the dashboard
    out.contrast = await page.evaluate(() => {
      const pick = (el: Element) => {
        const cs = getComputedStyle(el);
        let bgEl: Element | null = el;
        let bg = 'rgba(0, 0, 0, 0)';
        while (bgEl && (bg === 'rgba(0, 0, 0, 0)' || bg === 'transparent')) {
          bg = getComputedStyle(bgEl).backgroundColor;
          bgEl = bgEl.parentElement;
        }
        return {
          text: (el.textContent || '').trim().slice(0, 40),
          color: cs.color,
          bg,
          size: cs.fontSize,
          weight: cs.fontWeight,
        };
      };
      const res: unknown[] = [];
      const all = Array.from(document.querySelectorAll('main *')).filter(
        (e) => e.children.length === 0 && (e.textContent || '').trim(),
      );
      const seen = new Set<string>();
      for (const e of all) {
        const p = pick(e);
        const k = p.color + p.bg + p.size;
        if (seen.has(k)) continue;
        seen.add(k);
        res.push(p);
      }
      return res;
    });
    await ctx.close();
  }
  // contrast ratios
  const parse = (s: string) => (s.match(/\d+(\.\d+)?/g) || []).slice(0, 3).map(Number);
  out.contrastRatios = (
    out.contrast as { text: string; color: string; bg: string; size: string }[]
  ).map((c) => ({
    ...c,
    ratio: Number(contrast(parse(c.color), parse(c.bg)).toFixed(2)),
  }));

  // 2) Anonymous header: which links does a visitor see?
  {
    const ctx = await loggedInContext(browser, null, DESKTOP);
    const page = await ctx.newPage();
    await page.goto(`/tr/transactions/${ids.created}`, { waitUntil: 'networkidle' });
    out.anonHeaderLinks = await page.evaluate(() =>
      Array.from(document.querySelectorAll('header a, header button')).map((e) =>
        (e.textContent || e.getAttribute('aria-label') || '').trim(),
      ),
    );
    await page.goto('/tr/notifications', { waitUntil: 'networkidle' });
    await page.waitForTimeout(1500);
    const w = watch(page);
    await shot(page, 'E-anon-notifications', w, false);
    await page.goto('/tr/settings', { waitUntil: 'networkidle' });
    await page.waitForTimeout(1500);
    await shot(page, 'E-anon-settings', w, false);
    await ctx.close();
  }

  // 3) Pagination on notifications (seller): what does each pager button contain?
  {
    const ctx = await loggedInContext(browser, users.seller, DESKTOP);
    const page = await ctx.newPage();
    await page.goto('/tr/notifications', { waitUntil: 'networkidle' });
    await page.waitForTimeout(1500);
    out.pager = await page.evaluate(() => {
      const nav = document.querySelectorAll('nav')[1] || document.querySelector('main nav');
      return nav
        ? Array.from(nav.querySelectorAll('button,span')).map((b) => ({
            tag: b.tagName,
            text: b.textContent,
            w: Math.round(b.getBoundingClientRect().width),
            disabled: (b as HTMLButtonElement).disabled ?? null,
          }))
        : null;
    });
    out.notificationTitles = await page.evaluate(() =>
      Array.from(document.querySelectorAll('main li, main [role="listitem"], main a'))
        .slice(0, 6)
        .map((e) => (e.textContent || '').trim().slice(0, 90)),
    );
    await ctx.close();
  }

  // 4) Mobile header touch targets.
  {
    const ctx = await loggedInContext(browser, users.seller, MOBILE);
    const page = await ctx.newPage();
    await page.goto('/tr/dashboard', { waitUntil: 'networkidle' });
    out.mobileHeaderTargets = await page.evaluate(() =>
      Array.from(document.querySelectorAll('header a, header button, header select')).map((e) => {
        const r = e.getBoundingClientRect();
        return {
          label: e.getAttribute('aria-label') || (e.textContent || '').trim(),
          w: Math.round(r.width),
          h: Math.round(r.height),
        };
      }),
    );
    await ctx.close();
  }

  // 5) Keyboard focus on the landing page: first 6 tab stops, focus ring visible?
  {
    const ctx = await loggedInContext(browser, null, DESKTOP);
    const page = await ctx.newPage();
    await page.goto('/tr', { waitUntil: 'networkidle' });
    const stops: unknown[] = [];
    for (let i = 0; i < 6; i++) {
      await page.keyboard.press('Tab');
      stops.push(
        await page.evaluate(() => {
          const e = document.activeElement as HTMLElement | null;
          if (!e) return null;
          const cs = getComputedStyle(e);
          return {
            tag: e.tagName,
            text: (e.textContent || '').trim().slice(0, 30),
            outline: cs.outlineStyle + ' ' + cs.outlineWidth + ' ' + cs.outlineColor,
            boxShadow: cs.boxShadow.slice(0, 60),
          };
        }),
      );
    }
    out.focusStops = stops;
    const w = watch(page);
    await shot(page, 'E-landing-focus', w, false);
    await ctx.close();
  }

  // 6) Images: how item images render when iconUrl is empty.
  {
    const ctx = await loggedInContext(browser, users.buyer, DESKTOP);
    const page = await ctx.newPage();
    await page.goto(`/tr/transactions/${ids.paid}`, { waitUntil: 'networkidle' });
    out.itemImages = await page.evaluate(() =>
      Array.from(document.querySelectorAll('main img')).map((i) => ({
        src: (i as HTMLImageElement).getAttribute('src'),
        alt: i.getAttribute('alt'),
        natural: (i as HTMLImageElement).naturalWidth,
      })),
    );
    await ctx.close();
  }
  fs.writeFileSync(path.join(TOUR_DIR, 'measurements.json'), JSON.stringify(out, null, 2));
});
