import { asMarketCategory, normalizeSearch } from "./catalog";
import type { MarketAccess, MarketHomeQuery } from "./types";

/** T208 — shared by the server's reads and the browser's (07 §13.3, §13.4). */

/** Anything that is not one of the two refusals the backend names is a failure. */
export function marketRefusal(
  status: number,
  code: string | null,
): Exclude<MarketAccess, { kind: "open" }> {
  if (code === "MARKETPLACE_CLOSED") return { kind: "closed" };
  if (code === "GEO_BLOCKED") return { kind: "blocked" };
  return { kind: "failed", reason: status === 429 ? "rateLimited" : "server" };
}

/** The parts of S24's address this version understands; the rest is dropped. */
export function parseMarketHomeQuery(
  params: Record<string, string | string[] | undefined>,
): MarketHomeQuery {
  const one = (value: string | string[] | undefined) => (Array.isArray(value) ? value[0] : value);
  return { q: normalizeSearch(one(params.q)), category: asMarketCategory(one(params.category)) };
}

export function productsQuery({ q, category }: MarketHomeQuery): string {
  const params = new URLSearchParams();
  if (q) params.set("q", q);
  if (category) params.set("category", category);
  const text = params.toString();
  return text ? `?${text}` : "";
}
