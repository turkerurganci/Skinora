import { parseSellerId } from "./pageQuery";
import type { SellerSummary } from "./types";
import { seller } from "./access";

/**
 * T210 — why S27 or S28 did not get what it asked for (07 §13.5, §13.7). Only
 * the details the screens write are taken out of the answer.
 */
export interface Refusal {
  code: string;
  /** When it may be tried again or the block ends; milliseconds. */
  until: number | null;
  limit: number | null;
  days: number | null;
  /** The reader's own order; only a value that can be an order id. */
  orderId: string | null;
  network: string | null;
  networks: string[];
  nextOffer: NextOffer | null;
  terms: OrderTerms | null;
}

/** Another listing of the same product (07 §13.7 `nextOffer`). */
export interface NextOffer {
  listingId: string;
  price: string;
  totalAmount: string;
  priceDifference: string;
  wear: number;
  seller: SellerSummary;
}

/** Every amount the buyer agrees to on one network, as the backend wrote it. */
export interface OrderTerms {
  price: string;
  commissionRate: number;
  commissionAmount: string;
  networkFeeAmount: string;
  totalAmount: string;
}

/** A wait the backend asked for without saying how long. */
const DEFAULT_WAIT_SECONDS = 10;
/** Codes that always mean "not now": without a time the button would invite a second try at once. */
const WAIT_CODES = ["MARKET_BUSY", "RATE_LIMIT_EXCEEDED", "BUY_ATTEMPT_LIMIT_REACHED"];

const text = (value: unknown) => (typeof value === "string" ? value : null);
const number = (value: unknown) =>
  typeof value === "number" && Number.isFinite(value) ? value : null;
const texts = (value: unknown) =>
  Array.isArray(value) ? value.filter((v): v is string => typeof v === "string") : [];

function time(value: unknown): number | null {
  const at = typeof value === "string" ? Date.parse(value) : NaN;
  return Number.isNaN(at) ? null : at;
}

export function readRefusal(
  code: string,
  details: unknown,
  retryAfterSeconds: number | null = null,
): Refusal {
  const d = (typeof details === "object" && details !== null ? details : {}) as Record<
    string,
    unknown
  >;
  const wait =
    number(d.retryAfterSeconds) ??
    retryAfterSeconds ??
    (WAIT_CODES.includes(code) ? DEFAULT_WAIT_SECONDS : null);
  return {
    code,
    until:
      time(d.bannedUntil) ??
      time(d.availableAt) ??
      (wait !== null && wait > 0 ? Date.now() + wait * 1000 : null),
    limit: number(d.limit),
    days: number(d.remainingDays),
    orderId: parseSellerId(text(d.orderId) ?? ""),
    network: text(d.network),
    networks: texts(d.networks ?? d.sellableNetworks),
    nextOffer: asNextOffer(d.nextOffer),
    terms: asTerms(d),
  };
}

export function asRefusals(value: unknown): Refusal[] {
  if (!Array.isArray(value)) return [];
  return value.flatMap((row) => {
    const code = text((row as Record<string, unknown> | null)?.code);
    return code ? [readRefusal(code, (row as Record<string, unknown>).details)] : [];
  });
}

/** An offer that cannot be drawn whole is not offered. */
function asNextOffer(value: unknown): NextOffer | null {
  if (typeof value !== "object" || value === null) return null;
  const offer = value as Record<string, unknown>;
  const listingId = parseSellerId(text(offer.listingId) ?? "");
  const [price, totalAmount, priceDifference, wear] = [
    text(offer.price),
    text(offer.totalAmount),
    text(offer.priceDifference),
    number(offer.wear),
  ];
  if (!listingId || !price || !totalAmount || !priceDifference || wear === null) return null;
  try {
    return { listingId, price, totalAmount, priceDifference, wear, seller: seller(offer.seller) };
  } catch {
    return null;
  }
}

function asTerms(d: Record<string, unknown>): OrderTerms | null {
  const [price, commissionAmount, networkFeeAmount, totalAmount, commissionRate] = [
    text(d.price),
    text(d.commissionAmount),
    text(d.networkFeeAmount),
    text(d.totalAmount),
    number(d.commissionRate),
  ];
  return price && commissionAmount && networkFeeAmount && totalAmount && commissionRate !== null
    ? { price, commissionRate, commissionAmount, networkFeeAmount, totalAmount }
    : null;
}
