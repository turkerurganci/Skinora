import { cache } from "react";
import { headers } from "next/headers";
import type { ApiResponse } from "@/types/api";
import { marketRefusal, productsQuery } from "@/lib/market/access";
import type {
  MarketAccess,
  MarketHomeAccess,
  MarketHomeQuery,
  MarketProductList,
  MarketStatusAnswer,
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
/** Same as MK1's own cache (07 §13.4). */
const OPEN_TTL_MS = 15_000;
/** After a failed read, how long the last known answer stands. */
const FAILURE_TTL_MS = 5_000;

type Read<T> = { ok: true; data: T } | { ok: false; status: number; code: string | null };

async function readMarket<T>(path: string): Promise<Read<T>> {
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
    const body = (await response.json().catch(() => null)) as ApiResponse<T> | null;
    if (response.ok && body?.success && body.data) return { ok: true, data: body.data };
    return { ok: false, status: response.status, code: body?.error?.code ?? null };
  } catch {
    return { ok: false, status: 0, code: null };
  }
}

/** MK1 as this visitor gets it. Read once per page. */
export const readMarketAccess = cache(async (): Promise<MarketAccess> => {
  const read = await readMarket<MarketStatusAnswer>("/market/status");
  const access: MarketAccess = !read.ok
    ? marketRefusal(read.status, read.code)
    : read.data.isOpen
      ? { kind: "open", status: read.data }
      : { kind: "closed" };
  remember(access);
  return access;
});

let known: { open: boolean; until: number } = { open: false, until: 0 };

function remember(access: MarketAccess): void {
  const now = Date.now();
  if (access.kind !== "failed") {
    // The backend looks at the setting before the country: a refused country
    // therefore says that the marketplace is open.
    known = { open: access.kind !== "closed", until: now + OPEN_TTL_MS };
  } else if (access.reason === "server") {
    known = { open: known.open, until: now + FAILURE_TTL_MS };
  }
  // `rateLimited` is about one visitor; the next one asks again.
}

/**
 * Is the marketplace open? One answer for the whole site, kept for 15 seconds:
 * every page needs it (default theme, menu), and asking per page would use up
 * the visitor's own limit. Unknown counts as closed, which is today's site.
 */
export const isMarketplaceOpen = cache(async (): Promise<boolean> => {
  if (Date.now() >= known.until) await readMarketAccess();
  return known.open;
});

/**
 * S24 for this visitor. Products are asked for only when MK1 let the visitor
 * in, and a refusal in between (closed, blocked) wins over what MK1 said.
 */
export async function readMarketHome(query: MarketHomeQuery): Promise<MarketHomeAccess> {
  const access = await readMarketAccess();
  if (access.kind !== "open") return access;
  const read = await readMarket<MarketProductList>(`/market/products${productsQuery(query)}`);
  if (read.ok) return { ...access, products: read.data };
  const refusal = marketRefusal(read.status, read.code);
  return refusal.kind === "failed" ? { ...access, products: null } : refusal;
}

/** Tests only: forgets what the site knew. */
export function resetMarketplaceMemory(): void {
  known = { open: false, until: 0 };
}
