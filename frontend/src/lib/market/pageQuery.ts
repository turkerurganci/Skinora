import { firstParam, parsePage, type RawParams } from "./homeQuery";

/** T209 — the addresses of S25 (`/market/items/…`) and S26 (`/market/sellers/…`). */

export const OFFER_SORTS = ["price", "wear", "approvalTime"] as const;
export type OfferSort = (typeof OFFER_SORTS)[number];

export interface OffersQuery {
  sort: OfferSort;
  page: number;
}

/** An unknown order or page reads as the default (07 §2.7); it is never sent on. */
export function parseOffersQuery(params: RawParams): OffersQuery {
  const sort = firstParam(params, "sort");
  return {
    sort: OFFER_SORTS.find((known) => known === sort) ?? "price",
    page: parsePage(firstParam(params, "page")),
  };
}

export function parseListingsPage(params: RawParams): number {
  return parsePage(firstParam(params, "page"));
}

function queryString(sortName: string, { sort, page }: OffersQuery): string {
  const params = new URLSearchParams();
  if (sort !== "price") params.set(sortName, sort);
  if (page > 1) params.set("page", String(page));
  const text = params.toString();
  return text ? `?${text}` : "";
}

/** What follows the page's own path. */
export const offersSearch = (query: OffersQuery) => queryString("sort", query);
export const listingsSearch = (page: number) => queryString("sort", { sort: "price", page });

export const productApiPath = (itemSlug: string, query: OffersQuery) =>
  `/market/products/${encodeURIComponent(itemSlug)}${queryString("sortBy", query)}`;
export const sellerApiPath = (sellerId: string, page: number) =>
  `/market/sellers/${encodeURIComponent(sellerId)}${listingsSearch(page)}`;

/**
 * The part of the path that names the product, or null when no product can have
 * that name. The first character is a letter or digit: `..` would leave the
 * endpoint once the address is put together.
 */
export function parseItemSlug(segment: string): string | null {
  const slug = decoded(segment);
  return slug !== null && /^[\p{L}\p{N}][\p{L}\p{N}._~-]{0,219}$/u.test(slug) ? slug : null;
}

/** Sellers have a random GUID; a SteamID or a name in its place finds nobody. */
export function parseSellerId(segment: string): string | null {
  return /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(segment)
    ? segment.toLowerCase()
    : null;
}

/** Next hands over the segment as it is in the address: still encoded. */
function decoded(segment: string): string | null {
  try {
    return decodeURIComponent(segment);
  } catch {
    return null;
  }
}
