import { describe, expect, it } from "vitest";
import { ApiError } from "./client";
import { shouldRetryQuery } from "./queryRetry";

const apiError = (status: number) =>
  new ApiError({ code: "X", message: "x", details: null }, "trace", status);

describe("shouldRetryQuery (T172i, tur Düşük 14)", () => {
  it("does not retry a 404 / 403 / 400 — the answer will not change", () => {
    expect(shouldRetryQuery(0, apiError(404))).toBe(false);
    expect(shouldRetryQuery(0, apiError(403))).toBe(false);
    expect(shouldRetryQuery(0, apiError(400))).toBe(false);
  });

  it("retries once on 5xx, 408, 429 and network errors", () => {
    expect(shouldRetryQuery(0, apiError(500))).toBe(true);
    expect(shouldRetryQuery(0, apiError(408))).toBe(true);
    expect(shouldRetryQuery(0, apiError(429))).toBe(true);
    expect(shouldRetryQuery(0, new TypeError("Failed to fetch"))).toBe(true);
    expect(shouldRetryQuery(1, apiError(500))).toBe(false);
  });
});
