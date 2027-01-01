import { ApiError, apiClient } from "./client";
import {
  asCheckout,
  asCheckoutCode,
  asPlacedOrder,
  type Checkout,
  type OrderRequest,
  type PlacedOrder,
} from "@/lib/market/checkout";
import { readRefusal, type Refusal } from "@/lib/market/refusal";
import {
  asOwnListings,
  asPriceHints,
  asPublishRows,
  asSellInventory,
  isSellRefusal,
  MAX_PUBLISH_ITEMS,
  rowOfListing,
  type PriceHint,
  type PublishRow,
  type SellInventory,
} from "@/lib/market/sell";

/**
 * T210 — what S27 and S28 ask for (07 §13.5, §13.7), with the visitor's session.
 *
 * Three ways it can end: the answer, a refusal the backend gave a name to, or
 * `unknown`. The last one matters for the two requests that write: no answer, a
 * page of a proxy, an error without a known code. It never means "not done".
 */
export type Asked<T> =
  | { kind: "ok"; data: T }
  | { kind: "refused"; refusal: Refusal }
  | { kind: "unknown" };

/** The proxy in front gives up after 60 seconds; the screen says so a little earlier. */
const WRITE_TIMEOUT_MS = 50_000;

async function ask<T>(
  path: string,
  parse: (data: unknown) => T | null,
  isKnown: (code: string) => boolean,
  options?: RequestInit,
): Promise<Asked<T>> {
  try {
    const data = parse(await apiClient<unknown>(path, options));
    return data ? { kind: "ok", data } : { kind: "unknown" };
  } catch (error) {
    return error instanceof ApiError && isKnown(error.code)
      ? {
          kind: "refused",
          refusal: readRefusal(error.code, error.error.details, error.retryAfterSeconds),
        }
      : { kind: "unknown" };
  }
}

const timeLimit = () =>
  typeof AbortSignal.timeout === "function" ? AbortSignal.timeout(WRITE_TIMEOUT_MS) : undefined;

const post = (body: unknown, signal?: AbortSignal): RequestInit => ({
  method: "POST",
  body: JSON.stringify(body),
  ...(signal ? { signal } : {}),
});

// ---------------- S27 ----------------

/** MK6. `refresh` reads Steam even when a read of the last 5 minutes is stored. */
export function fetchSellInventory(refresh = false): Promise<Asked<SellInventory>> {
  return ask(
    `/market/sell/inventory${refresh ? "?refresh=true" : ""}`,
    asSellInventory,
    isSellRefusal,
  );
}

/** MK7. */
export function fetchPriceHints(assetIds: string[]): Promise<Asked<PriceHint[]>> {
  return ask("/market/sell/price-hints", asPriceHints, isSellRefusal, post({ assetIds }));
}

export interface PublishRequest {
  networks: string[];
  items: { assetId: string; price: string }[];
}

/** MK8. */
export function publishListings(request: PublishRequest): Promise<Asked<PublishRow[]>> {
  return ask("/market/listings", asPublishRows, isSellRefusal, post(request, timeLimit()));
}

/**
 * MK14 — which of these items have an open listing (07 MK8 "Sonuç gelmezse").
 * Null when that could not be learnt. Closed listings of the same items come
 * too, so the pages are read to the end.
 */
export async function findPublished(assetIds: string[]): Promise<PublishRow[] | null> {
  const found = new Map<string, PublishRow>();
  let seen = 0;
  for (let page = 1; ; page++) {
    const answer = await ask(
      `/market/selling/listings?assetIds=${assetIds.join(",")}&page=${page}&pageSize=${MAX_PUBLISH_ITEMS}`,
      asOwnListings,
      () => false,
    );
    if (answer.kind !== "ok") return null;
    for (const listing of answer.data.items) {
      const row = rowOfListing(listing);
      if (row && assetIds.includes(row.assetId)) found.set(row.assetId, row);
    }
    seen += answer.data.items.length;
    if (seen >= answer.data.totalCount || answer.data.items.length === 0)
      return [...found.values()];
  }
}

// ---------------- S28 ----------------

const isCheckoutCode = (code: string) => asCheckoutCode(code) !== null;

/** MK5, with the moment it was asked for. */
export async function fetchCheckout(
  listingId: string,
): Promise<Asked<Checkout> & { askedAt: number }> {
  const askedAt = Date.now();
  const answer = await ask(
    `/market/listings/${encodeURIComponent(listingId)}/checkout`,
    asCheckout,
    isCheckoutCode,
  );
  return { ...answer, askedAt };
}

/** MK19. The same request may be sent again: its id makes it the same order. */
export function placeOrder(request: OrderRequest): Promise<Asked<PlacedOrder>> {
  return ask("/market/orders", asPlacedOrder, isCheckoutCode, post(request, timeLimit()));
}
