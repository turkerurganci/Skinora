import { cache } from "react";
import { headers } from "next/headers";
import type { ApiResponse } from "@/types/api";
import {
  asMarketStatus,
  asProductList,
  asProductPage,
  asSellerPage,
  marketRefusal,
  pageRefusal,
} from "@/lib/market/access";
import { hasProblems, productsQuery, type MarketHomeQuery } from "@/lib/market/homeQuery";
import { productApiPath, sellerApiPath, type OffersQuery } from "@/lib/market/pageQuery";
import type {
  MarketAccess,
  MarketHomeAccess,
  MarketPageAccess,
  MarketProductPage,
  MarketSellerPage,
} from "@/lib/market/types";
import { visitorHeaders } from "./visitorHeaders";

/**
 * T208 — the marketplace reads this server makes while drawing a page. Server
 * only: never import it from a client component.
 *
 * Every request carries the visitor it is made for (`visitorHeaders`). Search
 * text goes into the address of the request and nowhere else; it is not logged.
 */

const TIMEOUT_MS = 2_000;
/** Same as MK1's own cache (07 §13.4). Older than this, it is asked again. */
const OPEN_TTL_MS = 15_000;
/**
 * Older than this, an answer is not used at all: without a new one the
 * marketplace counts as closed (05 §12.12). In between, pages are drawn from
 * the old answer while the new one is on its way.
 */
const OPEN_MAX_AGE_MS = 60_000;
/** After a failed read, how long the backend is left alone. */
const FAILURE_TTL_MS = 5_000;
/** How long a page waits when there is no usable answer. */
const FIRST_ANSWER_WAIT_MS = 500;

type Read<T> = { ok: true; data: T } | { ok: false; status: number; code: string | null };

/** `parse` gives null for a body the pages cannot be drawn from. */
async function readMarket<T>(path: string, parse: (data: unknown) => T | null): Promise<Read<T>> {
  // e.g. http://skinora-backend:5000/api/v1 — set by the compose files. Without
  // it (a bare `next dev`) there is no marketplace and the site is as before.
  const base = process.env.INTERNAL_API_URL;
  if (!base) return { ok: false, status: 0, code: null };
  const visitor = visitorHeaders(await headers(), process.env.TRUST_PROXY_HEADERS === "true");
  try {
    const response = await fetch(`${base}${path}`, {
      headers: { Accept: "application/json", ...visitor },
      cache: "no-store",
      redirect: "error",
      signal: AbortSignal.timeout(TIMEOUT_MS),
    });
    const body = (await response.json().catch(() => null)) as ApiResponse<unknown> | null;
    const data = response.ok && body?.success ? parse(body.data) : null;
    if (data) return { ok: true, data };
    return { ok: false, status: response.status, code: body?.error?.code ?? null };
  } catch {
    return { ok: false, status: 0, code: null };
  }
}

/** MK1 as this visitor gets it. Read once per page. */
export const readMarketAccess = cache(async (): Promise<MarketAccess> => {
  const askedAt = Date.now();
  const read = await readMarket("/market/status", asMarketStatus);
  const access: MarketAccess = !read.ok
    ? marketRefusal(read.status, read.code)
    : read.data.isOpen
      ? { kind: "open", status: read.data }
      : { kind: "closed" };
  remember(access, askedAt);
  return access;
});

let known: { open: boolean; askedAt: number } | null = null;
let askAgainAt = 0;
let asking: Promise<unknown> | null = null;

function remember(access: MarketAccess, askedAt: number): void {
  if (access.kind !== "failed") {
    // Two reads can overlap; the one asked later knows better.
    if (known && known.askedAt > askedAt) return;
    // The backend looks at the setting before the country: a refused country
    // therefore says that the marketplace is open.
    known = { open: access.kind !== "closed", askedAt };
    askAgainAt = askedAt + OPEN_TTL_MS;
  } else if (access.reason === "server") {
    askAgainAt = Date.now() + FAILURE_TTL_MS;
  }
  // `rateLimited` is about one visitor; the next one asks again.
}

function usableAnswer(): boolean | null {
  return known && Date.now() - known.askedAt < OPEN_MAX_AGE_MS ? known.open : null;
}

/** One question at a time for the whole site, however many pages want it. */
function askOnce(): Promise<unknown> {
  if (!asking) {
    const mine = readMarketAccess().finally(() => {
      if (asking === mine) asking = null;
    });
    // Nobody may be waiting for it; whoever is still sees the error.
    mine.catch(() => {});
    asking = mine;
  }
  return asking;
}

async function waitAtMost(answer: Promise<unknown>, ms: number): Promise<void> {
  let timer: ReturnType<typeof setTimeout> | undefined;
  const timeout = new Promise((done) => (timer = setTimeout(done, ms)));
  try {
    await Promise.race([answer, timeout]);
  } finally {
    clearTimeout(timer);
  }
}

/**
 * Is the marketplace open? One answer for the whole site: every page needs it
 * (default theme, menu), and asking per page would use up the visitor's own
 * limit. After 15 seconds it is asked again behind the page being drawn; a page
 * waits, briefly, only when there is no usable answer. Unknown counts as
 * closed, which is today's site.
 */
export const isMarketplaceOpen = cache(async (): Promise<boolean> => {
  if (Date.now() >= askAgainAt) {
    const answer = askOnce();
    if (usableAnswer() === null) await waitAtMost(answer, FIRST_ANSWER_WAIT_MS);
  }
  return usableAnswer() ?? false;
});

/**
 * S24 for this visitor. Products are asked for only when MK1 let the visitor
 * in, and a refusal in between (closed, blocked) wins over what MK1 said. An
 * address that was not understood asks for no products at all.
 */
export async function readMarketHome(query: MarketHomeQuery): Promise<MarketHomeAccess> {
  const access = await readMarketAccess();
  if (access.kind !== "open") return access;
  if (hasProblems(query)) return { ...access, products: null, reason: "invalidQuery" };
  const read = await readMarket(`/market/products${productsQuery(query)}`, asProductList);
  if (read.ok) return { ...access, products: read.data };
  const refusal = marketRefusal(read.status, read.code);
  return refusal.kind === "failed"
    ? { ...access, products: null, reason: refusal.reason }
    : refusal;
}

/**
 * T209 — S25 and S26 for this visitor. `path` is null for an address no product
 * or seller can have: nothing is asked for then, but a closed marketplace and a
 * refused country still say so first.
 */
async function readMarketPage<T>(
  path: string | null,
  parse: (data: unknown) => T | null,
): Promise<MarketPageAccess<T>> {
  const access = await readMarketAccess();
  if (access.kind !== "open") return access;
  if (path === null) return { kind: "notFound" };
  const read = await readMarket(path, parse);
  return read.ok ? { ...access, data: read.data } : pageRefusal(read.status, read.code);
}

export function readMarketProduct(
  itemSlug: string | null,
  query: OffersQuery,
): Promise<MarketPageAccess<MarketProductPage>> {
  return readMarketPage(itemSlug && productApiPath(itemSlug, query), asProductPage);
}

export function readMarketSeller(
  sellerId: string | null,
  page: number,
): Promise<MarketPageAccess<MarketSellerPage>> {
  return readMarketPage(sellerId && sellerApiPath(sellerId, page), asSellerPage);
}

/** Tests only: forgets what the site knew. */
export function resetMarketplaceMemory(): void {
  known = null;
  askAgainAt = 0;
  asking = null;
}
