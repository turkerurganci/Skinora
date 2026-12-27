import { describe, expect, it } from "vitest";
import {
  DEFAULT_PERIOD,
  lastDays,
  parsePeriod,
  periodParams,
  resolvePeriod,
  toLocalDay,
  validateCustomRange,
} from "./period";
import { isBeforeRecording, notificationErrorKind } from "./catalog";
import { isGuid, isSteamId } from "./filters";

const NOW = new Date("2026-12-28T09:30:00Z");
const parse = (qs: string) => parsePeriod(new URLSearchParams(qs));

describe("T172s — period", () => {
  it("24 hours is rolling; day presets start at local midnight and include today", () => {
    const day = resolvePeriod({ preset: "24h" }, NOW);
    expect(day.from).toBe("2026-12-27T09:30:00.000Z");
    expect(day.to).toBe(NOW.toISOString());
    for (const [preset, days] of [
      ["7d", 7],
      ["30d", 30],
      ["90d", 90],
    ] as const) {
      const from = new Date(resolvePeriod({ preset }, NOW).from);
      expect([from.getHours(), from.getMinutes(), from.getSeconds()]).toEqual([0, 0, 0]);
      const midnight = new Date(NOW.getFullYear(), NOW.getMonth(), NOW.getDate());
      expect(Math.round((midnight.getTime() - from.getTime()) / 86_400_000)).toBe(days - 1);
    }
  });

  it("sends the minutes the viewer is ahead of UTC", () => {
    const fake = new Date(NOW);
    fake.getTimezoneOffset = () => -180;
    expect(resolvePeriod({ preset: "24h" }, fake).tzOffset).toBe(180);
    fake.getTimezoneOffset = () => 300;
    expect(resolvePeriod({ preset: "24h" }, fake).tzOffset).toBe(-300);
  });

  it("a custom range covers its last day to the end", () => {
    const range = resolvePeriod({ preset: "custom", from: "2026-12-01", to: "2026-12-03" }, NOW);
    expect(toLocalDay(new Date(range.from))).toBe("2026-12-01");
    expect(toLocalDay(new Date(range.to))).toBe("2026-12-03");
    expect(new Date(range.to).getHours()).toBe(23);
  });

  it("rejects missing, reversed, impossible and too long ranges", () => {
    expect(validateCustomRange("2026-12-01", "2026-12-01")).toBeNull();
    expect(validateCustomRange("", "2026-12-01")).toBe("missing");
    expect(validateCustomRange("2026-02-31", "2026-03-05")).toBe("missing");
    expect(validateCustomRange("2026-12-02", "2026-12-01")).toBe("order");
    expect(validateCustomRange("2026-01-01", "2026-12-31")).toBeNull();
    expect(validateCustomRange("2025-12-31", "2026-12-31")).toBe("tooLong");
  });

  it("reads and writes the address; nonsense falls back to the default", () => {
    expect(parse("")).toEqual(DEFAULT_PERIOD);
    expect(parse("period=30d")).toEqual({ preset: "30d" });
    expect(parse("period=5y")).toEqual(DEFAULT_PERIOD);
    expect(parse("period=custom&from=2026-12-05&to=2026-12-01")).toEqual(DEFAULT_PERIOD);
    const custom = parse("period=custom&from=2026-12-01&to=2026-12-05");
    expect(periodParams(custom)).toEqual({
      period: "custom",
      from: "2026-12-01",
      to: "2026-12-05",
    });
    expect(periodParams({ preset: "7d" })).toEqual({
      period: "7d",
      from: undefined,
      to: undefined,
    });
  });

  it("lastDays counts today and fits the API limit", () => {
    const year = lastDays(365, NOW);
    expect(year.to).toBe(toLocalDay(NOW));
    expect(validateCustomRange(year.from, year.to)).toBeNull();
  });
});

describe("T172s — small rules", () => {
  it("knows which buckets are older than the recording", () => {
    expect(isBeforeRecording("2026-12-26T23:00:00Z")).toBe(true);
    expect(isBeforeRecording("2026-12-27T01:00:00Z")).toBe(false);
  });

  it("sorts provider errors into kinds", () => {
    expect(notificationErrorKind("HTTP 403: Forbidden: bot was blocked")).toBe("refused");
    expect(notificationErrorKind("404 chat not found")).toBe("notFound");
    expect(notificationErrorKind("429 Too Many Requests")).toBe("rateLimited");
    expect(notificationErrorKind("The operation timed out")).toBe("timeout");
    expect(notificationErrorKind("503 Service Unavailable")).toBe("unavailable");
    expect(notificationErrorKind(null)).toBe("other");
  });

  it("accepts only whole ids", () => {
    expect(isSteamId("76561198000000001")).toBe(true);
    expect(isSteamId("7656119800000000")).toBe(false);
    expect(isGuid("0b7c1c2e-6f0a-4a57-9a55-1d2f3a4b5c6d")).toBe(true);
    expect(isGuid("0b7c1c2e")).toBe(false);
  });
});
