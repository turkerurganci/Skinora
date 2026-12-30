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

export interface MarketProductList {
  items: MarketProductSummary[];
  exteriorCounts: Record<string, number>;
  totalCount: number;
  page: number;
  pageSize: number;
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

/**
 * What this visitor may see of the marketplace. `blocked`: the visitor's
 * country is refused (S03a). `failed`: the answer did not come.
 */
export type MarketAccess =
  | { kind: "open"; status: MarketStatus }
  | { kind: "closed" }
  | { kind: "blocked" }
  | { kind: "failed"; reason: "rateLimited" | "server" };

export interface MarketHomeQuery {
  q: string | null;
  category: string | null;
}

export type MarketFailure = Extract<MarketAccess, { kind: "failed" }>["reason"];

/** S24: `products` is null when the list did not come although the market is open. */
export type MarketHomeAccess =
  | { kind: "open"; status: MarketStatus; products: MarketProductList }
  | { kind: "open"; status: MarketStatus; products: null; reason: MarketFailure }
  | Exclude<MarketAccess, { kind: "open" }>;
