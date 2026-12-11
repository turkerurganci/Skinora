import { describe, it, expect } from "vitest";
import { formatPercent } from "./helpers";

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
