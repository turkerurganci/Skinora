import { describe, it, expect } from "vitest";
import { checkTradeUrl, steamId32Of } from "./tradeUrl";

const OWN64 = "76561198000000061";
const OWN32 = "39734333";

describe("steamId32Of", () => {
  it("converts a SteamID64 to the trade-url partner number", () => {
    expect(steamId32Of(OWN64)).toBe(OWN32);
  });
  it("rejects anything that is not a 17-digit id", () => {
    expect(steamId32Of("123")).toBeNull();
  });
});

describe("checkTradeUrl (T172i Orta 24)", () => {
  const good = `https://steamcommunity.com/tradeoffer/new/?partner=${OWN32}&token=AbC-12_x`;

  it("accepts the buyer's own link", () => {
    expect(checkTradeUrl(good, OWN64)).toBeNull();
  });
  it("flags an empty field", () => {
    expect(checkTradeUrl("   ", OWN64)).toBe("EMPTY");
  });
  it.each([
    "partner=1&token=abc",
    "https://example.com/tradeoffer/new/?partner=1&token=abc",
    "https://steamcommunity.com/id/someone",
    "https://steamcommunity.com/tradeoffer/new/?partner=abc&token=abc",
    "https://steamcommunity.com/tradeoffer/new/?partner=1",
  ])("flags a malformed link %s", (url) => {
    expect(checkTradeUrl(url, OWN64)).toBe("FORMAT");
  });
  it("flags someone else's link (the obvious fake partner=1)", () => {
    expect(
      checkTradeUrl("https://steamcommunity.com/tradeoffer/new/?partner=1&token=abc", OWN64),
    ).toBe("NOT_OWN");
  });
  it("skips the ownership check when the own id is unknown", () => {
    expect(
      checkTradeUrl("https://steamcommunity.com/tradeoffer/new/?partner=1&token=abc", null),
    ).toBeNull();
  });
});
