import type {
  MarketAccess,
  MarketListing,
  MarketOffer,
  MarketPage,
  MarketProductList,
  MarketProductPage,
  MarketSellerPage,
  MarketStatus,
  MarketStatusAnswer,
  PageRefusal,
  SellerSummary,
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

/** T209 — the same for S25 and S26, whose subject may not exist. */
export function pageRefusal(status: number, code: string | null): PageRefusal {
  return code === "PRODUCT_NOT_FOUND" || code === "SELLER_NOT_FOUND"
    ? { kind: "notFound" }
    : marketRefusal(status, code);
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

/*
 * T209 (⚠ GÜVENLİK) — MK2, MK3 and MK4 are copied field by field. What a page
 * gets here is written into its first HTML and into the in-app navigation
 * answer, so a field the backend should not have sent (SteamID, asset id,
 * avatar) must not travel on just because it was in the body.
 */

export type Fields = Record<string, unknown>;
export class UnusableAnswer extends Error {}

/** `read` throws on the first part a screen could not be drawn from. */
export function parser<T>(read: (data: unknown) => T): (data: unknown) => T | null {
  return (data) => {
    try {
      return read(data);
    } catch (error) {
      if (error instanceof UnusableAnswer) return null;
      throw error;
    }
  };
}

export function fields(value: unknown): Fields {
  if (!isObject(value) || Array.isArray(value)) throw new UnusableAnswer();
  return value as Fields;
}
export function text(value: unknown): string {
  if (typeof value !== "string") throw new UnusableAnswer();
  return value;
}
export function count(value: unknown): number {
  if (typeof value !== "number" || !Number.isFinite(value)) throw new UnusableAnswer();
  return value;
}
export function list<T>(value: unknown, read: (item: unknown) => T): T[] {
  if (!Array.isArray(value)) throw new UnusableAnswer();
  return value.map(read);
}
export const textOrNull = (value: unknown) => (typeof value === "string" ? value : null);
export const numberOrNull = (value: unknown) => (typeof value === "number" ? value : null);

function page<T>(value: unknown, read: (item: unknown) => T): MarketPage<T> {
  const data = fields(value);
  const pageSize = count(data.pageSize);
  if (pageSize < 1) throw new UnusableAnswer();
  return {
    items: list(data.items, read),
    totalCount: count(data.totalCount),
    page: count(data.page),
    pageSize,
  };
}

function itemLook(item: Fields) {
  return {
    itemSlug: text(item.itemSlug),
    name: text(item.name),
    exterior: textOrNull(item.exterior),
    imageUrl: textOrNull(item.imageUrl),
  };
}

export function seller(value: unknown): SellerSummary {
  const data = fields(value);
  return {
    sellerId: text(data.sellerId),
    displayName: textOrNull(data.displayName),
    initial: textOrNull(data.initial),
    reputationScore: numberOrNull(data.reputationScore),
    completedSaleCount: count(data.completedSaleCount),
    averageApprovalSeconds: numberOrNull(data.averageApprovalSeconds),
    deliveryRate: numberOrNull(data.deliveryRate),
  };
}

/** MK2's answer, or null when a card could not be drawn from it. */
export const asProductList = parser((data): MarketProductList => {
  const { exteriorCounts } = fields(data);
  return {
    ...page(data, (value) => {
      const item = fields(value);
      return {
        ...itemLook(item),
        isStatTrak: item.isStatTrak === true,
        isSouvenir: item.isSouvenir === true,
        rarity: textOrNull(item.rarity),
        lowestPrice: text(item.lowestPrice),
        sellerCount: count(item.sellerCount),
      };
    }),
    exteriorCounts: Object.fromEntries(
      Object.entries(isObject(exteriorCounts) ? exteriorCounts : {}).map(([key, value]) => [
        key,
        count(value),
      ]),
    ),
  };
});

function offer(value: unknown): MarketOffer {
  const data = fields(value);
  return {
    listingId: text(data.listingId),
    price: text(data.price),
    seller: seller(data.seller),
    wear: count(data.wear),
    paintSeed: count(data.paintSeed),
    phase: textOrNull(data.phase),
    stickers: list(data.stickers, (sticker) => ({ name: text(fields(sticker).name) })),
    sellableNetworks: list(data.sellableNetworks, text),
    isCheapest: data.isCheapest === true,
    isOwn: data.isOwn === true,
  };
}

/** MK3's answer (S25). */
export const asProductPage = parser((data): MarketProductPage => {
  const answer = fields(data);
  const product = fields(answer.product);
  const offers = page(answer.offers, offer);
  const cheapest = answer.cheapestOffer == null ? null : fields(answer.cheapestOffer);
  const cheapestRow = offers.items.find((o) => o.listingId === cheapest?.listingId);
  return {
    product: {
      ...itemLook(product),
      category: text(product.category),
      weapon: textOrNull(product.weapon),
      isStatTrak: product.isStatTrak === true,
      isSouvenir: product.isSouvenir === true,
      rarity: textOrNull(product.rarity),
      sellerCount: count(product.sellerCount),
      wearMin: numberOrNull(product.wearMin),
      wearMax: numberOrNull(product.wearMax),
    },
    cheapestOffer: cheapest && {
      listingId: text(cheapest.listingId),
      price: text(cheapest.price),
      commissionAmount: text(cheapest.commissionAmount),
      network: text(cheapest.network),
      networkFeeAmount: text(cheapest.networkFeeAmount),
      totalAmount: text(cheapest.totalAmount),
      seller: seller(cheapest.seller),
      isOwn: cheapestRow?.isOwn === true,
      severalNetworks: cheapestRow ? cheapestRow.sellableNetworks.length > 1 : null,
    },
    offers,
  };
});

/** MK4's answer (S26). */
export const asSellerPage = parser((data): MarketSellerPage => {
  const answer = fields(data);
  const memberSince = text(answer.memberSince);
  if (!/^\d{4}-(0[1-9]|1[0-2])$/.test(memberSince)) throw new UnusableAnswer();
  return {
    seller: seller(answer.seller),
    memberSince,
    labels: list(answer.labels, text),
    isOwn: answer.isOwn === true,
    listings: page(answer.listings, (value): MarketListing => {
      const listing = fields(value);
      return {
        ...itemLook(listing),
        listingId: text(listing.listingId),
        price: text(listing.price),
        wear: count(listing.wear),
      };
    }),
  };
});
