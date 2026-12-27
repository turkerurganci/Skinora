import { act, cleanup, screen } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { AdminSidebar } from "@/components/layout/AdminSidebar";
import { renderWithProviders } from "../walletTestUtils";
import { niceTicks, segments } from "./TimeSeriesChart";
import { TransactionVisitsLink, UserMonitoring } from "./UserMonitoring";
import { ALICE, TX_ID, VISIT_ID, logins, visitSessions } from "./monitoringTestData";

vi.mock("next/navigation", async (original) => ({
  ...(await original<typeof import("next/navigation")>()),
  usePathname: () => "/en/admin/users/x",
  useRouter: () => ({ replace: vi.fn(), push: vi.fn(), prefetch: vi.fn() }),
  useSearchParams: () => new URLSearchParams(),
}));

const fetchMock = vi.fn();
let permissions: string[];

const requested = () => fetchMock.mock.calls.map(([url]) => String(url));

beforeEach(() => {
  permissions = ["VIEW_MONITORING"];
  fetchMock.mockReset().mockImplementation((url: string) => {
    const data = url.includes("/auth/me")
      ? { id: "1", role: "admin", permissions, displayName: "Admin" }
      : url.includes("/visits/sessions")
        ? visitSessions(Date.now())
        : logins(Date.now());
    return Promise.resolve(
      new Response(JSON.stringify({ success: true, data, error: null, traceId: "t" })),
    );
  });
  vi.stubGlobal("fetch", fetchMock);
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

const settle = () => act(() => new Promise((resolve) => setTimeout(resolve, 50)));

describe("T172s — user detail (S20) and transaction detail (S16)", () => {
  it("shows this user's sign-ins and visits, and links to everything", async () => {
    renderWithProviders(<UserMonitoring steamId={ALICE.steamId} />);
    expect(await screen.findByRole("region", { name: "Sign-in history" })).toBeInTheDocument();
    expect(await screen.findByText(/visit no\. 3/)).toBeInTheDocument();
    const url = requested().find((u) => u.includes("/logins"))!;
    expect(url).toContain(`search=${ALICE.steamId}`);
    expect(url).toContain("pageSize=20");
    expect(requested().find((u) => u.includes("/visits/sessions"))).toContain("pageSize=10");
    const hrefs = screen.getAllByRole("link").map((a) => a.getAttribute("href")!);
    expect(hrefs.some((h) => h.includes(`visit=${VISIT_ID}`))).toBe(true);
    expect(
      hrefs.some((h) => h.includes("tab=activity") && h.includes(`steamId=${ALICE.steamId}`)),
    ).toBe(true);
  });

  it("links the transaction to the visits in which it was opened", async () => {
    renderWithProviders(<TransactionVisitsLink transactionId={TX_ID} />);
    const link = await screen.findByRole("link", { name: "Visits related to this transaction" });
    expect(link.getAttribute("href")).toMatch(/^\/en\/admin\/monitoring\?tab=visits&/);
    expect(link.getAttribute("href")).toContain(`transactionId=${TX_ID}`);
  });

  it("without VIEW_MONITORING: nothing shown and nothing asked", async () => {
    permissions = ["VIEW_USERS", "VIEW_TRANSACTIONS"];
    const { container } = renderWithProviders(
      <>
        <UserMonitoring steamId={ALICE.steamId} />
        <TransactionVisitsLink transactionId={TX_ID} />
      </>,
    );
    await settle();
    expect(container).toBeEmptyDOMElement();
    expect(requested().filter((u) => u.includes("/admin/monitoring"))).toEqual([]);
  });
});

describe("T172s — menu", () => {
  it("lists Monitoring only for an admin who may open it", async () => {
    const { unmount } = renderWithProviders(<AdminSidebar />);
    expect((await screen.findAllByRole("link", { name: "Monitoring" })).length).toBeGreaterThan(0);
    unmount();
    permissions = ["VIEW_USERS"];
    renderWithProviders(<AdminSidebar />);
    await settle();
    expect(screen.queryByRole("link", { name: "Monitoring" })).not.toBeInTheDocument();
  });
});

describe("T172s — chart arithmetic", () => {
  it("round axis steps that cover the peak; counts never get half steps", () => {
    expect(niceTicks(0)).toEqual([0, 1]);
    expect(niceTicks(3)).toEqual([0, 1, 2, 3]);
    expect(niceTicks(47)).toEqual([0, 20, 40, 60]);
    for (const peak of [1, 7, 99, 1234, 98_765]) {
      const ticks = niceTicks(peak);
      expect(ticks.at(-1)!).toBeGreaterThanOrEqual(peak);
      expect(ticks.every(Number.isInteger)).toBe(true);
      expect(ticks.length).toBeLessThanOrEqual(6);
    }
  });

  it("breaks the line where nothing was recorded", () => {
    expect(segments([null, 1, 0, null, 2])).toEqual([[1, 2], [4]]);
    expect(segments([null, null])).toEqual([]);
  });
});
