import { describe, it, expect } from "vitest";
import { formatPercent, parseAccountAge } from "./helpers";

describe("parseAccountAge (T172i Düşük 10)", () => {
  it.each([
    ["3 gün", { count: 3, unit: "day" }],
    ["6 ay", { count: 6, unit: "month" }],
    ["2 yıl", { count: 2, unit: "year" }],
    ["0 gün", { count: 0, unit: "day" }],
  ])("parses the backend Turkish pattern %s", (raw, expected) => {
    expect(parseAccountAge(raw)).toEqual(expected);
  });

  it("returns null for anything else so the raw text is shown", () => {
    expect(parseAccountAge("2 months")).toBeNull();
    expect(parseAccountAge("")).toBeNull();
  });
});

describe("profile formatPercent (T172i Orta 8)", () => {
  it("turns the backend 0–1 fraction into a percentage", () => {
    expect(formatPercent(0.42, "en")).toContain("42");
    expect(formatPercent(0.42, "en")).not.toMatch(/^0\.4/);
    expect(formatPercent(1, "en")).toContain("100");
  });

  it("renders an em dash when the backend sends null", () => {
    expect(formatPercent(null, "en")).toBe("—");
  });
});
