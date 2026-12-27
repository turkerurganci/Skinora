import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { ACCESS_TOKEN_STORAGE_KEY, useAuthStore } from "@/lib/stores/auth-store";
import { startTracker, trackPage } from "@/lib/telemetry/tracker";
import { isExpired, userIdOf } from "./accessToken";
import {
  MAX_ATTEMPTS_PER_TOKEN,
  RENEWAL_DELAY_MS,
  RETRY_AFTER_MS,
  startTokenRenewal,
} from "./tokenRenewal";

/** T172s — the real API client; only the network and the clock are stand-ins. */
const MINUTE = 60_000;
const LIFETIME = 15 * MINUTE;

let visibility: DocumentVisibilityState = "visible";
let refresh: () => Promise<Response>;
const fetchMock = vi.fn();
const stops: (() => void)[] = [];

const tokenFor = (sub: string, expiresAt: number) =>
  `h.${btoa(JSON.stringify({ sub, exp: Math.floor(expiresAt / 1000) }))}.s`;
const stored = () => localStorage.getItem(ACCESS_TOKEN_STORAGE_KEY);
const callsTo = (path: string) =>
  (fetchMock.mock.calls as [string, RequestInit][]).filter(([url]) => url.endsWith(path));
const renewals = () => callsTo("/auth/refresh").length;
const pass = (ms: number) => vi.advanceTimersByTimeAsync(ms);
const touch = () => document.body.dispatchEvent(new Event("pointerdown", { bubbles: true }));

function setVisibility(next: DocumentVisibilityState) {
  visibility = next;
  document.dispatchEvent(new Event("visibilitychange"));
}

const ok = (accessToken: string) =>
  new Response(JSON.stringify({ success: true, data: { accessToken, expiresIn: 900 } }));

beforeEach(() => {
  vi.useFakeTimers();
  vi.setSystemTime(new Date("2026-12-27T10:00:00Z"));
  localStorage.clear();
  sessionStorage.clear();
  visibility = "visible";
  Object.defineProperty(document, "visibilityState", {
    configurable: true,
    get: () => visibility,
  });
  refresh = () => Promise.resolve(ok(tokenFor("user-1", Date.now() + LIFETIME)));
  fetchMock
    .mockReset()
    .mockImplementation((url: string) =>
      url.endsWith("/auth/refresh")
        ? refresh()
        : Promise.resolve(new Response(null, { status: 204 })),
    );
  vi.stubGlobal("fetch", fetchMock);
  useAuthStore.getState().setAccessToken(tokenFor("user-1", Date.now() + LIFETIME));
  stops.push(startTokenRenewal());
});

afterEach(() => {
  for (const stop of stops.splice(0)) stop();
  useAuthStore.getState().logout();
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

describe("coming back to a tab that was left open", () => {
  it.each([31, 60, 180])("the visit after %i minutes away carries the name", async (minutes) => {
    stops.push(startTracker());
    trackPage("/tr/dashboard", "tr");
    await pass(10_000);
    setVisibility("hidden");
    await pass(minutes * MINUTE);
    fetchMock.mockClear();

    setVisibility("visible");
    await pass(10_000);

    expect(renewals()).toBe(1);
    const sent = callsTo("/telemetry/events");
    expect(sent.length).toBeGreaterThan(0);
    for (const [, init] of sent) {
      expect((init.headers as Record<string, string>).Authorization).toBe(`Bearer ${stored()}`);
    }
    expect(isExpired(stored(), Date.now())).toBe(false);
    expect(useAuthStore.getState().accessToken).toBe(stored());
  });

  it("a touch does the same when the tab never left the screen", async () => {
    await pass(40 * MINUTE);
    expect(renewals()).toBe(0);
    touch();
    await pass(RENEWAL_DELAY_MS);
    expect(renewals()).toBe(1);
  });
});

describe("it asks no more than needed", () => {
  it("not while the token is valid, absent or unreadable", async () => {
    touch();
    await pass(MINUTE);
    useAuthStore.getState().logout();
    touch();
    await pass(MINUTE);
    localStorage.setItem(ACCESS_TOKEN_STORAGE_KEY, "not-a-token");
    touch();
    await pass(MINUTE);
    expect(renewals()).toBe(0);
  });

  it("not for a tab in the background, nor for a page left within the delay", async () => {
    await pass(40 * MINUTE);
    setVisibility("hidden");
    touch();
    await pass(MINUTE);
    setVisibility("visible");
    stops.splice(0).forEach((stop) => stop());
    await pass(MINUTE);
    expect(renewals()).toBe(0);
  });

  it("not when another tab renewed it during the delay", async () => {
    await pass(40 * MINUTE);
    touch();
    localStorage.setItem(ACCESS_TOKEN_STORAGE_KEY, tokenFor("user-1", Date.now() + LIFETIME));
    await pass(MINUTE);
    expect(renewals()).toBe(0);
  });

  it("gives up on a refused session and changes nothing on the screen", async () => {
    refresh = () => Promise.resolve(new Response("{}", { status: 401 }));
    await pass(40 * MINUTE);
    const before = stored();
    for (let i = 0; i < 100; i++) {
      touch();
      await pass(5_000);
    }
    expect(renewals()).toBe(MAX_ATTEMPTS_PER_TOKEN);
    expect(stored()).toBe(before);
  });

  it("tries again when the network was not up yet", async () => {
    const working = refresh;
    refresh = () => Promise.reject(new TypeError("offline"));
    await pass(40 * MINUTE);
    touch();
    await pass(RENEWAL_DELAY_MS + RETRY_AFTER_MS);
    refresh = working;
    touch();
    await pass(RENEWAL_DELAY_MS);
    expect(renewals()).toBe(2);
    expect(isExpired(stored(), Date.now())).toBe(false);
  });

  it("stops when this device's clock runs ahead", async () => {
    refresh = () => Promise.resolve(ok(tokenFor("user-1", Date.now() - MINUTE)));
    await pass(40 * MINUTE);
    for (let i = 0; i < 20; i++) {
      touch();
      await pass(MINUTE);
    }
    expect(renewals()).toBe(1);
  });
});

describe("reading the token", () => {
  it("expiry and account; an unreadable token says nothing", () => {
    const token = tokenFor("user-1", 1_000_000);
    expect(isExpired(token, 999_999)).toBe(false);
    expect(isExpired(token, 1_000_000)).toBe(true);
    expect(userIdOf(token)).toBe("user-1");
    for (const bad of [null, "", "x", "a.b.c", `h.${btoa("null")}.s`]) {
      expect(isExpired(bad, Infinity)).toBe(false);
      expect(userIdOf(bad)).toBeNull();
    }
  });
});
