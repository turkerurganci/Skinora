import { beforeEach, describe, expect, it, vi } from "vitest";
import { ApiError } from "./client";
import { fetchMarketHome } from "./market";

const apiClient = vi.hoisted(() => vi.fn());
vi.mock("./client", async (original) => ({
  ...(await original<typeof import("./client")>()),
  apiClient,
}));

const ALL = { q: null, category: null };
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
    await expect(fetchMarketHome(ALL)).resolves.toEqual({ kind: "failed", reason: "rateLimited" });
  });
});
