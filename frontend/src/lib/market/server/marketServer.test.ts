// @vitest-environment node
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { isMarketplaceOpen, readMarketHome, resetMarketplaceMemory } from "./marketServer";

const visitor = vi.hoisted(() => ({ headers: new Headers() }));
vi.mock("next/headers", () => ({ headers: async () => visitor.headers }));

const ALL = { q: null, category: null };
const OPEN = { isOpen: true, acceptsNewOrders: true, networks: [] };
const LIST = { items: [], exteriorCounts: {}, totalCount: 0, page: 1, pageSize: 24 };

type Reply = [status: number, code: string | null, data?: unknown];
const fetchMock = vi.fn<(url: string, init: RequestInit) => Promise<Response>>();

function backend(replies: { status: Reply; products?: Reply }) {
  fetchMock.mockImplementation(async (url) => {
    const [status, code, data] = url.includes("/products")
      ? (replies.products ?? [200, null, LIST])
      : replies.status;
    const body = { success: !code, data: data ?? null, error: code ? { code } : null };
    return new Response(JSON.stringify(body), { status });
  });
}
const paths = () => fetchMock.mock.calls.map(([url]) => url.replace("http://backend", ""));

beforeEach(() => {
  resetMarketplaceMemory();
  fetchMock.mockReset();
  vi.stubGlobal("fetch", fetchMock);
  vi.stubEnv("INTERNAL_API_URL", "http://backend");
  vi.stubEnv("TRUST_PROXY_HEADERS", "true");
  visitor.headers = new Headers({ "x-real-ip": "203.0.113.7", "x-country-code": "DE" });
});
afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.unstubAllEnvs();
});

describe("readMarketHome", () => {
  it("asks for the visitor it draws the page for", async () => {
    backend({ status: [200, null, OPEN] });
    await expect(readMarketHome({ q: "red line", category: "RIFLE" })).resolves.toEqual({
      kind: "open",
      status: OPEN,
      products: LIST,
    });
    expect(paths()).toEqual(["/market/status", "/market/products?q=red+line&category=RIFLE"]);
    for (const [, init] of fetchMock.mock.calls) {
      expect(init.headers).toMatchObject({
        "X-Forwarded-For": "203.0.113.7",
        "X-Country-Code": "DE",
      });
    }
  });

  it.each<[string, Reply, object]>([
    ["closed", [200, null, { isOpen: false }], { kind: "closed" }],
    ["a refused country", [403, "GEO_BLOCKED"], { kind: "blocked" }],
    ["too many requests", [429, "RATE_LIMITED"], { kind: "failed", reason: "rateLimited" }],
    ["a server error", [500, "INTERNAL_ERROR"], { kind: "failed", reason: "server" }],
  ])("never asks for products after %s", async (_, status, expected) => {
    backend({ status });
    await expect(readMarketHome(ALL)).resolves.toEqual(expected);
    expect(paths()).toEqual(["/market/status"]);
  });

  it("lets a refusal of the list win over the status", async () => {
    backend({ status: [200, null, OPEN], products: [503, "MARKETPLACE_CLOSED"] });
    await expect(readMarketHome(ALL)).resolves.toEqual({ kind: "closed" });
    backend({ status: [200, null, OPEN], products: [403, "GEO_BLOCKED"] });
    await expect(readMarketHome(ALL)).resolves.toEqual({ kind: "blocked" });
    backend({ status: [200, null, OPEN], products: [500, "INTERNAL_ERROR"] });
    await expect(readMarketHome(ALL)).resolves.toMatchObject({ kind: "open", products: null });
  });
});

describe("isMarketplaceOpen", () => {
  it("asks the backend once in 15 seconds", async () => {
    vi.useFakeTimers();
    backend({ status: [200, null, OPEN] });
    await expect(isMarketplaceOpen()).resolves.toBe(true);
    backend({ status: [200, null, { isOpen: false }] });
    vi.advanceTimersByTime(14_000);
    await expect(isMarketplaceOpen()).resolves.toBe(true);
    expect(fetchMock).toHaveBeenCalledTimes(1);
    vi.advanceTimersByTime(1_001);
    await expect(isMarketplaceOpen()).resolves.toBe(false);
  });

  it("is open for a visitor whose country is refused: the theme and menus are site-wide", async () => {
    backend({ status: [403, "GEO_BLOCKED"] });
    await expect(isMarketplaceOpen()).resolves.toBe(true);
  });

  it("counts as closed when the backend never answered or is not configured", async () => {
    fetchMock.mockRejectedValue(new TypeError("refused"));
    await expect(isMarketplaceOpen()).resolves.toBe(false);
    resetMarketplaceMemory();
    fetchMock.mockClear();
    vi.stubEnv("INTERNAL_API_URL", "");
    await expect(isMarketplaceOpen()).resolves.toBe(false);
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it("keeps the last answer through a failure, and one visitor's limit is nobody else's", async () => {
    vi.useFakeTimers();
    backend({ status: [200, null, OPEN] });
    await isMarketplaceOpen();
    vi.advanceTimersByTime(15_001);
    backend({ status: [429, "RATE_LIMITED"] });
    await expect(isMarketplaceOpen()).resolves.toBe(true);
    backend({ status: [200, null, { isOpen: false }] });
    await expect(isMarketplaceOpen()).resolves.toBe(false);
  });
});
