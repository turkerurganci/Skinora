import { centsToString, toCents } from "@/lib/utils/money";
import { count, fields, list, numberOrNull, parser, text, textOrNull } from "./access";
import { asRefusals, type Refusal } from "./refusal";

/**
 * T210 — S27's answers (07 §13.5). They are about the seller's own items, so
 * `assetId` and the Steam price are fields here and nowhere else.
 */

export const UNSELLABLE_REASONS = [
  "TRADE_LOCKED",
  "NOT_TRACEABLE",
  "IN_PRIVATE_SALE",
  "ALREADY_LISTED",
] as const;
export type UnsellableReason = (typeof UNSELLABLE_REASONS)[number];

export interface SellItem {
  assetId: string;
  name: string;
  exterior: string | null;
  imageUrl: string | null;
  wear: number | null;
  /** An unknown reason also keeps the item from being chosen. */
  unsellableReason: string | null;
}

export interface SellNetwork {
  network: string;
  acceptsNewOrders: boolean;
  payoutAddress: string | null;
  cooldownEndsAt: number | null;
  newAddressCooldownHours: number | null;
  minPrice: string;
}

/** MK6. */
export interface SellInventory {
  blockers: Refusal[];
  networks: SellNetwork[];
  remainingListingSlots: number;
  inventoryComplete: boolean;
  items: SellItem[];
}

export const asSellInventory = parser((data): SellInventory => {
  const answer = fields(data);
  return {
    blockers: asRefusals(answer.blockers),
    networks: list(answer.networks, (value) => {
      const network = fields(value);
      const waits = Date.parse(textOrNull(network.cooldownEndsAt) ?? "");
      return {
        network: text(network.network),
        acceptsNewOrders: network.acceptsNewOrders === true,
        payoutAddress: textOrNull(network.payoutAddress),
        cooldownEndsAt: Number.isNaN(waits) ? null : waits,
        newAddressCooldownHours: numberOrNull(network.newAddressCooldownHours),
        minPrice: text(network.minPrice),
      };
    }),
    remainingListingSlots: count(answer.remainingListingSlots),
    // Missing is not "complete": the page then only says less than it could.
    inventoryComplete: answer.inventoryComplete === true,
    items: list(answer.items, (value) => {
      const item = fields(value);
      return {
        assetId: text(item.assetId),
        name: text(item.name),
        exterior: textOrNull(item.exterior),
        imageUrl: textOrNull(item.imageUrl),
        wear: numberOrNull(item.wear),
        unsellableReason: textOrNull(item.unsellableReason),
      };
    }),
  };
});

/** MK7. */
export interface PriceHint {
  assetId: string;
  cheapestPrice: string | null;
  steamPrice: string | null;
  steamPriceStatus: string;
}

export const asPriceHints = parser((data): PriceHint[] =>
  list(fields(data).items, (value) => {
    const hint = fields(value);
    return {
      assetId: text(hint.assetId),
      cheapestPrice: textOrNull(hint.cheapestPrice),
      steamPrice: textOrNull(hint.steamPrice),
      steamPriceStatus: text(hint.steamPriceStatus),
    };
  }),
);

export const PUBLISH_OUTCOMES = [
  "PUBLISHED",
  "PUBLISHED_HIDDEN",
  "IN_REVIEW",
  "NOT_PUBLISHED",
] as const;
export type PublishOutcome = (typeof PUBLISH_OUTCOMES)[number];

/** One row of MK8. */
export interface PublishRow {
  assetId: string;
  outcome: PublishOutcome;
  hiddenReasons: string[];
  reviewReasons: string[];
  reason: string | null;
}

export const asPublishRows = parser((data): PublishRow[] =>
  list(fields(data).results, (value) => {
    const row = fields(value);
    const outcome = PUBLISH_OUTCOMES.find((known) => known === row.outcome);
    return {
      assetId: text(row.assetId),
      // An outcome this build does not know is looked up, not guessed.
      outcome: outcome ?? "NOT_PUBLISHED",
      hiddenReasons: list(row.hiddenReasons, text),
      reviewReasons: list(row.reviewReasons, text),
      reason: outcome ? textOrNull(row.reason) : UNEXPECTED_ERROR,
    };
  }),
);

/** "Not written" is not what it says: the listing may be there (07 MK8). */
export const UNEXPECTED_ERROR = "UNEXPECTED_ERROR";

/** MK14 as far as the check of a lost answer needs it. */
export interface OwnListing {
  assetId: string;
  status: string;
  closeReason: string | null;
  hiddenReasons: string[];
}

export const asOwnListings = parser((data) => {
  const page = fields(data);
  return {
    totalCount: count(page.totalCount),
    items: list(page.items, (value): OwnListing => {
      const row = fields(value);
      return {
        assetId: text(row.assetId),
        status: text(row.status),
        closeReason: textOrNull(row.closeReason),
        hiddenReasons: list(row.hiddenReasons, text),
      };
    }),
  };
});

/** What a listing that is there says about the request that opened it. */
export function rowOfListing(listing: OwnListing): PublishRow | null {
  if (listing.status === "CLOSED" || listing.closeReason !== null) return null;
  const inReview = listing.status === "IN_REVIEW";
  return {
    assetId: listing.assetId,
    outcome: inReview
      ? "IN_REVIEW"
      : listing.hiddenReasons.length > 0
        ? "PUBLISHED_HIDDEN"
        : "PUBLISHED",
    hiddenReasons: inReview ? [] : listing.hiddenReasons,
    // MK14 does not carry them; the text without a reason is written.
    reviewReasons: inReview ? ["GENERAL"] : [],
    reason: null,
  };
}

/** What stops the seller as a whole (07 §13.5 table): boxes in the form's place. */
export const SELLER_BLOCKERS = [
  "MARKET_SALES_BANNED",
  "SELLER_UNDER_REVIEW",
  "SELLER_REVIEW_REJECTED",
  "LISTING_LIMIT_REACHED",
  "SELLER_WALLET_ADDRESS_MISSING",
  "PAYOUT_ADDRESS_COOLDOWN_ACTIVE",
  "MARKET_CONGESTED",
  "MOBILE_AUTHENTICATOR_REQUIRED",
  "STEAM_ACCOUNT_LIMITED",
  "STEAM_ACCOUNT_TOO_NEW",
  "ACCOUNT_FLAGGED",
  "SANCTIONS_MATCH",
] as const;

/** The rest of what MK6, MK7 and MK8 refuse with (07 §13.1, §13.5). */
export const SELL_ERRORS = [
  "INVENTORY_PRIVATE",
  "INVENTORY_NOT_FOUND",
  "STEAM_UNAVAILABLE",
  "MARKET_BUSY",
  "RATE_LIMIT_EXCEEDED",
  "NETWORK_NOT_SELLABLE",
  "MARKETPLACE_CLOSED",
  "ACCOUNT_SUSPENDED",
  "VALIDATION_ERROR",
] as const;

/** `NOT_PUBLISHED` reasons of one row; a request stopped halfway adds the codes above. */
export const ROW_REASONS = [
  "ITEM_NOT_IN_INVENTORY",
  "ITEM_NOT_TRADEABLE",
  "ITEM_NOT_TRACEABLE",
  "ITEM_IN_PRIVATE_SALE",
  "ITEM_ALREADY_LISTED",
  "PRICE_OUT_OF_RANGE",
  "NETWORK_MIN_AMOUNT_NOT_MET",
  "LISTING_LIMIT_REACHED",
  "DUPLICATE_ITEM",
  "STEAM_UNAVAILABLE",
  UNEXPECTED_ERROR,
] as const;

export const HIDDEN_REASONS = [
  "NO_RESPONSE",
  "INVENTORY_PRIVATE",
  "NOT_SELLING",
  "ORDER_LIMIT",
  "SALES_BAN",
  "SELLER_REVIEW",
  "SELLER_REVIEW_REJECTED",
  "ACCOUNT_CONDITION",
  "MARKETPLACE_CLOSED",
  "NO_SELLABLE_NETWORK",
  "PAYOUT_ADDRESS_COOLDOWN",
  "CONGESTED",
  "ITEM_IN_SALE",
] as const;

export const REVIEW_REASONS = ["PRICE", "PREVIOUSLY_REMOVED", "GENERAL"] as const;

export function isSellerBlocker(code: string): boolean {
  return (SELLER_BLOCKERS as readonly string[]).includes(code);
}
export function isSellRefusal(code: string): boolean {
  return isSellerBlocker(code) || (SELL_ERRORS as readonly string[]).includes(code);
}

/** MK8 takes at most this many (07 §13.5). */
export const MAX_PUBLISH_ITEMS = 100;

/** A network that can be ticked: open and with an address whose waiting time is over. */
export function isUsable(network: SellNetwork, now: number): boolean {
  return (
    network.payoutAddress !== null &&
    (network.cooldownEndsAt === null || network.cooldownEndsAt <= now)
  );
}

/**
 * For the search in the seller's own items. Item names are English on every
 * page; with the rules of Turkish "ice" would not find "Ice Coaled".
 */
export const foldForSearch = (value: string) => value.replace(/[İIı]/g, "i").toLowerCase();

// ---------------- prices ----------------

export type PriceProblem = "missing" | "range" | "decimals" | "network";

/**
 * A decimal comma becomes the point the whole marketplace writes, in the field,
 * where the seller sees it. "1,000" turns into "1.000", which is refused for its
 * decimals and never read as a thousand.
 */
export const typedPrice = (value: string) => value.replace(/,/g, ".").trim();

export function priceProblem(
  price: string,
  limits: { minPrice: string; maxPrice: string },
  chosen: readonly SellNetwork[],
): PriceProblem | null {
  const cents = toCents(price);
  if (cents === null) return /^\d+\.\d{3,}$/.test(price) ? "decimals" : "missing";
  const [min, max] = [toCents(limits.minPrice) ?? 0, toCents(limits.maxPrice) ?? Infinity];
  if (cents < min || cents > max) return "range";
  if (chosen.length > 0 && chosen.every((n) => (toCents(n.minPrice) ?? 0) > cents))
    return "network";
  return null;
}

/** Chosen networks this price is too low for. */
export function networksTooSmall(price: string, chosen: readonly SellNetwork[]): string[] {
  const cents = toCents(price);
  return cents === null
    ? []
    : chosen.filter((n) => (toCents(n.minPrice) ?? 0) > cents).map((n) => n.network);
}

/** What MK9's `MATCH_CHEAPEST` does (07 §13.6): a price is never raised to it. */
export type CheapestMatch = { price: string } | "ALREADY_CHEAPEST" | "NO_OTHER_OFFER";

/** An item without a price yet takes the cheapest one. */
export function matchCheapest(price: string, cheapest: string | null): CheapestMatch {
  const others = cheapest === null ? null : toCents(cheapest);
  if (others === null) return "NO_OTHER_OFFER";
  const own = toCents(price);
  return own !== null && own <= others ? "ALREADY_CHEAPEST" : { price: centsToString(others) };
}

/** As MK9's `PERCENT` (07 §13.6): −90 … 900, not 0, half away from zero, whole cents. */
export const PERCENT_LIMITS = { min: -90, max: 900 } as const;

/** Hundredths of a percent, or null when it is not such a number. */
export function parsePercent(value: string): number | null {
  const match = /^([+-]?)(\d{1,3})(?:\.(\d{1,2}))?$/.exec(typedPrice(value).replace("−", "-"));
  if (!match) return null;
  const size = Number(match[2]) * 100 + Number((match[3] ?? "").padEnd(2, "0"));
  const units = match[1] === "-" ? -size : size;
  return units !== 0 && units >= PERCENT_LIMITS.min * 100 && units <= PERCENT_LIMITS.max * 100
    ? units
    : null;
}

export function changedByPercent(price: string, units: number): string | null {
  const cents = toCents(price);
  if (cents === null) return null;
  const scaled = cents * (10_000 + units);
  return Number.isSafeInteger(scaled) ? centsToString(Math.floor((scaled + 5_000) / 10_000)) : null;
}

/** Sum of the prices that can be read, written like every other amount. */
export function totalOf(prices: readonly string[]): string {
  return centsToString(prices.reduce((sum, price) => sum + (toCents(price) ?? 0), 0));
}
