import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { ACCESS_TOKEN_STORAGE_KEY } from "@/lib/stores/auth-store";
import {
  endVisitOnSignOut,
  externalReferrerHost,
  safeDetail,
  startTracker,
  trackAction,
  trackError,
  trackPage,
} from "./tracker";
import { TAB_ID_KEY, TABS_KEY, VISIT_KEY, VisitSession, safeStore } from "./visitSession";

/**
 * T172s additions 1 and 2 — one browser, several tabs, a fake clock. A "tab"
 * that is not under test is a bare VisitSession on the same localStorage.
 */
const SECOND = 1000;
const MINUTE = 60 * SECOND;
const TX = "0b7c1c2e-6f0a-4a57-9a55-1d2f3a4b5c6d";
const TX_PAGE = `/tr/transactions/${TX}`;

interface Sent {
  visitId: string;
  locale: string;
  referrerHost: string | null;
  events: {
    kind: string;
    routeKey: string;
    transactionId: string | null;
    actionKey: string | null;
    detail: string | null;
    ageMs: number;
  }[];
}

let stop: () => void = () => undefined;
let visibility: DocumentVisibilityState = "visible";
const fetchMock = vi.fn();

const requests = () => fetchMock.mock.calls as [string, RequestInit][];
const sent = (): Sent[] => requests().map(([, init]) => JSON.parse(String(init.body)) as Sent);
const events = () => sent().flatMap((b) => b.events.map((e) => ({ ...e, visitId: b.visitId })));
const kinds = (kind: string) => events().filter((e) => e.kind === kind);
const visitIds = () => [...new Set(events().map((e) => e.visitId))];
const pass = (ms: number) => vi.advanceTimersByTime(ms);

function setVisibility(next: DocumentVisibilityState) {
  visibility = next;
  document.dispatchEvent(new Event("visibilitychange"));
}

function touch() {
  document.body.dispatchEvent(new Event("pointerdown", { bubbles: true }));
}

function openPage(path = "/tr/dashboard") {
  visibility = "visible";
  stop = startTracker();
  trackPage(path, "tr");
}

/** The page instance goes away for good (close, reload, other site). */
function closePage() {
  window.dispatchEvent(new Event("pagehide"));
  stop();
}

function otherTab() {
  const map = new Map<string, string>();
  const tab = {
    getItem: (k: string) => map.get(k) ?? null,
    setItem: (k: string, v: string) => void map.set(k, v),
    removeItem: (k: string) => void map.delete(k),
  };
  let n = 0;
  return new VisitSession(
    window.localStorage,
    tab,
    () => Date.now(),
    () => `other-${++n}`,
  );
}

function token(sub: string) {
  return `h.${btoa(JSON.stringify({ sub }))}.s`;
}

beforeEach(() => {
  vi.useFakeTimers();
  vi.setSystemTime(new Date("2026-12-27T10:00:00Z"));
  localStorage.clear();
  sessionStorage.clear();
  document.body.innerHTML = "";
  fetchMock.mockReset().mockResolvedValue(new Response(null, { status: 202 }));
  vi.stubGlobal("fetch", fetchMock);
  Object.defineProperty(document, "visibilityState", {
    configurable: true,
    get: () => visibility,
  });
});

afterEach(() => {
  stop();
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

describe("the same visit goes on", () => {
  it("after a reload", () => {
    openPage();
    pass(MINUTE);
    closePage();
    pass(2 * SECOND);
    openPage();
    pass(6 * SECOND);
    expect(visitIds()).toHaveLength(1);
    expect(kinds("PAGE_VIEW")).toHaveLength(2);
  });

  it("in a second tab, and when one of two tabs closes — no ending is written", () => {
    openPage();
    const id = JSON.parse(localStorage.getItem(VISIT_KEY)!).id as string;
    const second = otherTab();
    expect(second.ensure(null)).toMatchObject({ id, isNew: false });
    closePage();
    expect(kinds("LEFT")).toHaveLength(0);
    pass(3 * MINUTE);
    second.keepAlive(false);
    expect(second.ensure(null).id).toBe(id);
  });

  it("when the visible tab closes and only a background tab stays: off the screen, not lost", () => {
    openPage();
    const second = otherTab();
    second.ensure(null);
    second.setHidden(true);
    closePage();
    expect(kinds("LEFT")).toHaveLength(0);
    expect(kinds("HIDDEN")).toHaveLength(1);
  });

  it("when a duplicated tab closes: two tabs never share one tab id", () => {
    openPage();
    const id = JSON.parse(localStorage.getItem(VISIT_KEY)!).id as string;
    const copied = new Map([[TAB_ID_KEY, sessionStorage.getItem(TAB_ID_KEY)!]]);
    const copy = new VisitSession(
      localStorage,
      {
        getItem: (k) => copied.get(k) ?? null,
        setItem: (k, v) => void copied.set(k, v),
        removeItem: (k) => void copied.delete(k),
      },
      () => Date.now(),
      () => "duplicate",
    );
    expect(copy.ensure(null).id).toBe(id);
    expect(copy.leave()).toBeNull();
  });

  it("through ten minutes on Steam", () => {
    openPage("/tr/auth/login");
    trackAction("SIGN_IN_STEAM");
    pass(SECOND);
    closePage();
    expect(kinds("LEFT")).toEqual([expect.objectContaining({ detail: "STEAM" })]);
    pass(10 * MINUTE);
    openPage("/tr/auth/callback");
    pass(6 * SECOND);
    expect(visitIds()).toHaveLength(1);
  });

  it("while the payment page is watched for 40 minutes without a touch", () => {
    openPage(TX_PAGE);
    pass(40 * MINUTE);
    touch();
    pass(6 * SECOND);
    expect(visitIds()).toHaveLength(1);
    expect(kinds("LEFT")).toHaveLength(0);
  });

  it("when the back button restores the page from the browser cache", () => {
    openPage();
    window.dispatchEvent(new Event("pagehide"));
    pass(30 * SECOND);
    const back = new Event("pageshow");
    Object.defineProperty(back, "persisted", { value: true });
    window.dispatchEvent(back);
    pass(6 * SECOND);
    expect(visitIds()).toHaveLength(1);
    expect(kinds("VISIBLE")).toHaveLength(1);
  });
});

describe("a new visit starts", () => {
  it("three minutes after the last tab closed", () => {
    openPage();
    closePage();
    expect(kinds("LEFT")).toEqual([expect.objectContaining({ detail: "CLOSED" })]);
    pass(3 * MINUTE);
    openPage();
    pass(6 * SECOND);
    expect(visitIds()).toHaveLength(2);
  });

  it("sixteen minutes after leaving for Steam", () => {
    openPage("/tr/auth/login");
    trackAction("SIGN_IN_STEAM");
    closePage();
    pass(16 * MINUTE);
    openPage();
    pass(6 * SECOND);
    expect(visitIds()).toHaveLength(2);
  });

  it("after signing out, and the ending carries the reason", () => {
    openPage();
    endVisitOnSignOut();
    expect(kinds("LEFT")).toEqual([expect.objectContaining({ detail: "LOGGED_OUT" })]);
    trackPage("/tr", "tr");
    pass(6 * SECOND);
    expect(visitIds()).toHaveLength(2);
  });

  it("after 31 minutes in the background: IDLE, then 'came back to an open tab'", () => {
    openPage();
    setVisibility("hidden");
    pass(31 * MINUTE);
    expect(kinds("LEFT")).toEqual([expect.objectContaining({ detail: "IDLE" })]);
    setVisibility("visible");
    pass(6 * SECOND);
    expect(visitIds()).toHaveLength(2);
    const second = events().filter((e) => e.visitId === visitIds()[1]);
    expect(second.map((e) => e.kind).slice(0, 2)).toEqual(["RETURNED", "PAGE_VIEW"]);
  });

  it("after 31 untouched minutes on any page but the transaction", () => {
    openPage("/tr/dashboard");
    pass(31 * MINUTE);
    touch();
    pass(6 * SECOND);
    expect(visitIds()).toHaveLength(2);
  });

  it("when another account signs in, but not when a visitor signs in", () => {
    openPage();
    localStorage.setItem(ACCESS_TOKEN_STORAGE_KEY, token("user-1"));
    trackPage("/tr/settings", "tr");
    localStorage.setItem(ACCESS_TOKEN_STORAGE_KEY, token("user-2"));
    trackPage("/tr/profile", "tr");
    pass(6 * SECOND);
    const pagesOf = (id: string) =>
      kinds("PAGE_VIEW")
        .filter((e) => e.visitId === id)
        .map((e) => e.routeKey);
    expect(visitIds()).toHaveLength(2);
    expect(pagesOf(visitIds()[0])).toEqual(["/dashboard", "/settings"]);
    expect(pagesOf(visitIds()[1])).toEqual(["/profile"]);
  });

  it("when the signal was lost without a closing notice", () => {
    openPage();
    pass(6 * SECOND);
    stop(); // killed: no pagehide
    pass(5 * MINUTE);
    openPage();
    pass(6 * SECOND);
    expect(visitIds()).toHaveLength(2);
  });
});

describe("signs of life", () => {
  it("every 30 seconds on the screen, none in the background", () => {
    openPage();
    pass(2 * MINUTE + 6 * SECOND);
    expect(kinds("HEARTBEAT")).toHaveLength(4);
    setVisibility("hidden");
    fetchMock.mockClear();
    pass(10 * MINUTE);
    expect(kinds("HEARTBEAT")).toHaveLength(0);
  });

  it("writes leaving for another tab and coming back", () => {
    openPage();
    setVisibility("hidden");
    pass(MINUTE);
    setVisibility("visible");
    pass(6 * SECOND);
    expect(kinds("HIDDEN")).toHaveLength(1);
    expect(kinds("VISIBLE")).toHaveLength(1);
  });

  it("a page opened in a background tab is not on the screen until it is looked at", () => {
    visibility = "hidden";
    stop = startTracker();
    trackPage("/tr/dashboard", "tr");
    pass(6 * SECOND);
    expect(events().map((e) => e.kind)).toEqual(["PAGE_VIEW", "HIDDEN"]);
    setVisibility("visible");
    pass(6 * SECOND);
    expect(events().map((e) => e.kind)).toEqual(["PAGE_VIEW", "HIDDEN", "VISIBLE"]);
  });

  it("a link opened in the background while another tab is read does not hide the visit", () => {
    const reading = otherTab();
    reading.ensure(null);
    visibility = "hidden";
    stop = startTracker();
    trackPage("/tr/dashboard", "tr");
    pass(6 * SECOND);
    expect(events().map((e) => e.kind)).toEqual(["PAGE_VIEW"]);
  });

  it("an error in a tab nobody uses neither starts nor prolongs a visit", () => {
    openPage();
    setVisibility("hidden");
    pass(31 * MINUTE);
    fetchMock.mockClear();
    trackError("NETWORK_ERROR");
    pass(6 * SECOND);
    expect(events()).toEqual([]);
  });
});

describe("what is sent", () => {
  it("one batch every five seconds: template, transaction id, locale, age", () => {
    openPage(TX_PAGE);
    trackAction("PAYMENT_ADDRESS_COPY");
    expect(fetchMock).not.toHaveBeenCalled();
    pass(5 * SECOND);
    expect(fetchMock).toHaveBeenCalledTimes(1);
    expect(sent()[0]).toMatchObject({ locale: "tr", referrerHost: null });
    expect(sent()[0].events).toEqual([
      {
        kind: "PAGE_VIEW",
        routeKey: "/transactions/[id]",
        transactionId: TX,
        actionKey: null,
        detail: null,
        ageMs: 5000,
      },
      expect.objectContaining({
        kind: "ACTION",
        actionKey: "PAYMENT_ADDRESS_COPY",
        transactionId: TX,
      }),
    ]);
    const [url, init] = requests()[0];
    expect(url).toMatch(/\/telemetry\/events$/);
    expect(init).toMatchObject({ method: "POST", keepalive: true, credentials: "omit" });
  });

  it("splits more than 50 events into several requests", () => {
    openPage();
    for (let i = 0; i < 60; i++) trackAction("THEME_CHANGE", "DARK");
    pass(5 * SECOND);
    expect(sent().map((b) => b.events.length)).toEqual([50, 11]);
  });

  it("the same page is not counted twice, not even after a language switch", () => {
    openPage("/tr/dashboard");
    trackPage("/tr/dashboard", "tr");
    trackPage("/en/dashboard", "en");
    pass(5 * SECOND);
    expect(kinds("PAGE_VIEW")).toHaveLength(1);
    expect(sent()[0].locale).toBe("en");
  });

  it("nothing from the admin panel: no page, click, error or heartbeat", () => {
    openPage("/tr/admin/monitoring");
    document.body.innerHTML = '<button data-track="THEME_CHANGE">x</button>';
    document.querySelector("button")!.click();
    trackError("FORBIDDEN");
    touch();
    pass(5 * MINUTE);
    setVisibility("hidden");
    closePage();
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it("the same error once per page and half minute", () => {
    openPage();
    trackError("RATE_LIMIT_EXCEEDED");
    trackError("RATE_LIMIT_EXCEEDED");
    trackError("NOT_FOUND");
    pass(31 * SECOND);
    trackError("RATE_LIMIT_EXCEEDED");
    pass(6 * SECOND);
    expect(kinds("ERROR").map((e) => e.detail)).toEqual([
      "RATE_LIMIT_EXCEEDED",
      "NOT_FOUND",
      "RATE_LIMIT_EXCEEDED",
    ]);
  });

  it("a crash of the screen, but not a browser notice", () => {
    openPage();
    window.dispatchEvent(new ErrorEvent("error", { message: "ResizeObserver loop" }));
    window.dispatchEvent(new ErrorEvent("error", { error: new Error("0xSecret") }));
    pass(6 * SECOND);
    expect(kinds("ERROR").map((e) => e.detail)).toEqual(["UI_CRASH"]);
    expect(JSON.stringify(sent())).not.toContain("0xSecret");
  });
});

describe("clicks and choices", () => {
  it("a button counts on click (also through its icon), a select on change — each once", () => {
    openPage();
    document.body.innerHTML = `
      <button data-track="TX_CREATE_BACK"><i id="icon"></i></button>
      <select data-track="LANGUAGE_CHANGE"><option value="tr">tr</option><option value="es">es</option></select>
      <button data-track="MADE_UP">x</button>`;
    document.getElementById("icon")!.click();
    document.querySelectorAll("button")[1].click();
    const select = document.querySelector("select")!;
    select.click();
    select.value = "es";
    select.dispatchEvent(new Event("change", { bubbles: true }));
    pass(6 * SECOND);
    expect(kinds("ACTION").map((e) => [e.actionKey, e.detail])).toEqual([
      ["TX_CREATE_BACK", null],
      ["LANGUAGE_CHANGE", "ES"],
    ]);
  });

  it("a list with an empty data-track-detail is counted without what was chosen (T209)", () => {
    openPage();
    document.body.innerHTML = `
      <select data-track="MARKET_FILTER_CHANGE" data-track-detail=""><option value="Negev">Negev</option></select>`;
    document.querySelector("select")!.dispatchEvent(new Event("change", { bubbles: true }));
    pass(6 * SECOND);
    expect(kinds("ACTION").map((e) => [e.actionKey, e.detail])).toEqual([
      ["MARKET_FILTER_CHANGE", null],
    ]);
  });

  it("listening does not stop or change the click itself", () => {
    openPage();
    document.body.innerHTML = '<button data-track="TX_CANCEL_OPEN">x</button>';
    const button = document.querySelector("button")!;
    const onClick = vi.fn((e: Event) => e.defaultPrevented);
    button.addEventListener("click", onClick);
    button.click();
    expect(onClick).toHaveBeenCalledTimes(1);
    expect(onClick).toHaveReturnedWith(false);
  });
});

describe("what never leaves the browser", () => {
  const SECRETS = {
    wallet: "TXYZopYRdj2D9XRtbG411XZZ3kM5VkAeBf",
    evm: "0xAb5801a7D398351b8bE11C439e05C5B3259aeC9B",
    tradeUrl: "https://steamcommunity.com/tradeoffer/new/?partner=12345&token=AbCdEfGh",
    email: "someone@example.com",
    invite: "inv-9f8e7d6c5b4a",
    query: "secretQueryValue",
  };

  it("typed text, addresses, trade links, e-mails, invite tokens and queries", () => {
    openPage(`/tr/invite/${SECRETS.invite}`);
    document.body.innerHTML = `
      <form><input id="f" /><input id="c" type="checkbox" data-track="TX_CREATE_NETWORK_TOGGLE" value="${SECRETS.wallet}" />
      <button type="button" data-track="WALLET_ADDRESS_CONFIRM" data-track-detail="${SECRETS.wallet}">${SECRETS.wallet}</button></form>`;
    const field = document.getElementById("f") as HTMLInputElement;
    for (const value of Object.values(SECRETS)) {
      field.value = value;
      field.dispatchEvent(new KeyboardEvent("keydown", { key: "a", bubbles: true }));
      field.dispatchEvent(new Event("input", { bubbles: true }));
      field.dispatchEvent(new Event("change", { bubbles: true }));
      trackAction("EMAIL_SAVE", value);
      trackError(value);
      pass(6 * SECOND);
    }
    document.getElementById("c")!.click();
    document.querySelector("button")!.click();
    trackPage(`/tr/users/76561198000000001`, "tr");
    closePage();

    const wire = requests()
      .map(([url, init]) => `${url} ${String(init.body)}`)
      .join("\n")
      .toLowerCase();
    expect(kinds("ACTION").length).toBeGreaterThanOrEqual(8);
    for (const value of [...Object.values(SECRETS), "76561198000000001", "AbCdEfGh", "keydown"]) {
      expect(wire).not.toContain(value.toLowerCase());
    }
  });

  it("the detail accepts codes only", () => {
    expect(safeDetail("RATE_LIMIT_EXCEEDED")).toBe("RATE_LIMIT_EXCEEDED");
    for (const value of [SECRETS.evm, SECRETS.tradeUrl, SECRETS.email, "a b", "", null]) {
      expect(safeDetail(value)).toBeNull();
    }
  });

  it("an address in capitals must not pass for a code", () => {
    openPage();
    document.body.innerHTML = `<button data-track="WALLET_ADDRESS_CONFIRM" data-track-detail="${SECRETS.wallet}">x</button>`;
    document.querySelector("button")!.click();
    pass(6 * SECOND);
    expect(kinds("ACTION")[0].detail).toBeNull();
  });

  it("only the host of an external referrer", () => {
    expect(externalReferrerHost("https://www.google.com/search?q=skinora", "getskinora.com")).toBe(
      "www.google.com",
    );
    expect(externalReferrerHost("https://getskinora.com/tr", "getskinora.com")).toBeNull();
    expect(externalReferrerHost("android-app://com.app", "getskinora.com")).toBeNull();
    expect(externalReferrerHost("not a url", "getskinora.com")).toBeNull();
  });
});

describe("going on to the admin panel", () => {
  const ADMIN = "/tr/admin/monitoring";

  it("ends the visit on the page being left, and nothing in the panel is sent", () => {
    openPage(TX_PAGE);
    pass(10 * SECOND);
    trackPage(ADMIN, "tr");
    pass(6 * SECOND);
    const before = events().length;
    expect(events().at(-1)).toMatchObject({
      kind: "LEFT",
      detail: "ADMIN",
      routeKey: "/transactions/[id]",
      transactionId: TX,
    });

    trackPage("/tr/admin/users", "tr");
    trackPage("/en/admin/users", "en");
    touch();
    setVisibility("hidden");
    setVisibility("visible");
    pass(5 * MINUTE);
    closePage();
    expect(events()).toHaveLength(before);
    expect(JSON.stringify(sent())).not.toContain("admin/");
  });

  it("coming back goes on with the same visit", () => {
    openPage();
    trackPage(ADMIN, "tr");
    pass(5 * MINUTE);
    trackPage("/tr/dashboard", "tr");
    pass(6 * SECOND);
    expect(visitIds()).toHaveLength(1);
    expect(events().map((e) => e.kind)).toEqual(["PAGE_VIEW", "LEFT", "PAGE_VIEW"]);
  });

  it("does not end while another tab shows the site", () => {
    openPage();
    const second = otherTab();
    second.ensure(null);
    trackPage(ADMIN, "tr");
    pass(6 * SECOND);
    expect(kinds("LEFT")).toHaveLength(0);
  });

  it("a tab in the panel does not count as showing the site", () => {
    openPage();
    const second = otherTab();
    second.ensure(null);
    second.setHidden(false);
    trackPage(ADMIN, "tr");
    expect(second.isAnotherTabVisible()).toBe(false);
    setVisibility("hidden");
    setVisibility("visible");
    expect(second.isAnotherTabVisible()).toBe(false);
    trackPage("/tr/dashboard", "tr");
    expect(second.isAnotherTabVisible()).toBe(true);
  });

  it("reloading the panel does not split the visit", () => {
    openPage();
    trackPage(ADMIN, "tr");
    pass(MINUTE);
    closePage();
    pass(2 * SECOND);
    openPage(ADMIN);
    pass(10 * MINUTE);
    trackPage("/tr/dashboard", "tr");
    pass(6 * SECOND);
    expect(visitIds()).toHaveLength(1);
  });

  it("opening the panel is not a movement on the site: thirty untouched minutes still end it", () => {
    openPage();
    pass(20 * MINUTE);
    trackPage(ADMIN, "tr");
    pass(11 * MINUTE);
    trackPage("/tr/dashboard", "tr");
    pass(6 * SECOND);
    expect(visitIds()).toHaveLength(2);
  });

  it("the panel does not bring a visit back that ended long ago", () => {
    openPage();
    closePage();
    pass(10 * MINUTE);
    openPage(ADMIN);
    pass(MINUTE);
    trackPage("/tr/dashboard", "tr");
    pass(6 * SECOND);
    expect(visitIds()).toHaveLength(2);
  });

  it("a panel page restored by the back button does not count as showing the site", () => {
    openPage();
    const second = otherTab();
    second.ensure(null);
    second.setHidden(true);
    trackPage(ADMIN, "tr");
    window.dispatchEvent(new Event("pagehide"));
    window.dispatchEvent(Object.assign(new Event("pageshow"), { persisted: true }));
    expect(second.isAnotherTabVisible()).toBe(false);
  });

  it("does not end a visit that was already given up as idle", () => {
    openPage();
    pass(31 * MINUTE);
    const before = kinds("LEFT").length;
    trackPage(ADMIN, "tr");
    pass(6 * SECOND);
    expect(kinds("LEFT")).toHaveLength(before);
    expect(kinds("LEFT").map((e) => e.detail)).not.toContain("ADMIN");
  });

  it("another account going straight to the panel does not end the first one's visit", () => {
    localStorage.setItem(ACCESS_TOKEN_STORAGE_KEY, token("user-1"));
    openPage();
    pass(6 * SECOND);
    localStorage.setItem(ACCESS_TOKEN_STORAGE_KEY, token("user-2"));
    trackPage(ADMIN, "tr");
    pass(6 * SECOND);
    expect(kinds("LEFT")).toHaveLength(0);
  });

  it("opening the panel directly records nothing", () => {
    openPage(ADMIN);
    pass(MINUTE);
    closePage();
    expect(events()).toHaveLength(0);
  });
});

describe("it never gets in the way", () => {
  it("a 401 neither refreshes the session nor signs out", async () => {
    fetchMock.mockResolvedValue(new Response("{}", { status: 401 }));
    localStorage.setItem(ACCESS_TOKEN_STORAGE_KEY, token("user-1"));
    openPage();
    pass(6 * SECOND);
    await vi.advanceTimersByTimeAsync(SECOND);
    expect(fetchMock).toHaveBeenCalledTimes(1);
    expect(requests()[0][0]).toMatch(/\/telemetry\/events$/);
    expect(localStorage.getItem(ACCESS_TOKEN_STORAGE_KEY)).toBe(token("user-1"));
  });

  it("a failed or throwing request stays silent", async () => {
    fetchMock.mockRejectedValueOnce(new TypeError("offline"));
    openPage();
    pass(6 * SECOND);
    fetchMock.mockImplementationOnce(() => {
      throw new Error("blocked");
    });
    trackAction("THEME_CHANGE");
    expect(() => pass(6 * SECOND)).not.toThrow();
    await vi.advanceTimersByTimeAsync(0);
  });

  it("each account's events travel with that account's token", () => {
    openPage();
    localStorage.setItem(ACCESS_TOKEN_STORAGE_KEY, token("user-1"));
    trackAction("THEME_CHANGE");
    pass(6 * SECOND);
    const auth = requests().map(([, i]) => (i.headers as Record<string, string>).Authorization);
    expect(auth).toEqual([undefined, `Bearer ${token("user-1")}`]);
  });

  const tokenAt = (sub: string, exp: number) => `h.${btoa(JSON.stringify({ sub, exp }))}.s`;
  const authorizations = () =>
    requests().map(([, i]) => (i.headers as Record<string, string>).Authorization);

  it("pages queued with an expired token are sent with the renewed one", () => {
    localStorage.setItem(ACCESS_TOKEN_STORAGE_KEY, tokenAt("user-1", 1));
    openPage("/tr");
    trackPage("/tr/dashboard", "tr");
    pass(SECOND);
    localStorage.setItem(ACCESS_TOKEN_STORAGE_KEY, tokenAt("user-1", 2));
    trackPage("/tr/admin/monitoring", "tr");
    pass(6 * SECOND);
    expect(authorizations()).toEqual([`Bearer ${tokenAt("user-1", 2)}`]);
    expect(events().map((e) => e.kind)).toEqual(["PAGE_VIEW", "PAGE_VIEW", "LEFT"]);
  });

  it("another account's token never signs what was queued before it", () => {
    localStorage.setItem(ACCESS_TOKEN_STORAGE_KEY, token("user-1"));
    openPage();
    localStorage.setItem(ACCESS_TOKEN_STORAGE_KEY, token("user-2"));
    pass(6 * SECOND);
    expect(authorizations()).toEqual([`Bearer ${token("user-1")}`]);
  });

  it("works from memory when the browser refuses storage", () => {
    const store = safeStore(() => {
      throw new DOMException("denied");
    });
    const session = new VisitSession(
      store,
      store,
      () => Date.now(),
      () => "id-1",
    );
    const first = session.ensure(null);
    expect(first.isNew).toBe(true);
    expect(session.ensure(null)).toMatchObject({ id: first.id, isNew: false });
  });

  it("survives broken stored values", () => {
    localStorage.setItem(VISIT_KEY, "{broken");
    localStorage.setItem(TABS_KEY, "[");
    openPage();
    pass(6 * SECOND);
    expect(visitIds()).toHaveLength(1);
  });
});
