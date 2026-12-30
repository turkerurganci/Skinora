/** T208 — wire shapes of the public marketplace reads (07 §13.4). */

export interface MarketNetworkStatus {
  network: string;
  acceptsNewOrders: boolean;
}

/** MK1 while the marketplace is open. */
export interface MarketStatus {
  isOpen: true;
  acceptsNewOrders: boolean;
  networks: MarketNetworkStatus[];
  commissionRate: number;
  approvalTimeoutMinutes: number;
  paymentTimeoutMinutes: number;
  deliveryTimeoutMinutes: number;
  listingLifetimeDays: number;
  settlementDays: number;
  minPrice: string;
  maxPrice: string;
}

/** MK1 — while closed nothing but the flag comes back. */
export type MarketStatusAnswer = MarketStatus | { isOpen: false };

export interface MarketPage<T> {
  items: T[];
  totalCount: number;
  page: number;
  pageSize: number;
}

/** One product of MK2. */
export interface MarketProductSummary {
  itemSlug: string;
  name: string;
  exterior: string | null;
  isStatTrak: boolean;
  isSouvenir: boolean;
  rarity: string | null;
  imageUrl: string | null;
  lowestPrice: string;
  sellerCount: number;
}

export interface MarketProductList extends MarketPage<MarketProductSummary> {
  exteriorCounts: Record<string, number>;
}

/** `SellerSummary` — never carries a SteamID, a profile link or an avatar. */
export interface SellerSummary {
  sellerId: string;
  displayName: string | null;
  initial: string | null;
  reputationScore: number | null;
  completedSaleCount: number;
  averageApprovalSeconds: number | null;
  deliveryRate: number | null;
}

/** T209 — one offer of MK3. */
export interface MarketOffer {
  listingId: string;
  price: string;
  seller: SellerSummary;
  wear: number;
  paintSeed: number;
  phase: string | null;
  stickers: { name: string }[];
  sellableNetworks: string[];
  isCheapest: boolean;
  /** Only the browser's read can say so: the page's server does not know who is signed in. */
  isOwn: boolean;
}

export interface MarketCheapestOffer {
  listingId: string;
  price: string;
  commissionAmount: string;
  /** The network with the lowest total; chosen by the backend. */
  network: string;
  networkFeeAmount: string;
  totalAmount: string;
  seller: SellerSummary;
  /** Not a field of MK3: read from the offers. */
  isOwn: boolean;
  /** The same; null when its row is not in this answer. */
  severalNetworks: boolean | null;
}

export interface MarketProduct {
  itemSlug: string;
  name: string;
  category: string;
  weapon: string | null;
  exterior: string | null;
  isStatTrak: boolean;
  isSouvenir: boolean;
  rarity: string | null;
  imageUrl: string | null;
  sellerCount: number;
  wearMin: number | null;
  wearMax: number | null;
}

/** MK3. */
export interface MarketProductPage {
  product: MarketProduct;
  cheapestOffer: MarketCheapestOffer | null;
  offers: MarketPage<MarketOffer>;
}

/** One listing of MK4. */
export interface MarketListing {
  listingId: string;
  itemSlug: string;
  name: string;
  exterior: string | null;
  imageUrl: string | null;
  price: string;
  wear: number;
}

/** MK4. */
export interface MarketSellerPage {
  seller: SellerSummary;
  /** "2026-03": month and year only. */
  memberSince: string;
  labels: string[];
  isOwn: boolean;
  listings: MarketPage<MarketListing>;
}

/**
 * What this visitor may see of the marketplace. `blocked`: the visitor's
 * country is refused (S03a). `failed`: the answer did not come.
 */
export type MarketAccess =
  | { kind: "open"; status: MarketStatus }
  | { kind: "closed" }
  | { kind: "blocked" }
  | { kind: "failed"; reason: "rateLimited" | "server" };

export type MarketFailure = Extract<MarketAccess, { kind: "failed" }>["reason"];

/**
 * S24: `products` is null when the list did not come although the market is
 * open. `invalidQuery`: the address was not understood, nothing was asked.
 */
export type MarketHomeAccess =
  | { kind: "open"; status: MarketStatus; products: MarketProductList }
  | {
      kind: "open";
      status: MarketStatus;
      products: null;
      reason: MarketFailure | "invalidQuery";
    }
  | Exclude<MarketAccess, { kind: "open" }>;

/** S25 and S26: the page, or why there is none. */
export type PageRefusal = Exclude<MarketAccess, { kind: "open" }> | { kind: "notFound" };
export type MarketPageAccess<T> = { kind: "open"; status: MarketStatus; data: T } | PageRefusal;
