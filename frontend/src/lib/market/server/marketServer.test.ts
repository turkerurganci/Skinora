// @vitest-environment node
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { EMPTY_HOME_QUERY } from "@/lib/market/homeQuery";
import {
  isMarketplaceOpen,
  readMarketHome,
  readMarketProduct,
  readMarketSeller,
  resetMarketplaceMemory,
} from "./marketServer";

const visitor = vi.hoisted(() => ({ headers: new Headers() }));
vi.mock("next/headers", () => ({ headers: async () => visitor.headers }));

const ALL = EMPTY_HOME_QUERY;
const OPEN = {
  isOpen: true,
  acceptsNewOrders: true,
  networks: [],
  commissionRate: 0.02,
  approvalTimeoutMinutes: 30,
};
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
/** A backend that takes the request and never answers. */
const silent = (_: string, init: RequestInit) =>
  new Promise<Response>((_, reject) => {
    init.signal?.addEventListener("abort", () => reject(init.signal?.reason));
  });
/** A backend whose answer is given by hand. */
function held() {
  let give!: (data: unknown) => void;
  fetchMock.mockImplementationOnce(
    () =>
      new Promise((done) => {
        give = (data) => done(new Response(JSON.stringify({ success: true, data, error: null })));
      }),
  );
  return (data: unknown) => give(data);
}
const settle = () => vi.advanceTimersByTimeAsync(0);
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
    await expect(readMarketHome({ ...ALL, q: "red line", category: "RIFLE" })).resolves.toEqual({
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
    await expect(readMarketHome(ALL)).resolves.toMatchObject({
      kind: "open",
      products: null,
      reason: "server",
    });
    backend({ status: [200, null, OPEN], products: [429, "RATE_LIMITED"] });
    await expect(readMarketHome(ALL)).resolves.toMatchObject({
      kind: "open",
      products: null,
      reason: "rateLimited",
    });
  });

  it.each<[string, unknown]>([
    ["nothing", {}],
    ["a text", "open"],
    ["no networks", { ...OPEN, networks: undefined }],
    ["a rate that is not a number", { ...OPEN, commissionRate: null }],
  ])("a successful status with %s in it is a failure, not a closed market", async (_, data) => {
    backend({ status: [200, null, data] });
    await expect(readMarketHome(ALL)).resolves.toEqual({ kind: "failed", reason: "server" });
    expect(paths()).toEqual(["/market/status"]);
  });

  it.each<[string, unknown]>([
    ["nothing", {}],
    ["no items", { ...LIST, items: undefined }],
    ["an empty card", { ...LIST, items: [null] }],
    ["a card without a price", { ...LIST, items: [{ itemSlug: "a", name: "A" }] }],
    ["no count", { ...LIST, totalCount: undefined }],
  ])("a successful list with %s in it is a list that did not come", async (_, data) => {
    backend({ status: [200, null, OPEN], products: [200, null, data] });
    await expect(readMarketHome(ALL)).resolves.toMatchObject({ kind: "open", products: null });
  });

  it("gives up on a silent backend after two seconds", async () => {
    fetchMock.mockImplementation(silent);
    const startedAt = performance.now();
    await expect(readMarketHome(ALL)).resolves.toEqual({ kind: "failed", reason: "server" });
    expect(performance.now() - startedAt).toBeGreaterThan(1_900);
    expect(performance.now() - startedAt).toBeLessThan(3_000);
  });
});

describe("readMarketHome with an address that is not understood (T209)", () => {
  it("asks for no products, but a closed market still says so", async () => {
    const wrong = { ...ALL, problems: { price: "order" as const } };
    backend({ status: [200, null, OPEN] });
    await expect(readMarketHome(wrong)).resolves.toEqual({
      kind: "open",
      status: OPEN,
      products: null,
      reason: "invalidQuery",
    });
    expect(paths()).toEqual(["/market/status"]);
    backend({ status: [200, null, { isOpen: false }] });
    await expect(readMarketHome(wrong)).resolves.toEqual({ kind: "closed" });
  });
});

describe("readMarketProduct and readMarketSeller (T209)", () => {
  const ID = "0f8fad5b-d9cb-469f-a165-70867728950e";
  const reads = [
    ["product", () => readMarketProduct("ak-47", { sort: "wear", page: 2 })],
    ["seller", () => readMarketSeller(ID, 3)],
  ] as const;

  /** MK1 answers `status`, everything else `page`. */
  function pages(status: Reply, page: Reply = [200, null, {}]) {
    fetchMock.mockImplementation(async (url) => {
      const [code, error, data] = url.endsWith("/market/status") ? status : page;
      const body = { success: !error, data: data ?? null, error: error ? { code: error } : null };
      return new Response(JSON.stringify(body), { status: code });
    });
  }

  it.each(reads)(
    "%s: nothing is asked for in a closed market or refused country",
    async (_, read) => {
      pages([200, null, { isOpen: false }]);
      await expect(read()).resolves.toEqual({ kind: "closed" });
      pages([403, "GEO_BLOCKED"]);
      await expect(read()).resolves.toEqual({ kind: "blocked" });
      expect(new Set(paths())).toEqual(new Set(["/market/status"]));
    },
  );

  it("the order and page are sent under the backend's names", async () => {
    pages([200, null, OPEN]);
    for (const [, read] of reads) await read();
    expect(paths().filter((path) => path !== "/market/status")).toEqual([
      "/market/products/ak-47?sortBy=wear&page=2",
      `/market/sellers/${ID}?page=3`,
    ]);
  });

  it.each(reads)("%s: every refusal of the page has its own screen", async (kind, read) => {
    const code = kind === "product" ? "PRODUCT_NOT_FOUND" : "SELLER_NOT_FOUND";
    for (const [reply, expected] of [
      [[404, code], { kind: "notFound" }],
      [[404, "NOT_FOUND"], { kind: "failed", reason: "server" }],
      [[403, "GEO_BLOCKED"], { kind: "blocked" }],
      [[503, "MARKETPLACE_CLOSED"], { kind: "closed" }],
      [[429, "RATE_LIMITED"], { kind: "failed", reason: "rateLimited" }],
      [[200, null, {}], { kind: "failed", reason: "server" }],
    ] as [Reply, object][]) {
      pages([200, null, OPEN], reply);
      await expect(read()).resolves.toEqual(expected);
    }
  });

  it("an address nothing can have asks for no page", async () => {
    pages([200, null, OPEN]);
    await expect(readMarketProduct(null, { sort: "price", page: 1 })).resolves.toEqual({
      kind: "notFound",
    });
    await expect(readMarketSeller(null, 1)).resolves.toEqual({ kind: "notFound" });
    expect(new Set(paths())).toEqual(new Set(["/market/status"]));
  });
});

describe("isMarketplaceOpen", () => {
  it("asks the backend once in 15 seconds, then behind the page", async () => {
    vi.useFakeTimers();
    backend({ status: [200, null, OPEN] });
    await expect(isMarketplaceOpen()).resolves.toBe(true);
    vi.advanceTimersByTime(14_000);
    await expect(isMarketplaceOpen()).resolves.toBe(true);
    expect(fetchMock).toHaveBeenCalledTimes(1);
    vi.advanceTimersByTime(1_001);
    const answer = held();
    // No timer moves here: these pages do not wait for the answer.
    await expect(isMarketplaceOpen()).resolves.toBe(true);
    await expect(isMarketplaceOpen()).resolves.toBe(true);
    expect(fetchMock).toHaveBeenCalledTimes(2);
    answer({ isOpen: false });
    await settle();
    await expect(isMarketplaceOpen()).resolves.toBe(false);
    expect(fetchMock).toHaveBeenCalledTimes(2);
  });

  it("asks once for all the pages drawn at the same moment", async () => {
    const answer = held();
    const pages = [isMarketplaceOpen(), isMarketplaceOpen(), isMarketplaceOpen()];
    await vi.waitFor(() => expect(fetchMock).toHaveBeenCalled());
    answer(OPEN);
    await expect(Promise.all(pages)).resolves.toEqual([true, true, true]);
    expect(fetchMock).toHaveBeenCalledTimes(1);
  });

  it("without any answer a page waits half a second, and a late answer still counts", async () => {
    vi.useFakeTimers();
    const answer = held();
    let drawn: boolean | null = null;
    void isMarketplaceOpen().then((value) => (drawn = value));
    await vi.advanceTimersByTimeAsync(499);
    expect(drawn).toBeNull();
    await vi.advanceTimersByTimeAsync(1);
    expect(drawn).toBe(false);
    answer(OPEN);
    await settle();
    await expect(isMarketplaceOpen()).resolves.toBe(true);
  });

  it("an answer is never used for more than a minute", async () => {
    vi.useFakeTimers();
    backend({ status: [200, null, OPEN] });
    await isMarketplaceOpen();
    fetchMock.mockRejectedValue(new TypeError("refused"));
    vi.advanceTimersByTime(59_999);
    await expect(isMarketplaceOpen()).resolves.toBe(true);
    await settle();
    vi.advanceTimersByTime(1);
    await expect(isMarketplaceOpen()).resolves.toBe(false);
    // A quiet site: the first page after a while is drawn from a new answer.
    backend({ status: [200, null, OPEN] });
    vi.advanceTimersByTime(5_000);
    await expect(isMarketplaceOpen()).resolves.toBe(true);
  });

  it("an answer that was asked for earlier does not undo a later one", async () => {
    vi.useFakeTimers();
    const early = held();
    const page = isMarketplaceOpen();
    await vi.advanceTimersByTimeAsync(10);
    backend({ status: [200, null, { isOpen: false }] });
    await expect(readMarketHome(ALL)).resolves.toEqual({ kind: "closed" });
    early(OPEN);
    await expect(page).resolves.toBe(false);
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

  it.each<[string, () => void]>([
    ["is out of reach", () => fetchMock.mockRejectedValue(new TypeError("refused"))],
    ["answers 500", () => backend({ status: [500, "INTERNAL_ERROR"] })],
    ["answers nonsense", () => backend({ status: [200, null, {}] })],
  ])("keeps the last answer and leaves the backend alone for 5 s when it %s", async (_, fail) => {
    vi.useFakeTimers();
    backend({ status: [200, null, OPEN] });
    await isMarketplaceOpen();
    vi.advanceTimersByTime(15_001);
    fail();
    await expect(isMarketplaceOpen()).resolves.toBe(true);
    await settle();
    backend({ status: [200, null, { isOpen: false }] });
    vi.advanceTimersByTime(4_999);
    await expect(isMarketplaceOpen()).resolves.toBe(true);
    await settle();
    expect(fetchMock).toHaveBeenCalledTimes(2);
    vi.advanceTimersByTime(1);
    await isMarketplaceOpen();
    await settle();
    expect(fetchMock).toHaveBeenCalledTimes(3);
    await expect(isMarketplaceOpen()).resolves.toBe(false);
  });

  it("one visitor's limit is nobody else's: the next one asks again", async () => {
    vi.useFakeTimers();
    backend({ status: [200, null, OPEN] });
    await isMarketplaceOpen();
    vi.advanceTimersByTime(15_001);
    backend({ status: [429, "RATE_LIMITED"] });
    await expect(isMarketplaceOpen()).resolves.toBe(true);
    await settle();
    backend({ status: [200, null, { isOpen: false }] });
    await isMarketplaceOpen();
    await settle();
    await expect(isMarketplaceOpen()).resolves.toBe(false);
    expect(fetchMock).toHaveBeenCalledTimes(3);
  });
});
