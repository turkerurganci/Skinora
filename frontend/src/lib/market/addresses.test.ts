import { describe, expect, it } from "vitest";
import { asProductList, asProductPage, asSellerPage } from "./access";
import {
  EMPTY_HOME_QUERY,
  activeFilters,
  hasProblems,
  marketHomePath,
  normalizeNumberInput,
  parseMarketHomeQuery,
  productsQuery,
  withFilters,
  withoutFilter,
  withoutPanelFilters,
} from "./homeQuery";
import { parseItemSlug, parseListingsPage, parseOffersQuery, parseSellerId } from "./pageQuery";

const FULL = {
  q: "red line",
  category: "RIFLE",
  weapon: "AK-47",
  exterior: "FACTORY_NEW,FIELD_TESTED",
  wearMin: "0.05",
  wearMax: "0.3",
  priceMin: "10",
  priceMax: "250.5",
  minReputation: "4.5",
  maxApprovalMinutes: "15",
  statTrak: "true",
  souvenir: "true",
  network: "TRON",
  sort: "price_desc",
  page: "3",
};
const fromPath = (path: string) =>
  parseMarketHomeQuery(Object.fromEntries(new URL(path, "http://x").searchParams));

describe("S24's address (T209)", () => {
  it("every filter, the order and the page survive the trip through the address", () => {
    const query = parseMarketHomeQuery(FULL);
    expect(hasProblems(query)).toBe(false);
    expect(Object.fromEntries(new URL(marketHomePath(query), "http://x").searchParams)).toEqual(
      FULL,
    );
    expect(fromPath(marketHomePath(query))).toEqual(query);
    expect(marketHomePath(EMPTY_HOME_QUERY)).toBe("/market");
  });

  it("MK2 is asked with its own names", () => {
    const sent = new URLSearchParams(productsQuery(parseMarketHomeQuery(FULL)));
    const filters = Object.entries(FULL).filter(([name]) => name !== "sort");
    expect(Object.fromEntries(sent)).toEqual({
      ...Object.fromEntries(filters),
      sortBy: "price",
      sortOrder: "desc",
    });
    expect(productsQuery(parseMarketHomeQuery({ sort: "newest" }))).toBe(
      "?sortBy=publishedAt&sortOrder=desc",
    );
  });

  it.each<[Record<string, string>, object]>([
    [{ wearMin: "0.5", wearMax: "0.1" }, { wear: "order" }],
    [{ wearMin: "1.2" }, { wear: "number" }],
    [{ priceMin: "20", priceMax: "10" }, { price: "order" }],
    [{ priceMax: "-5" }, { price: "number" }],
    [{ priceMin: "1e3" }, { price: "number" }],
    [{ priceMin: "abc" }, { price: "number" }],
    [{ q: "a" }, { search: true }],
    [{ q: "a b c d e f g h i j k" }, { search: true }],
    [{ q: "|  |" }, { search: true }],
    [{ q: "x".repeat(101) }, { search: true }],
    [{ category: "STICKER" }, { filter: true }],
    [{ exterior: "FACTORY_NEW,NEW" }, { filter: true }],
    [{ network: "BITCOIN" }, { filter: true }],
    [{ minReputation: "3" }, { filter: true }],
    [{ statTrak: "1" }, { filter: true }],
    [{ weapon: "x".repeat(61) }, { filter: true }],
    [{ weapon: "AK\u0000" }, { filter: true }],
  ])("%j is a problem", (params, problems) => {
    expect(parseMarketHomeQuery(params).problems).toEqual(problems);
  });

  it("ten different words are a search; an unknown order or page is the default", () => {
    expect(hasProblems(parseMarketHomeQuery({ q: "a b c d e f g h i j a | b" }))).toBe(false);
    for (const page of ["0", "-1", "1.5", "x", "99999999"]) {
      const query = parseMarketHomeQuery({ sort: "cheap", page });
      expect(query).toEqual(EMPTY_HOME_QUERY);
    }
  });

  it("a changed filter goes back to page one and keeps the order", () => {
    const next = withFilters(parseMarketHomeQuery(FULL), { weapon: null });
    expect(next).toMatchObject({ page: 1, sort: "price_desc", weapon: null, statTrak: true });
  });

  it("a corrected range loses its problem, another one keeps being left out", () => {
    const wrong = parseMarketHomeQuery({ priceMin: "9", priceMax: "1", wearMin: "7" });
    const next = withFilters(wrong, { priceMin: "1", priceMax: "9" });
    expect(next.problems).toEqual({});
    expect(marketHomePath(next)).toBe("/market?priceMin=1&priceMax=9");
  });

  it("each active filter can be taken away alone; the panel leaves search and category", () => {
    const query = parseMarketHomeQuery(FULL);
    const filters = activeFilters(query);
    expect(filters).toHaveLength(12);
    for (const filter of filters) {
      const rest = activeFilters(withoutFilter(query, filter));
      expect(rest).toEqual(filters.filter((other) => other !== filter));
    }
    expect(marketHomePath(withoutPanelFilters(query))).toBe(
      "/market?q=red+line&category=RIFLE&sort=price_desc",
    );
  });

  it("reads numbers as people type them", () => {
    expect(
      ["33,75", "1,240.50", "1,240", " 12 ", "", "0,15", "x"].map(normalizeNumberInput),
    ).toEqual(["33.75", "1240.50", "1240", "12", null, "0.15", "x"]);
  });
});

describe("S25's and S26's addresses (T209)", () => {
  it("a product name that could leave the endpoint is no product", () => {
    expect(parseItemSlug("ak-47-redline-field-tested")).toBe("ak-47-redline-field-tested");
    expect(parseItemSlug(encodeURIComponent("m4a4-龍王-field-tested"))).toBe(
      "m4a4-龍王-field-tested",
    );
    for (const bad of ["..", "%2e%2e", "a%2F..%2Fb", "a?b", "a%3Fb", "%", "", "-a", "a b"]) {
      expect(parseItemSlug(bad), bad).toBeNull();
    }
    expect(parseItemSlug("a".repeat(221))).toBeNull();
  });

  it("a seller is a GUID; a SteamID is nobody", () => {
    const id = "0F8FAD5B-D9CB-469F-A165-70867728950E";
    expect(parseSellerId(id)).toBe(id.toLowerCase());
    for (const bad of ["76561198000000000", "..", `${id}/x`, ""]) {
      expect(parseSellerId(bad), bad).toBeNull();
    }
  });

  it("an unknown order or page is the default", () => {
    expect(parseOffersQuery({ sort: "wear", page: "2" })).toEqual({ sort: "wear", page: 2 });
    expect(parseOffersQuery({ sort: "x", page: "-2" })).toEqual({ sort: "price", page: 1 });
    expect(parseListingsPage({ page: ["4", "5"] })).toBe(4);
  });
});

/** Ölçüt 3: arka uç fazladan alan yollasa bile sayfaya (ve HTML'e) geçmez. */
describe("answers are copied field by field (T209, ⚠ GÜVENLİK)", () => {
  const EXTRA = {
    steamId: "LEAK",
    steamId64: "LEAK",
    avatarUrl: "LEAK",
    assetId: "LEAK",
    profileUrl: "LEAK",
  };
  const seller = {
    sellerId: "s",
    displayName: "Ada",
    initial: "A",
    reputationScore: 4.8,
    completedSaleCount: 3,
    averageApprovalSeconds: 60,
    deliveryRate: 0.9,
    ...EXTRA,
  };
  const look = { itemSlug: "ak", name: "AK", exterior: null, imageUrl: null, ...EXTRA };
  const offer = {
    listingId: "l",
    price: "1.00",
    seller,
    wear: 0.1,
    paintSeed: 7,
    phase: null,
    stickers: [{ name: "Crown", ...EXTRA }],
    sellableNetworks: ["TRON"],
    isCheapest: true,
    isOwn: false,
    ...EXTRA,
  };
  const listOf = (item: object) => ({
    items: [item],
    totalCount: 1,
    page: 1,
    pageSize: 20,
    ...EXTRA,
  });
  const productPage = {
    product: { ...look, category: "RIFLE", weapon: "AK-47", sellerCount: 1 },
    cheapestOffer: {
      ...offer,
      commissionAmount: "0.02",
      network: "TRON",
      networkFeeAmount: "0.00",
      totalAmount: "1.02",
    },
    offers: listOf(offer),
    ...EXTRA,
  };
  const sellerPage = {
    seller,
    memberSince: "2026-03",
    labels: ["STEAM_SIGN_IN"],
    isOwn: false,
    listings: listOf({ ...look, listingId: "l", price: "1.00", wear: 0.1 }),
    ...EXTRA,
  };
  const productList = {
    ...listOf({ ...look, lowestPrice: "1.00", sellerCount: 1 }),
    exteriorCounts: {},
  };

  it.each([
    ["MK2", asProductList, productList],
    ["MK3", asProductPage, productPage],
    ["MK4", asSellerPage, sellerPage],
  ] as [string, (data: unknown) => unknown, object][])(
    "%s drops every extra field",
    (_, read, data) => {
      const answer = read(data);
      expect(answer).not.toBeNull();
      expect(JSON.stringify(answer)).not.toMatch(/LEAK|steam(Id|ID)|assetId|avatar/);
    },
  );

  it("an answer a screen cannot be drawn from is no answer", () => {
    expect(asProductPage({ ...productPage, offers: null })).toBeNull();
    expect(asProductPage({ ...productPage, product: { ...look } })).toBeNull();
    expect(asSellerPage({ ...sellerPage, memberSince: "2026-03-14" })).toBeNull();
    expect(asSellerPage(null)).toBeNull();
    expect(asProductPage({ ...productPage, cheapestOffer: null })).toMatchObject({
      cheapestOffer: null,
    });
  });
});
