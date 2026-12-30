import { ApiError, apiClient } from "./client";
import { asMarketStatus, asProductList, marketRefusal, productsQuery } from "@/lib/market/access";
import type {
  MarketHomeAccess,
  MarketHomeQuery,
  MarketProductList,
  MarketStatusAnswer,
} from "@/lib/market/types";

/** MK1 (07 §13.4) from the browser, with the visitor's session. */
export function getMarketStatus(): Promise<MarketStatusAnswer> {
  return apiClient<MarketStatusAnswer>("/market/status");
}

/** MK2, first page. */
export function getMarketProducts(query: MarketHomeQuery): Promise<MarketProductList> {
  return apiClient<MarketProductList>(`/market/products${productsQuery(query)}`);
}

/** S24 as `readMarketHome` gives it, asked by the browser. */
export async function fetchMarketHome(query: MarketHomeQuery): Promise<MarketHomeAccess> {
  try {
    const status = asMarketStatus(await getMarketStatus());
    if (!status) return { kind: "failed", reason: "server" };
    if (!status.isOpen) return { kind: "closed" };
    const products = asProductList(await getMarketProducts(query));
    return products
      ? { kind: "open", status, products }
      : { kind: "open", status, products: null, reason: "server" };
  } catch (error) {
    return error instanceof ApiError
      ? marketRefusal(error.status, error.code)
      : { kind: "failed", reason: "server" };
  }
}
