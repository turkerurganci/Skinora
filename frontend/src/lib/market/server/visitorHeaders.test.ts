import { describe, expect, it } from "vitest";
import { visitorHeaders } from "./visitorHeaders";

const incoming = (values: Record<string, string>) => new Headers(values);

/** T208 kriter 2a — ziyaretçi, sunucuya kim olduğunu kendisi söyleyemez. */
describe("visitorHeaders", () => {
  it("passes on the address and the country nginx wrote", () => {
    const own = incoming({ "x-real-ip": "203.0.113.7", "x-country-code": "de" });
    expect(visitorHeaders(own, true)).toEqual({
      "X-Forwarded-For": "203.0.113.7",
      "X-Country-Code": "DE",
    });
    expect(visitorHeaders(incoming({ "x-real-ip": "2001:db8::1" }), true)).toEqual({
      "X-Forwarded-For": "2001:db8::1",
    });
  });

  it("ignores every other header a browser can send", () => {
    const forged = incoming({
      "x-forwarded-for": "198.51.100.1",
      forwarded: "for=198.51.100.1",
      "cf-connecting-ip": "198.51.100.1",
      "true-client-ip": "198.51.100.1",
      "cf-ipcountry": "US",
      authorization: "Bearer x",
      cookie: "a=b",
    });
    expect(visitorHeaders(forged, true)).toEqual({});
  });

  it("drops values that are not one address or one country", () => {
    for (const address of ["203.0.113.7, 198.51.100.1", "unknown", "203.0.113.7:80", ""]) {
      expect(visitorHeaders(incoming({ "x-real-ip": address }), true)).toEqual({});
    }
    for (const country of ["", "D", "DEU", "D E", "--"]) {
      expect(visitorHeaders(incoming({ "x-country-code": country }), true)).toEqual({});
    }
    expect(visitorHeaders(incoming({ "x-country-code": "T1" }), true)).toEqual({
      "X-Country-Code": "T1",
    });
  });

  it("passes nothing on where nginx is not the only way in", () => {
    const own = incoming({ "x-real-ip": "203.0.113.7", "x-country-code": "DE" });
    expect(visitorHeaders(own, false)).toEqual({});
  });
});
