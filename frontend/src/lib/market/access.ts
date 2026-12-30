import { asMarketCategory, normalizeSearch } from "./catalog";
import type {
  MarketAccess,
  MarketHomeQuery,
  MarketProductList,
  MarketStatus,
  MarketStatusAnswer,
} from "./types";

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

type Unknown<T> = { [K in keyof T]?: unknown };
const isObject = (value: unknown): value is object => typeof value === "object" && value !== null;

/** MK1's answer, or null when what S24 draws from it is not there. */
export function asMarketStatus(data: unknown): MarketStatusAnswer | null {
  if (!isObject(data)) return null;
  const status = data as Unknown<MarketStatus>;
  if ((status.isOpen as unknown) === false) return { isOpen: false };
  const usable =
    status.isOpen === true &&
    typeof status.acceptsNewOrders === "boolean" &&
    Array.isArray(status.networks) &&
    typeof status.commissionRate === "number" &&
    typeof status.approvalTimeoutMinutes === "number";
  return usable ? (data as MarketStatus) : null;
}

/** MK2's answer, or null when a card could not be drawn from it. */
export function asProductList(data: unknown): MarketProductList | null {
  if (!isObject(data)) return null;
  const { items, totalCount } = data as Unknown<MarketProductList>;
  const usable =
    typeof totalCount === "number" &&
    Array.isArray(items) &&
    items.every(
      (item) =>
        isObject(item) &&
        ["itemSlug", "name", "lowestPrice"].every(
          (key) => typeof (item as Record<string, unknown>)[key] === "string",
        ),
    );
  return usable ? (data as MarketProductList) : null;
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
