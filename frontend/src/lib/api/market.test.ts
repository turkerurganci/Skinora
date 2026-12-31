import { beforeEach, describe, expect, it, vi } from "vitest";
import { ApiError } from "./client";
import { EMPTY_HOME_QUERY } from "@/lib/market/homeQuery";
import { fetchMarketHome, fetchMarketProduct, fetchMarketSeller } from "./market";

const apiClient = vi.hoisted(() => vi.fn());
vi.mock("./client", async (original) => ({
  ...(await original<typeof import("./client")>()),
  apiClient,
}));

const ALL = EMPTY_HOME_QUERY;
const STATUS = {
  isOpen: true,
  acceptsNewOrders: true,
  networks: [],
  commissionRate: 0.02,
  approvalTimeoutMinutes: 30,
};
const LIST = { items: [], exteriorCounts: {}, totalCount: 0, page: 1, pageSize: 24 };

beforeEach(() => apiClient.mockReset());

/** T208 — the browser's reading of S24 agrees with the server's. */
describe("fetchMarketHome", () => {
  it("gives the status and the list", async () => {
    apiClient.mockResolvedValueOnce(STATUS).mockResolvedValueOnce(LIST);
    await expect(fetchMarketHome(ALL)).resolves.toEqual({
      kind: "open",
      status: STATUS,
      products: LIST,
    });
  });

  it("a body without the expected parts is a failure", async () => {
    apiClient.mockResolvedValueOnce({});
    await expect(fetchMarketHome(ALL)).resolves.toEqual({ kind: "failed", reason: "server" });
    apiClient.mockResolvedValueOnce(STATUS).mockResolvedValueOnce({});
    await expect(fetchMarketHome(ALL)).resolves.toMatchObject({
      kind: "open",
      products: null,
      reason: "server",
    });
  });

  it("too many requests asks the visitor to wait", async () => {
    apiClient
      .mockResolvedValueOnce(STATUS)
      .mockRejectedValueOnce(
        new ApiError({ code: "RATE_LIMITED", message: "slow down", details: null }, "t", 429),
      );
    // T209: the open page stays, like the server draws it; only the list says "wait".
    await expect(fetchMarketHome(ALL)).resolves.toEqual({
      kind: "open",
      status: STATUS,
      products: null,
      reason: "rateLimited",
    });
  });

  it("an address that is not understood asks for no products", async () => {
    apiClient.mockResolvedValueOnce(STATUS);
    await expect(fetchMarketHome({ ...ALL, problems: { wear: "number" } })).resolves.toMatchObject({
      products: null,
      reason: "invalidQuery",
    });
    expect(apiClient).toHaveBeenCalledTimes(1);
  });
});

/** T209 — S25 and S26 asked again for a signed-in visitor. */
describe("fetchMarketProduct and fetchMarketSeller", () => {
  const SELLER = { sellerId: "s1", completedSaleCount: 0 };
  const offer = (listingId: string, over: object = {}) => ({
    listingId,
    price: "10.00",
    seller: SELLER,
    wear: 0.2,
    paintSeed: 1,
    stickers: [],
    sellableNetworks: ["TRON"],
    isCheapest: false,
    ...over,
  });
  const answer = (items: object[]) => ({
    product: { itemSlug: "ak", name: "AK", category: "RIFLE", sellerCount: 2 },
    cheapestOffer: {
      listingId: "cheap",
      price: "10.00",
      commissionAmount: "0.20",
      network: "TRON",
      networkFeeAmount: "0",
      totalAmount: "10.20",
      seller: SELLER,
    },
    offers: { items, totalCount: 2, page: 1, pageSize: 20 },
  });
  const known = STATUS as never;

  it("the status the page already has is not asked for again", async () => {
    apiClient.mockResolvedValueOnce(answer([offer("cheap", { isOwn: true })]));
    await expect(
      fetchMarketProduct("ak", { sort: "price", page: 1 }, known),
    ).resolves.toMatchObject({ kind: "open", data: { cheapestOffer: { isOwn: true } } });
    expect(apiClient.mock.calls).toEqual([["/market/products/ak"]]);
  });

  it("asks the default order whose the cheapest is when its row is not on this page", async () => {
    apiClient
      .mockResolvedValueOnce(answer([offer("other")]))
      .mockResolvedValueOnce(answer([offer("cheap", { isOwn: true })]));
    await expect(
      fetchMarketProduct("ak", { sort: "approvalTime", page: 1 }, known),
    ).resolves.toMatchObject({
      data: { cheapestOffer: { isOwn: true }, offers: { items: [{ listingId: "other" }] } },
    });
    expect(apiClient.mock.calls).toEqual([
      ["/market/products/ak?sortBy=approvalTime"],
      ["/market/products/ak"],
    ]);
  });

  it("whether the cheapest takes several networks: from its row, else from that same answer", async () => {
    const several = { sellableNetworks: ["TRON", "ETHEREUM"] };
    const ask = async (...answers: object[]) => {
      apiClient.mockReset();
      for (const one of answers) apiClient.mockResolvedValueOnce(one);
      const page = await fetchMarketProduct("ak", { sort: "price", page: 2 }, known);
      return page.kind === "open" && page.data.cheapestOffer?.severalNetworks;
    };
    await expect(ask(answer([offer("cheap", several)]))).resolves.toBe(true);
    await expect(ask(answer([offer("cheap")]))).resolves.toBe(false);
    const elsewhere = answer([offer("other", several)]);
    await expect(ask(elsewhere, answer([offer("cheap", several)]))).resolves.toBe(true);
    await expect(ask(elsewhere, answer([offer("cheap")]))).resolves.toBe(false);
    // The second question was not answered, or another offer is the cheapest by now.
    await expect(ask(elsewhere, {})).resolves.toBeNull();
    const moved = answer([offer("new", several)]);
    moved.cheapestOffer.listingId = "new";
    await expect(ask(elsewhere, moved)).resolves.toBeNull();
  });

  it("whose the cheapest is: only from an answer about that same offer", async () => {
    const elsewhere = answer([offer("other")]);
    const moved = answer([offer("new", { isOwn: true })]);
    moved.cheapestOffer.listingId = "new";
    apiClient.mockResolvedValueOnce(elsewhere).mockResolvedValueOnce(moved);
    await expect(
      fetchMarketProduct("ak", { sort: "price", page: 2 }, known),
    ).resolves.toMatchObject({ data: { cheapestOffer: { listingId: "cheap", isOwn: false } } });
  });

  it("a missing seller and an address nothing can have are both 'not found'", async () => {
    apiClient.mockRejectedValueOnce(
      new ApiError({ code: "SELLER_NOT_FOUND", message: "x", details: null }, "t", 404),
    );
    await expect(fetchMarketSeller("s1", 1, known)).resolves.toEqual({ kind: "notFound" });
    apiClient.mockClear();
    await expect(fetchMarketSeller(null, 1, known)).resolves.toEqual({ kind: "notFound" });
    expect(apiClient).not.toHaveBeenCalled();
  });
});
