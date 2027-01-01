import { count, fields, list, numberOrNull, parser, seller, text, textOrNull } from "./access";
import { parseSellerId } from "./pageQuery";
import { asRefusals, type OrderTerms, type Refusal } from "./refusal";
import type { SellerSummary } from "./types";

/** T210 — S28's answers (07 §13.7), copied field by field like the public ones. */

export interface CheckoutQuote {
  network: string;
  networkFeeAmount: string;
  totalAmount: string;
  hasRefundAddress: boolean;
  refundCooldownEndsAt: number | null;
  newAddressCooldownHours: number | null;
}

/** MK5. */
export interface Checkout {
  listing: {
    listingId: string;
    itemSlug: string;
    name: string;
    exterior: string | null;
    imageUrl: string | null;
    wear: number;
    paintSeed: number;
    phase: string | null;
    stickers: string[];
    seller: SellerSummary;
  };
  price: string;
  commissionRate: number;
  commissionAmount: string;
  quotes: CheckoutQuote[];
  hasTradeUrl: boolean;
  approvalTimeoutMinutes: number;
  paymentTimeoutMinutes: number;
  blockers: Refusal[];
}

export const asCheckout = parser((data): Checkout => {
  const answer = fields(data);
  const listing = fields(answer.listing);
  return {
    listing: {
      listingId: text(listing.listingId),
      itemSlug: text(listing.itemSlug),
      name: text(listing.name),
      exterior: textOrNull(listing.exterior),
      imageUrl: textOrNull(listing.imageUrl),
      wear: count(listing.wear),
      paintSeed: count(listing.paintSeed),
      phase: textOrNull(listing.phase),
      stickers: list(listing.stickers, (sticker) => text(fields(sticker).name)),
      seller: seller(listing.seller),
    },
    price: text(answer.price),
    commissionRate: count(answer.commissionRate),
    commissionAmount: text(answer.commissionAmount),
    quotes: list(answer.networkQuotes, (value) => {
      const quote = fields(value);
      const waits = Date.parse(textOrNull(quote.refundCooldownEndsAt) ?? "");
      return {
        network: text(quote.network),
        networkFeeAmount: text(quote.networkFeeAmount),
        totalAmount: text(quote.totalAmount),
        hasRefundAddress: quote.hasRefundAddress === true,
        refundCooldownEndsAt: Number.isNaN(waits) ? null : waits,
        newAddressCooldownHours: numberOrNull(quote.newAddressCooldownHours),
      };
    }),
    hasTradeUrl: answer.hasTradeUrl === true,
    approvalTimeoutMinutes: count(answer.approvalTimeoutMinutes),
    paymentTimeoutMinutes: count(answer.paymentTimeoutMinutes),
    blockers: asRefusals(answer.blockers),
  };
});

/** What the buyer sees, and therefore sends, for one network. Nothing is worked out here. */
export function termsOf(checkout: Checkout, network: string | null): OrderTerms | null {
  const quote = checkout.quotes.find((q) => q.network === network);
  return quote
    ? {
        price: checkout.price,
        commissionRate: checkout.commissionRate,
        commissionAmount: checkout.commissionAmount,
        networkFeeAmount: quote.networkFeeAmount,
        totalAmount: quote.totalAmount,
      }
    : null;
}

export function sameTerms(a: OrderTerms, b: OrderTerms): boolean {
  return (
    a.price === b.price &&
    a.commissionRate === b.commissionRate &&
    a.commissionAmount === b.commissionAmount &&
    a.networkFeeAmount === b.networkFeeAmount &&
    a.totalAmount === b.totalAmount
  );
}

/** The same page with the amounts ORDER_TOTAL_CHANGED gave for this network. */
export function withTerms(checkout: Checkout, network: string, terms: OrderTerms): Checkout {
  return {
    ...checkout,
    price: terms.price,
    commissionRate: terms.commissionRate,
    commissionAmount: terms.commissionAmount,
    quotes: checkout.quotes.map((quote) =>
      quote.network === network
        ? {
            ...quote,
            networkFeeAmount: terms.networkFeeAmount,
            totalAmount: terms.totalAmount,
          }
        : quote,
    ),
  };
}

/** MK19's answer as far as the next page needs it. */
export interface PlacedOrder {
  orderId: string;
  number: string;
  itemName: string;
  totalAmount: string;
  network: string;
  stage: string;
  approvalTimeoutMinutes: number | null;
}

/**
 * With an order id there is an order, whatever else is missing: only the id is
 * insisted on, so that it is never taken for an answer that was lost.
 */
export const asPlacedOrder = parser((data): PlacedOrder | null => {
  const order = fields(data);
  const orderId = parseSellerId(text(order.orderId));
  if (!orderId) return null;
  const item = (order.item ?? {}) as { name?: unknown };
  return {
    orderId,
    number: textOrNull(order.number) ?? "",
    itemName: textOrNull(item.name) ?? "",
    totalAmount: textOrNull(order.totalAmount) ?? "",
    network: textOrNull(order.network) ?? "",
    stage: textOrNull(order.stage) ?? "",
    approvalTimeoutMinutes: numberOrNull(order.approvalTimeoutMinutes),
  };
});

/** What MK19 gets. */
export interface OrderRequest {
  clientRequestId: string;
  listingId: string;
  network: string;
  expectedPrice: string;
  expectedTotal: string;
}

/**
 * Every code MK5 and MK19 can answer with (07 §13.1, §13.7) and where S28 shows
 * it. `refusal.parity.test.tsx` compares the list with the tables in 07.
 *
 *   screen — takes the page's place
 *   gone   — takes the page's place, with the next offer
 *   change — old and new amounts, asked again
 *   form   — something is missing or wrong in "delivery and refund" or the network
 *   block  — the buyer cannot order now
 *   wait   — the same press may be repeated after a moment
 *   check  — the order may exist: the same request is sent again
 */
export const CHECKOUT_CODES = {
  ORDER_TOTAL_CHANGED: "change",
  LISTING_TAKEN: "gone",
  LISTING_NOT_AVAILABLE: "gone",
  LISTING_NOT_FOUND: "screen",
  OWN_LISTING: "screen",
  NETWORK_NOT_SELLABLE: "form",
  MARKETPLACE_CLOSED: "screen",
  BUYER_MARKET_BANNED: "block",
  OPEN_ORDER_LIMIT_REACHED: "block",
  ORDER_PENDING_WITH_SELLER: "block",
  BUY_ATTEMPT_LIMIT_REACHED: "block",
  BUYER_TRADE_URL_MISSING: "form",
  BUYER_REFUND_ADDRESS_MISSING: "form",
  MOBILE_AUTHENTICATOR_REQUIRED: "block",
  ACCOUNT_FLAGGED: "block",
  STEAM_ACCOUNT_LIMITED: "block",
  STEAM_ACCOUNT_TOO_NEW: "block",
  WALLET_CHANGE_COOLDOWN_ACTIVE: "form",
  SANCTIONS_MATCH: "block",
  INVALID_WALLET_ADDRESS: "form",
  NETWORK_MIN_AMOUNT_NOT_MET: "form",
  STEAM_UNAVAILABLE: "wait",
  MARKET_BUSY: "wait",
  RATE_LIMIT_EXCEEDED: "wait",
  ORDER_REQUEST_IN_PROGRESS: "check",
  REQUEST_ID_REUSED: "block",
  VALIDATION_ERROR: "block",
  ACCOUNT_SUSPENDED: "screen",
} as const;
export type CheckoutCode = keyof typeof CHECKOUT_CODES;

export function asCheckoutCode(code: string): CheckoutCode | null {
  return Object.hasOwn(CHECKOUT_CODES, code) ? (code as CheckoutCode) : null;
}

/**
 * Answers the backend gives before it has looked for an order with this request
 * id (07 §13.7): after a request whose answer was lost they say nothing about
 * whether that order exists.
 */
const SAYS_NOTHING_ABOUT_THE_ORDER: readonly string[] = [
  "MARKETPLACE_CLOSED",
  "ACCOUNT_SUSPENDED",
  "MARKET_BUSY",
  "RATE_LIMIT_EXCEEDED",
  "VALIDATION_ERROR",
  "ORDER_REQUEST_IN_PROGRESS",
];

export function provesNoOrder(code: string): boolean {
  return asCheckoutCode(code) !== null && !SAYS_NOTHING_ABOUT_THE_ORDER.includes(code);
}
