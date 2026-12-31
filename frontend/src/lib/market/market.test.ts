import { describe, expect, it } from "vitest";
import en from "@/i18n/messages/en.json";
import tr from "@/i18n/messages/tr.json";
import { type ItemExterior, MARKET_CATEGORIES, normalizeSearch, signInHref } from "./catalog";
import { formatMarketAmount, formatMarketPrice, formatWear } from "./format";
import { EMPTY_HOME_QUERY, parseMarketHomeQuery } from "./homeQuery";

describe("marketplace numbers (04 §11.9)", () => {
  it("puts commas between thousands and keeps the decimals as they came", () => {
    expect(formatMarketPrice("1240.00")).toBe("1,240.00 USDT");
    expect(formatMarketAmount("999.99")).toBe("999.99");
    expect(formatMarketAmount("1234567.5")).toBe("1,234,567.5");
    expect(formatMarketAmount("90071992547409931.123456")).toBe("90,071,992,547,409,931.123456");
    expect(formatMarketAmount("n/a")).toBe("n/a");
  });

  it("cuts the wear at four digits instead of rounding it into another class", () => {
    expect(formatWear(0.06999)).toBe("0.0699");
    expect(formatWear(0.15)).toBe("0.1500");
    expect(formatWear(0.0000001)).toBe("0.0000");
    expect(formatWear(1)).toBe("1.0000");
  });
});

describe("marketplace addresses", () => {
  it("takes only a real search and a known category", () => {
    expect(parseMarketHomeQuery({ q: "  ak-47 ", category: "RIFLE" })).toEqual({
      ...EMPTY_HOME_QUERY,
      q: "ak-47",
      category: "RIFLE",
    });
    // T209: a value that is not understood is a problem, not a wider list.
    expect(parseMarketHomeQuery({ q: "a", category: "rifle" })).toMatchObject({
      category: null,
      problems: { search: true, filter: true },
    });
    expect(parseMarketHomeQuery({ q: ["xy", "z"], category: undefined }).q).toBe("xy");
    expect(normalizeSearch("x".repeat(101))).toBeNull();
  });

  it("brings the visitor back after signing in", () => {
    expect(signInHref("tr", "/market/sell")).toBe("/tr/auth/login?returnUrl=%2Ftr%2Fmarket%2Fsell");
  });
});

const NAMESPACES = [
  "marketCommon",
  "marketHome",
  "marketProduct",
  "marketSeller",
  "marketSell",
  "marketCheckout",
  "marketOrder",
  "marketSelling",
  "marketOrders",
  "adminMarket",
] as const;

function texts(value: unknown): string[] {
  return typeof value === "string" ? [value] : Object.values(value as object).flatMap(texts);
}

describe("marketplace messages (04 §7.8)", () => {
  it("has a namespace for every screen", () => {
    for (const name of NAMESPACES) expect(texts(tr[name]).length, name).toBeGreaterThan(0);
    for (const category of MARKET_CATEGORIES) expect(tr.marketCommon.nav[category]).toBeTruthy();
    const exteriors: Record<ItemExterior, string> = tr.marketCommon.exterior;
    expect(Object.keys(exteriors)).toHaveLength(5);
  });

  it('says "sen" and "eşya", never "siz" or "item"', () => {
    const all = NAMESPACES.flatMap((name) => texts(tr[name])).join("\n");
    expect(all).not.toMatch(/(^|[^\p{L}])(siz|sizin|size|sizi|sizden)([^\p{L}]|$)/iu);
    expect(all).not.toMatch(/\p{L}(ınız|iniz|unuz|ünüz|ırsınız|irsiniz)([^\p{L}]|$)/iu);
    expect(all).not.toMatch(/(^|[^\p{L}])item/iu);
    expect(texts(en.marketHome).join(" ")).toContain("CS2");
  });
});
