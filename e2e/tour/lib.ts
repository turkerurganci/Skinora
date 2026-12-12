// T172i UI tour helpers .
import fs from 'node:fs';
import path from 'node:path';
import sql from 'mssql';
import type { Browser, BrowserContext, Page } from '@playwright/test';
import { e2eConfig } from '../src/config';
import { mintAccessToken } from '../src/jwt';

export const TOUR_DIR = process.env.TOUR_DIR || path.join(__dirname, '..', 'tour-output');
export const SHOTS = path.join(TOUR_DIR, 'shots');
export const STATE_FILE = path.join(TOUR_DIR, 'env', 'state.json');

let pool: sql.ConnectionPool | null = null;
export async function db(): Promise<sql.ConnectionPool> {
  if (pool && pool.connected) return pool;
  pool = await new sql.ConnectionPool({
    server: e2eConfig.db.server,
    port: e2eConfig.db.port,
    user: e2eConfig.db.user,
    password: e2eConfig.db.password,
    database: e2eConfig.db.database,
    options: { encrypt: false, trustServerCertificate: true },
  }).connect();
  return pool;
}
export async function closeDb(): Promise<void> {
  if (pool) await pool.close();
  pool = null;
}

export interface TourUser {
  id: string;
  steamId: string;
  name: string;
}
export const users = {
  seller: {
    id: '11111111-1111-1111-1111-111111111111',
    steamId: '76561198000000060',
    name: 'E2E Seller',
  },
  buyer: {
    id: '22222222-2222-2222-2222-222222222222',
    steamId: '76561198000000061',
    name: 'E2E Buyer',
  },
  // fresh user: no ToS/18+ stamps, no trade URL
  fresh: {
    id: '33333333-3333-3333-3333-333333333301',
    steamId: '76561198000000071',
    name: 'Yeni Oyuncu',
  },
  // ToS done, MA not verified, no wallet, no trade URL
  noMa: {
    id: '33333333-3333-3333-3333-333333333302',
    steamId: '76561198000000072',
    name: 'MA Yok',
  },
  // ToS done, MA ok, no payout wallet, no trade URL, no transactions (empty lists)
  empty: {
    id: '33333333-3333-3333-3333-333333333303',
    steamId: '76561198000000073',
    name: 'Bos Hesap',
  },
  admin: {
    id: '55555555-5555-5555-5555-555555555555',
    steamId: '76561198000000099',
    name: 'E2E Admin',
  },
} satisfies Record<string, TourUser>;

export function tokenFor(u: TourUser, role: 'user' | 'super_admin' = 'user'): string {
  return mintAccessToken({ userId: u.id, steamId: u.steamId, role });
}

export async function loggedInContext(
  browser: Browser,
  u: TourUser | null,
  viewport: { width: number; height: number },
  locale = 'tr-TR',
): Promise<BrowserContext> {
  const ctx = await browser.newContext({
    viewport,
    deviceScaleFactor: 1,
    locale,
    isMobile: viewport.width < 500,
    hasTouch: viewport.width < 500,
  });
  if (u) {
    const t = tokenFor(u, u === users.admin ? 'super_admin' : 'user');
    await ctx.addInitScript((tok) => window.localStorage.setItem('access_token', tok), t);
  }
  return ctx;
}

export const DESKTOP = { width: 1440, height: 900 };
export const MOBILE = { width: 390, height: 844 };

export interface ShotLog {
  file: string;
  url: string;
  consoleErrors: string[];
  failedRequests: string[];
  overflowX: boolean;
}
const log: ShotLog[] = [];

export function watch(page: Page): { errors: string[]; failed: string[] } {
  const errors: string[] = [];
  const failed: string[] = [];
  page.on('console', (m) => {
    if (m.type() === 'error')
      errors.push(m.text().slice(0, Number(process.env.TOUR_ERR_LEN || 300)));
  });
  page.on('pageerror', (e) => errors.push('PAGEERROR ' + String(e).slice(0, 300)));
  page.on('response', (r) => {
    if (r.status() >= 400) failed.push(`${r.status()} ${r.request().method()} ${r.url()}`);
  });
  return { errors, failed };
}

export async function shot(
  page: Page,
  name: string,
  w: { errors: string[]; failed: string[] },
  fullPage = true,
): Promise<void> {
  fs.mkdirSync(SHOTS, { recursive: true });
  await page.waitForTimeout(600);
  const file = path.join(SHOTS, `${name}.png`);
  fs.mkdirSync(path.dirname(file), { recursive: true });
  await page.screenshot({ path: file, fullPage });
  const overflowX = await page.evaluate(
    () => document.documentElement.scrollWidth > document.documentElement.clientWidth + 1,
  );
  log.push({
    file: `${name}.png`,
    url: page.url(),
    consoleErrors: [...w.errors],
    failedRequests: [...w.failed],
    overflowX,
  });
  w.errors.length = 0;
  w.failed.length = 0;
  fs.writeFileSync(
    path.join(TOUR_DIR, `shotlog-${process.env.TOUR_PART || 'x'}.json`),
    JSON.stringify(log, null, 2),
  );
}

export function readState(): Record<string, string> {
  return JSON.parse(fs.readFileSync(STATE_FILE, 'utf8'));
}
export function writeState(s: Record<string, string>): void {
  fs.writeFileSync(STATE_FILE, JSON.stringify(s, null, 2));
}
