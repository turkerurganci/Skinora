// T172i — tasarım yinelemesi için hızlı görüntü: sayfa × tema × genişlik.
// Kullanım (PowerShell):
//   $env:SNAP = 'home=/tr@anon;dash=/tr/dashboard@seller'; $env:SNAP_OUT = 'after'
//   & env\run-tour.ps1 snap SNAP
// İsteğe bağlı: SNAP_THEMES (varsayılan "dark,light"), SNAP_WIDTHS ("d,m"), SNAP_STATE=1 ise
// yoldaki {anahtar} state.json'dan doldurulur (ör. /tr/transactions/{paid}).
import path from 'node:path';
import { test } from '@playwright/test';
import {
  DESKTOP,
  MOBILE,
  loggedInContext,
  readState,
  shot,
  users,
  watch,
  type TourUser,
} from './lib';

const spec = (process.env.SNAP || '').split(';').filter(Boolean);
const themes = (process.env.SNAP_THEMES || 'dark,light').split(',');
const widths = (process.env.SNAP_WIDTHS || 'd,m').split(',');
const out = process.env.SNAP_OUT || 'after';

test('snap', async ({ browser, baseURL }) => {
  const state = process.env.SNAP_STATE ? readState() : {};
  for (const entry of spec) {
    const name = entry.slice(0, entry.indexOf('='));
    // İsteğe bağlı "#<düğme metni>": sayfa açılınca o düğmeye tıklanır (modal görüntüsü için).
    const [rest, clickText] = entry.slice(entry.indexOf('=') + 1).split('#');
    const [rawPath, who = 'anon'] = rest.split('@');
    const urlPath = rawPath.replace(/\{(\w+)\}/g, (_, k: string) => state[k] ?? k);
    const user: TourUser | null = who === 'anon' ? null : users[who as keyof typeof users];
    for (const theme of themes) {
      for (const w of widths) {
        const ctx = await loggedInContext(browser, user, w === 'd' ? DESKTOP : MOBILE);
        await ctx.addCookies([{ name: 'sk_theme', value: theme, url: baseURL! }]);
        const page = await ctx.newPage();
        const wt = watch(page);
        await page.goto(urlPath, { waitUntil: 'networkidle' }).catch(() => undefined);
        await page.waitForTimeout(800);
        if (clickText) {
          await page
            .getByRole('button', { name: clickText })
            .first()
            .click()
            .catch(() => undefined);
          await page.waitForTimeout(500);
        }
        await shot(page, path.join(out, `${name}-${theme}-${w}`), wt, !clickText);
        await ctx.close();
      }
    }
  }
});
