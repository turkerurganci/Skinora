import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { asCheckout, asPlacedOrder, provesNoOrder, sameTerms, termsOf } from "./checkout";
import {
  ATTEMPTS_STORAGE_KEY,
  attemptFor,
  attemptsOn,
  forgetEndedOrders,
  markAttempt,
  rememberedNetwork,
  rememberNetwork,
} from "./purchaseAttempt";
import { readRefusal } from "./refusal";
import {
  asSellInventory,
  changedByPercent,
  networksTooSmall,
  parsePercent,
  priceProblem,
  rowOfListing,
  totalOf,
  typedPrice,
  type SellNetwork,
} from "./sell";
import { emptyDraft, readSellDraft, SELL_DRAFT_STORAGE_KEY, writeSellDraft } from "./sellDraft";

/** T210 — the rules behind S27 and S28, without a screen. */

const LISTING = "7c9e6679-7425-40de-944b-e07fc1f90ae7";
const TERMS = { price: "50.00", totalAmount: "51.00" };

beforeEach(() => {
  localStorage.clear();
  sessionStorage.clear();
});
afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
});

describe("one agreement, one request id", () => {
  it("is the same for the same account, listing, network and amounts", () => {
    const first = attemptFor("u1", LISTING, "TRON", TERMS);
    expect(first.id).toMatch(/^[0-9a-f]{8}-([0-9a-f]{4}-){3}[0-9a-f]{12}$/);
    expect(attemptFor("u1", LISTING, "TRON", TERMS).id).toBe(first.id);
    markAttempt(first, "sent");
    expect(attemptFor("u1", LISTING, "TRON", TERMS)).toMatchObject({ id: first.id, state: "sent" });
  });

  it.each([
    ["account", ["u2", LISTING, "TRON", TERMS]],
    ["listing", ["u1", "0f8fad5b-d9cb-469f-a165-70867728950e", "TRON", TERMS]],
    ["network", ["u1", LISTING, "ETHEREUM", TERMS]],
    ["price", ["u1", LISTING, "TRON", { ...TERMS, price: "52.00" }]],
    ["total", ["u1", LISTING, "TRON", { ...TERMS, totalAmount: "51.50" }]],
  ] as [string, Parameters<typeof attemptFor>][])("is another one for another %s", (_, args) => {
    const first = attemptFor("u1", LISTING, "TRON", TERMS);
    expect(attemptFor(...args).id).not.toBe(first.id);
  });

  it("an order that ended is forgotten once the listing can be bought again", () => {
    const attempt = markAttempt(attemptFor("u1", LISTING, "TRON", TERMS), "placed", "o1");
    forgetEndedOrders("u1", LISTING, attempt.at - 1);
    expect(attemptsOn("u1", LISTING)).toHaveLength(1);
    forgetEndedOrders("u1", LISTING, attempt.at + 1);
    expect(attemptsOn("u1", LISTING)).toHaveLength(0);
  });

  it("an unanswered one is not forgotten then", () => {
    const attempt = markAttempt(attemptFor("u1", LISTING, "TRON", TERMS), "sent");
    forgetEndedOrders("u1", LISTING, attempt.at + 1);
    expect(attemptFor("u1", LISTING, "TRON", TERMS).id).toBe(attempt.id);
  });

  it("is kept on the page when storage is refused", () => {
    vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => {
      throw new Error("denied");
    });
    const first = attemptFor("u1", LISTING, "TRON", { ...TERMS, price: "1.00" });
    expect(attemptFor("u1", LISTING, "TRON", { ...TERMS, price: "1.00" }).id).toBe(first.id);
  });

  it("is dropped after a day; broken storage is not trusted", () => {
    const first = attemptFor("u1", LISTING, "TRON", TERMS);
    vi.useFakeTimers({ now: Date.now() + 25 * 3_600_000 });
    expect(attemptFor("u1", LISTING, "TRON", TERMS).id).not.toBe(first.id);
    localStorage.setItem(ATTEMPTS_STORAGE_KEY, JSON.stringify([{ id: 5 }, null, "x"]));
    expect(attemptsOn("u1", LISTING)).toEqual([]);
  });

  it("the ticked network belongs to its listing", () => {
    rememberNetwork(LISTING, "TRON");
    expect(rememberedNetwork(LISTING)).toBe("TRON");
    expect(rememberedNetwork("other")).toBeNull();
  });
});

describe("MK5 and MK19", () => {
  it("amounts are taken as the backend wrote them", () => {
    const checkout = asCheckout({
      listing: {
        listingId: LISTING,
        itemSlug: "a",
        name: "A",
        wear: 0.1,
        paintSeed: 1,
        stickers: [],
        seller: { sellerId: "s", completedSaleCount: 0, steamId: "76561198000000210" },
      },
      price: "50.00",
      commissionRate: 0.02,
      commissionAmount: "1.00",
      // Deliberately not price + commission + fee: the screen may not "correct" it.
      networkQuotes: [{ network: "TRON", networkFeeAmount: "2.10", totalAmount: "53.17" }],
      hasTradeUrl: true,
      approvalTimeoutMinutes: 30,
      paymentTimeoutMinutes: 60,
      blockers: [{ code: "ACCOUNT_FLAGGED", details: null }, "x"],
    })!;
    expect(termsOf(checkout, "TRON")!.totalAmount).toBe("53.17");
    expect(termsOf(checkout, "ETHEREUM")).toBeNull();
    expect(checkout.blockers.map((b) => b.code)).toEqual(["ACCOUNT_FLAGGED"]);
    expect(JSON.stringify(checkout)).not.toContain("76561198000000210");
    const terms = termsOf(checkout, "TRON")!;
    for (const field of ["price", "commissionAmount", "networkFeeAmount", "totalAmount"] as const)
      expect(sameTerms(terms, { ...terms, [field]: "9.99" }), field).toBe(false);
    expect(sameTerms(terms, { ...terms, commissionRate: 0.03 })).toBe(false);
  });

  it("an order id is an order, whatever else is missing", () => {
    expect(asPlacedOrder({ orderId: LISTING })).toMatchObject({ orderId: LISTING, stage: "" });
    expect(asPlacedOrder({ orderId: "1" })).toBeNull();
    expect(asPlacedOrder({})).toBeNull();
  });

  it("only an answer given after the repeat was looked up proves there is no order", () => {
    for (const code of ["LISTING_TAKEN", "ORDER_TOTAL_CHANGED", "STEAM_UNAVAILABLE"])
      expect(provesNoOrder(code), code).toBe(true);
    for (const code of [
      "MARKETPLACE_CLOSED",
      "ACCOUNT_SUSPENDED",
      "MARKET_BUSY",
      "RATE_LIMIT_EXCEEDED",
      "ORDER_REQUEST_IN_PROGRESS",
      "SOMETHING_NEW",
    ])
      expect(provesNoOrder(code), code).toBe(false);
  });

  it("a wait without a time is still a wait; broken details are left out", () => {
    vi.useFakeTimers({ now: 1_000_000 });
    expect(readRefusal("MARKET_BUSY", null).until).toBe(1_010_000);
    expect(readRefusal("RATE_LIMIT_EXCEEDED", null, 42).until).toBe(1_042_000);
    expect(readRefusal("LISTING_TAKEN", { nextOffer: { listingId: "x" } })).toMatchObject({
      until: null,
      nextOffer: null,
    });
    expect(readRefusal("ORDER_PENDING_WITH_SELLER", { orderId: "../x" }).orderId).toBeNull();
  });
});

describe("prices of S27", () => {
  const network = (name: string, minPrice: string): SellNetwork => ({
    network: name,
    acceptsNewOrders: true,
    payoutAddress: "x",
    cooldownEndsAt: null,
    newAddressCooldownHours: null,
    minPrice,
  });
  const LIMITS = { minPrice: "10.00", maxPrice: "2900.00" };
  const BOTH = [network("TRON", "50.00"), network("ETHEREUM", "10.00")];

  it.each([
    ["", "missing"],
    ["abc", "missing"],
    ["-5", "missing"],
    ["1e3", "missing"],
    ["9.99", "range"],
    ["2900.01", "range"],
    ["10.001", "decimals"],
    ["10", null],
    ["2900.00", null],
  ])("%j → %s", (price, problem) => {
    expect(priceProblem(price, LIMITS, BOTH)).toBe(problem);
  });

  it("'1,000' is never a thousand", () => {
    expect(typedPrice("10,5")).toBe("10.5");
    expect(priceProblem(typedPrice("1,000"), LIMITS, BOTH)).toBe("decimals");
  });

  it("a network the price is too low for", () => {
    expect(networksTooSmall("49.99", BOTH)).toEqual(["TRON"]);
    expect(networksTooSmall("50", BOTH)).toEqual([]);
    expect(priceProblem("49.99", LIMITS, [BOTH[0]])).toBe("network");
  });

  it.each([
    ["-5", "50.00", "47.50"],
    ["+10", "10.05", "11.06"],
    ["-5", "10.10", "9.60"],
    ["0.5", "1.00", "1.01"],
    ["900", "10.00", "100.00"],
    ["−90", "10.00", "1.00"],
  ])("%s%% of %s is %s", (percent, price, expected) => {
    expect(changedByPercent(price, parsePercent(percent)!)).toBe(expected);
  });

  it("a percentage MK9 would not take either", () => {
    for (const wrong of ["0", "-91", "901", "x", "", "5.555"])
      expect(parsePercent(wrong), wrong).toBeNull();
    expect(changedByPercent("", 500)).toBeNull();
  });

  it("the sum is made in cents", () => {
    expect(totalOf(["0.10", "0.20", "", "x"])).toBe("0.30");
  });
});

describe("S27's answers", () => {
  it("a missing 'complete' is not complete; a listing that closed is not an open one", () => {
    const answer = asSellInventory({
      blockers: [],
      networks: [],
      remainingListingSlots: 5,
      items: [{ assetId: "1", name: "A" }],
    });
    expect(answer).toMatchObject({ inventoryComplete: false });
    expect(asSellInventory({ items: [] })).toBeNull();
    const own = { assetId: "1", closeReason: null, hiddenReasons: [] as string[] };
    expect(rowOfListing({ ...own, status: "CLOSED" })).toBeNull();
    expect(rowOfListing({ ...own, status: "ACTIVE" })!.outcome).toBe("PUBLISHED");
    expect(rowOfListing({ ...own, status: "IN_REVIEW" })!.outcome).toBe("IN_REVIEW");
    expect(
      rowOfListing({ ...own, status: "ACTIVE", hiddenReasons: ["NOT_SELLING"] })!.outcome,
    ).toBe("PUBLISHED_HIDDEN");
  });

  it("the draft belongs to one account; a changed one is not trusted", () => {
    const draft = {
      ...emptyDraft("u1"),
      step: "price" as const,
      items: [{ assetId: "11", price: "5" }],
    };
    writeSellDraft(draft);
    expect(readSellDraft("u1")).toEqual(draft);
    expect(readSellDraft("u2")).toEqual(emptyDraft("u2"));
    sessionStorage.setItem(
      SELL_DRAFT_STORAGE_KEY,
      JSON.stringify({ ...draft, items: [{ assetId: "1&x=2", price: "5" }] }),
    );
    expect(readSellDraft("u1")).toEqual(emptyDraft("u1"));
  });
});
