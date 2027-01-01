import { ApiError, apiClient } from "./client";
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
  MarketStatus,
} from "@/lib/market/types";

/**
 * T208 — the marketplace as the browser asks for it, with the visitor's
 * session. The page's server cannot do that: only the browser knows who is
 * signed in (07 §13.3).
 */
export async function fetchMarketAccess(): Promise<MarketAccess> {
  try {
    const status = asMarketStatus(await apiClient<unknown>("/market/status"));
    if (!status) return { kind: "failed", reason: "server" };
    return status.isOpen ? { kind: "open", status } : { kind: "closed" };
  } catch (error) {
    return marketRefusal(...refusalOf(error));
  }
}

function refusalOf(error: unknown): [status: number, code: string | null] {
  return error instanceof ApiError ? [error.status, error.code] : [0, null];
}

/** S24 as `readMarketHome` gives it. */
export async function fetchMarketHome(query: MarketHomeQuery): Promise<MarketHomeAccess> {
  const access = await fetchMarketAccess();
  if (access.kind !== "open") return access;
  if (hasProblems(query)) return { ...access, products: null, reason: "invalidQuery" };
  try {
    const products = asProductList(
      await apiClient<unknown>(`/market/products${productsQuery(query)}`),
    );
    return products ? { ...access, products } : { ...access, products: null, reason: "server" };
  } catch (error) {
    const refusal = marketRefusal(...refusalOf(error));
    return refusal.kind === "failed"
      ? { ...access, products: null, reason: refusal.reason }
      : refusal;
  }
}

/**
 * `known`: MK1 as the page's server already read it; not asked a second time.
 * `path`: null for an address nothing can have, as in `readMarketPage`.
 */
async function fetchPage<T>(
  known: MarketStatus | null,
  path: string | null,
  parse: (data: unknown) => T | null,
): Promise<MarketPageAccess<T>> {
  const access = known ? ({ kind: "open", status: known } as const) : await fetchMarketAccess();
  if (access.kind !== "open") return access;
  if (path === null) return { kind: "notFound" };
  try {
    const data = parse(await apiClient<unknown>(path));
    return data ? { ...access, data } : { kind: "failed", reason: "server" };
  } catch (error) {
    return pageRefusal(...refusalOf(error));
  }
}

/** S25, with the visitor's own offers marked. */
export async function fetchMarketProduct(
  itemSlug: string | null,
  query: OffersQuery,
  known: MarketStatus | null,
): Promise<MarketPageAccess<MarketProductPage>> {
  const page = await fetchPage(known, itemSlug && productApiPath(itemSlug, query), asProductPage);
  if (page.kind !== "open" || itemSlug === null) return page;
  const { cheapestOffer, offers } = page.data;
  if (!cheapestOffer || offers.items.some((o) => o.listingId === cheapestOffer.listingId)) {
    return page;
  }
  // MK3 says neither whose the cheapest offer is nor which networks it takes, and
  // another order or page may not carry its row. It is always the first row of the default order.
  const first = await fetchPage(
    page.status,
    productApiPath(itemSlug, { sort: "price", page: 1 }),
    asProductPage,
  );
  const firstCheapest = first.kind === "open" ? first.data.cheapestOffer : null;
  // Between the two questions another offer may have become the cheapest.
  const same = firstCheapest?.listingId === cheapestOffer.listingId ? firstCheapest : null;
  const isOwn = same?.isOwn === true;
  const severalNetworks = same?.severalNetworks ?? null;
  return {
    ...page,
    data: { ...page.data, cheapestOffer: { ...cheapestOffer, isOwn, severalNetworks } },
  };
}

/** S26. */
export function fetchMarketSeller(
  sellerId: string | null,
  page: number,
  known: MarketStatus | null,
): Promise<MarketPageAccess<MarketSellerPage>> {
  return fetchPage(known, sellerId && sellerApiPath(sellerId, page), asSellerPage);
}
