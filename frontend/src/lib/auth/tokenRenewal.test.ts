import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { ACCESS_TOKEN_STORAGE_KEY, useAuthStore } from "@/lib/stores/auth-store";
import { startTracker, trackPage } from "@/lib/telemetry/tracker";
import { REFRESH_LOCK_NAME, REFRESH_SETTLE_MS, refreshAccessToken } from "@/lib/api/client";
import { isExpired, userIdOf } from "./accessToken";
import { signOut } from "./signOut";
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

  it("waits between two attempts", async () => {
    refresh = () => Promise.resolve(new Response("{}", { status: 401 }));
    await pass(40 * MINUTE);
    for (let i = 0; i < 9; i++) {
      touch();
      await pass(2_000);
    }
    expect(renewals()).toBe(1);
  });

  it("offline does not use up the attempts; it goes as soon as the network is back", async () => {
    const online = vi.spyOn(navigator, "onLine", "get").mockReturnValue(false);
    await pass(40 * MINUTE);
    for (let i = 0; i < 5; i++) {
      touch();
      await pass(MINUTE);
    }
    expect(renewals()).toBe(0);
    online.mockReturnValue(true);
    window.dispatchEvent(new Event("online"));
    await pass(RENEWAL_DELAY_MS);
    online.mockRestore();
    expect(renewals()).toBe(1);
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

/** Exclusive, first come first served — what the browser's Web Locks do. */
function stubWebLocks() {
  let tail: Promise<unknown> = Promise.resolve();
  const request = (_name: string, run: () => Promise<unknown>) => {
    const result = tail.then(run);
    tail = result.catch(() => undefined);
    return result;
  };
  Object.defineProperty(navigator, "locks", { configurable: true, value: { request } });
}

describe.each(["with Web Locks", "without Web Locks"])("leaving during a renewal, %s", (mode) => {
  let answerRefresh: (response: Response) => void;

  beforeEach(async () => {
    if (mode === "with Web Locks") stubWebLocks();
    refresh = () => new Promise((resolve) => (answerRefresh = resolve));
    await pass(40 * MINUTE);
  });

  afterEach(() => {
    Reflect.deleteProperty(navigator, "locks");
  });

  const fresh = () => ok(tokenFor("user-1", Date.now() + LIFETIME));

  it("closing the tab does not cut the request off", async () => {
    touch();
    await pass(RENEWAL_DELAY_MS);
    expect(callsTo("/auth/refresh")[0][1]).toMatchObject({ keepalive: true, method: "POST" });
  });

  it("signing out waits for it, then revokes the session it produced", async () => {
    touch();
    await pass(RENEWAL_DELAY_MS);
    const done = signOut();
    await pass(1_000);
    expect(callsTo("/auth/logout")).toHaveLength(0);

    const renewed = fresh();
    const token = ((await renewed.clone().json()) as { data: { accessToken: string } }).data
      .accessToken;
    answerRefresh(renewed);
    await pass(1_000);
    await done;

    const [[, init]] = callsTo("/auth/logout");
    expect((init.headers as Record<string, string>).Authorization).toBe(`Bearer ${token}`);
    expect(stored()).toBeNull();
    expect(useAuthStore.getState().isAuthenticated).toBe(false);
  });

  it.runIf(mode === "with Web Locks")("signing out waits for another tab's too", async () => {
    let otherTabDone: () => void = () => undefined;
    void navigator.locks.request(
      REFRESH_LOCK_NAME,
      () => new Promise<void>((resolve) => (otherTabDone = resolve)),
    );
    const done = signOut();
    await pass(1_000);
    expect(callsTo("/auth/logout")).toHaveLength(0);
    otherTabDone();
    await pass(1_000);
    await done;
    expect(callsTo("/auth/logout")).toHaveLength(1);
  });

  it("no renewal starts while signing out", async () => {
    let answerLogout: (response: Response) => void = () => undefined;
    fetchMock.mockImplementation((url: string) =>
      url.endsWith("/auth/logout")
        ? new Promise((resolve) => (answerLogout = resolve))
        : Promise.resolve(fresh()),
    );
    touch();
    const done = signOut();
    await pass(10_000);
    touch();
    await pass(10_000);
    expect(renewals()).toBe(0);
    answerLogout(new Response(JSON.stringify({ success: true, data: null })));
    await done;
    expect(stored()).toBeNull();
  });

  it("an answer that never comes does not keep anyone signed in, and a late one changes nothing", async () => {
    touch();
    await pass(RENEWAL_DELAY_MS);
    const done = signOut();
    await pass(REFRESH_SETTLE_MS);
    await done;
    expect(stored()).toBeNull();

    answerRefresh(fresh());
    await pass(1_000);
    expect(stored()).toBeNull();
    expect(useAuthStore.getState().isAuthenticated).toBe(false);
  });

  it("a late answer does not replace the account that signed in meanwhile", async () => {
    touch();
    await pass(RENEWAL_DELAY_MS);
    const other = tokenFor("user-2", Date.now() + LIFETIME);
    // The API client may be waiting for the same rotation; it goes on with the
    // account that is signed in now instead of ending the session.
    const waiting = refreshAccessToken();
    useAuthStore.getState().setAccessToken(other);
    answerRefresh(fresh());
    await pass(1_000);
    expect(await waiting).toBe(other);
    expect(stored()).toBe(other);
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
