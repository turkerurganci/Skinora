import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import {
  act,
  cleanup,
  configure,
  fireEvent,
  render,
  screen,
  waitFor,
  within,
} from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { NextIntlClientProvider } from "next-intl";
import messages from "@/i18n/messages/tr.json";
import { ApiError } from "@/lib/api/client";
import { ATTEMPTS_STORAGE_KEY } from "@/lib/market/purchaseAttempt";
import type { MarketAccess, MarketStatus } from "@/lib/market/types";
import { SiteStateProvider } from "@/lib/site/SiteState";
import { MarketCheckout, MarketOrder } from ".";

/** T210 — S28 (04 §7.13). Only the network is fake: parsing and refusals are the real ones. */

configure({ asyncUtilTimeout: 10_000 }); // the first render is slow on a loaded machine

const nav = vi.hoisted(() => ({ replace: vi.fn(), push: vi.fn(), refresh: vi.fn() }));
vi.mock("next/navigation", () => ({
  useRouter: () => nav,
  usePathname: () => "/tr/market/checkout/x",
  useSearchParams: () => new URLSearchParams(),
  useParams: () => ({ locale: "tr" }),
  notFound: vi.fn(),
  redirect: vi.fn(),
  permanentRedirect: vi.fn(),
}));
const auth = vi.hoisted(() => ({
  isAuthenticated: true,
  isAuthReady: true,
  accessToken: "t",
  isSuspended: false,
  isAdmin: false,
  displayName: "tester",
  avatarUrl: null,
}));
vi.mock("@/lib/stores/auth-store", () => ({
  useAuthStore: (selector: (s: Record<string, unknown>) => unknown) => selector(auth),
}));
vi.mock("@/lib/hooks/useUnreadCount", () => ({ useUnreadCount: () => ({ data: undefined }) }));
vi.mock("@/lib/hooks/usePlatformMaintenance", () => ({
  usePlatformMaintenance: () => ({ data: undefined }),
}));
const api = vi.hoisted(() => ({ apiClient: vi.fn() }));
vi.mock("@/lib/api/client", async (original) => ({
  ...(await original<typeof import("@/lib/api/client")>()),
  apiClient: api.apiClient,
}));

const LISTING = "7c9e6679-7425-40de-944b-e07fc1f90ae7";
const OTHER = "1b4e28ba-2fa1-41d2-883f-0016d3cca427";
const ORDER = "3f2504e0-4f89-41d3-9a0c-0305e82c3301";
const SELLER = {
  sellerId: "0f8fad5b-d9cb-469f-a165-70867728950e",
  displayName: "Ada",
  initial: "A",
  reputationScore: 4.8,
  completedSaleCount: 12,
  averageApprovalSeconds: 240,
  deliveryRate: 0.98,
};
const STATUS: MarketStatus = {
  isOpen: true,
  acceptsNewOrders: true,
  networks: [{ network: "TRON", acceptsNewOrders: true }],
  commissionRate: 0.02,
  approvalTimeoutMinutes: 45,
  paymentTimeoutMinutes: 30,
  deliveryTimeoutMinutes: 720,
  listingLifetimeDays: 30,
  settlementDays: 7,
  minPrice: "10.00",
  maxPrice: "2900.00",
};
const quote = (network: string, totalAmount: string, over = {}) => ({
  network,
  networkFeeAmount: network === "TRON" ? "2.10" : "0.00",
  totalAmount,
  hasRefundAddress: true,
  refundCooldownEndsAt: null,
  newAddressCooldownHours: null,
  ...over,
});
const checkout = (over = {}) => ({
  listing: {
    listingId: LISTING,
    itemSlug: "ak-47-redline",
    name: "AK-47 | Redline",
    exterior: "FIELD_TESTED",
    imageUrl: null,
    wear: 0.2214,
    paintSeed: 412,
    phase: null,
    stickers: [{ name: "Titan", wear: 0 }],
    seller: SELLER,
  },
  price: "50.00",
  commissionRate: 0.02,
  commissionAmount: "1.00",
  networkQuotes: [quote("ETHEREUM", "51.00")],
  hasTradeUrl: true,
  approvalTimeoutMinutes: 37,
  paymentTimeoutMinutes: 61,
  blockers: [],
  ...over,
});
const BOTH = [quote("TRON", "53.10"), quote("ETHEREUM", "51.00")];
const TRADE_URL = "https://steamcommunity.com/tradeoffer/new/?partner=12345&token=SeCrEt_1";
const ADDRESS = "0x5aAeb6053F3E94C9b9A09f33669435E7Ef1BeAed";
const PROFILE = {
  steamId: "76561197960278073",
  steamTradeUrl: TRADE_URL,
  wallets: [{ network: "ETHEREUM", type: "REFUND", address: ADDRESS, changedAt: null }],
};
const PLACED = {
  orderId: ORDER,
  number: "SK-1",
  stage: "AWAITING_SELLER",
  item: { name: "AK-47 | Redline" },
  totalAmount: "51.00",
  network: "ETHEREUM",
  approvalTimeoutMinutes: 37,
};
const refuse = (code: string, details: unknown = null, status = 409) =>
  new ApiError({ code, message: "m", details: details as never }, "trace", status);
const OFFER = {
  listingId: OTHER,
  price: "52.00",
  totalAmount: "53.04",
  priceDifference: "2.00",
  wear: 0.2,
  seller: SELLER,
};

/** What each endpoint answers; an Error is thrown, a function decides per call. */
let routes: Record<string, unknown>;
const CHECKOUT = `/market/listings/${LISTING}/checkout`;
const calls = (path: string) =>
  api.apiClient.mock.calls
    .filter(([p]) => p === path)
    .map(([, options]) => JSON.parse((options as RequestInit | undefined)?.body as string));
const orders = () => calls("/market/orders") as Record<string, string>[];

let client: QueryClient;
const show = (access: MarketAccess = { kind: "open", status: STATUS }, listingId = LISTING) =>
  render(
    <QueryClientProvider client={client}>
      <NextIntlClientProvider locale="tr" messages={messages}>
        <SiteStateProvider marketplaceOpen initialTheme="light">
          <MarketCheckout listingId={listingId} access={access} />
        </SiteStateProvider>
      </NextIntlClientProvider>
    </QueryClientProvider>,
  );
/** A reload, the back button, a second tab: only what the browser stored is left. */
const reload = () => {
  cleanup();
  client = new QueryClient();
  show();
};
const button = (name = "Siparişi ver") => screen.findByRole("button", { name });
const press = async (name?: string) => {
  const found = await button(name);
  await waitFor(() => expect(found).toBeEnabled());
  fireEvent.click(found);
};
const text = () => document.body.textContent ?? "";
/** What saving an address or the router's focus check does. */
const readAgain = () => act(() => client.invalidateQueries({ queryKey: ["market"] }));
/** Presses until nothing can be learnt: the request stays open. */
async function leaveOpen() {
  const answer = routes["/market/orders"];
  routes["/market/orders"] = new TypeError("network");
  vi.useFakeTimers({ shouldAdvanceTime: true });
  await press();
  await act(() => vi.advanceTimersByTimeAsync(10_000));
  await screen.findByTestId("unresolved");
  vi.useRealTimers();
  routes["/market/orders"] = answer;
}
const stored = () =>
  JSON.parse(localStorage.getItem(ATTEMPTS_STORAGE_KEY) ?? "[]") as {
    id: string;
    state: string;
  }[];

beforeEach(() => {
  localStorage.clear();
  sessionStorage.clear();
  window.history.replaceState(null, "", "/tr/market/checkout/x");
  Object.assign(auth, { isAuthenticated: true, isSuspended: false });
  client = new QueryClient();
  routes = { [CHECKOUT]: checkout(), "/users/me": PROFILE, "/market/orders": PLACED };
  api.apiClient.mockImplementation(async (path: string, options?: RequestInit) => {
    let answer = routes[path];
    if (answer === undefined) throw new Error(`no route: ${path}`);
    if (typeof answer === "function") answer = await answer(options);
    if (answer instanceof Error) throw answer;
    return answer;
  });
});
afterEach(() => {
  cleanup();
  vi.useRealTimers();
  vi.clearAllMocks();
});

describe("what S28 shows", () => {
  it("amounts are the backend's, with the times of the order and the exchange warning", async () => {
    // 51.07 is not 50 + 1 + 0: nothing on the page may work it out again.
    routes[CHECKOUT] = checkout({ networkQuotes: [quote("ETHEREUM", "51.07")] });
    show();
    expect(await screen.findByTestId("order-total")).toHaveTextContent("51.07 USDT");
    expect(screen.getByTestId("network-text")).toHaveTextContent("Ethereum (ERC-20) — 51.07 USDT");
    const summary = screen.getByTestId("order-summary");
    expect(summary).toHaveTextContent("Eşya fiyatı50.00");
    expect(summary).toHaveTextContent("Komisyon (%2)1.00");
    expect(summary).toHaveTextContent("Ağ ücretiYok");
    expect(text()).toContain("Satıcı 37 dakika içinde onaylarsa ödemen için 61 dakikan olur");
    expect(screen.getByTestId("exchange-note")).toHaveTextContent(/48–72 saat.*61 dakika/);
    expect(text()).toContain("Desen 412 · Titan");
  });

  it("several networks: none is ticked, each with its total; the choice sets the total", async () => {
    routes[CHECKOUT] = checkout({ networkQuotes: BOTH });
    show();
    const tron = await screen.findByRole("radio", { name: /^TRON \(TRC-20\)\s*— 53.10 USDT$/ });
    expect(screen.getAllByRole("radio").filter((r) => (r as HTMLInputElement).checked)).toEqual([]);
    expect(screen.getByTestId("order-total")).toHaveTextContent("–");
    await press();
    expect(await screen.findByText("Önce ağı seç.")).toHaveAttribute("role", "alert");
    expect(document.activeElement).toHaveAccessibleName("Ağ");
    expect(document.activeElement).toHaveAccessibleDescription("Önce ağı seç.");
    expect(orders()).toHaveLength(0);
    fireEvent.click(tron);
    expect(screen.getByTestId("order-total")).toHaveTextContent("53.10 USDT");
    expect(screen.getByTestId("order-summary")).toHaveTextContent("Ağ ücreti2.10");
    reload();
    expect(await screen.findByRole("radio", { name: /TRON/ })).toBeChecked();
  });

  it("the trade link and the address are masked; nothing leads to the seller's Steam", async () => {
    show();
    expect(await screen.findByText("0x5aAe...eAed")).toBeInTheDocument();
    expect(text()).not.toContain(ADDRESS);
    expect(text()).not.toMatch(/SeCrEt_1|12345/);
    const hrefs = [...document.querySelectorAll("a")].map((a) => a.getAttribute("href") ?? "");
    expect(hrefs.filter((h) => /\/users\/|steamcommunity|\d{17}/.test(h))).toEqual([]);
    expect(text()).toContain("Adresini değiştirirsen güvenlik için bir süre sipariş veremezsin.");
  });
});

describe("ordering (⚠ PARA)", () => {
  it("sends what is on the screen once and goes to the order", async () => {
    show();
    const order = await button();
    await waitFor(() => expect(order).toBeEnabled());
    fireEvent.click(order);
    fireEvent.click(order);
    await waitFor(() => expect(nav.replace).toHaveBeenCalledWith(`/tr/market/orders/${ORDER}`));
    expect(orders()).toEqual([
      {
        clientRequestId: expect.stringMatching(/^[0-9a-f-]{36}$/),
        listingId: LISTING,
        network: "ETHEREUM",
        expectedPrice: "50.00",
        expectedTotal: "51.00",
      },
    ]);
  });

  it("two presses before the page is drawn again are one request", async () => {
    show();
    const order = await button();
    await waitFor(() => expect(order).toBeEnabled());
    act(() => {
      order.click();
      order.click();
    });
    await waitFor(() => expect(nav.replace).toHaveBeenCalled());
    expect(orders()).toHaveLength(1);
  });

  it("a lost answer is asked for again with the same request", async () => {
    let times = 0;
    routes["/market/orders"] = () => (++times === 1 ? new TypeError("network") : PLACED);
    show();
    await button();
    vi.useFakeTimers({ shouldAdvanceTime: true });
    await press();
    expect(await screen.findByText(/Siparişin oluşup oluşmadığına bakıyoruz/)).toBeVisible();
    await act(() => vi.advanceTimersByTimeAsync(2_500));
    expect(nav.replace).toHaveBeenCalledWith(`/tr/market/orders/${ORDER}`);
    const sent = orders();
    expect(sent).toHaveLength(2);
    expect(sent[1]).toEqual(sent[0]);
  });

  it("no answer at all: never 'no order', and every later try keeps the id", async () => {
    routes["/market/orders"] = new TypeError("network");
    show();
    await button();
    vi.useFakeTimers({ shouldAdvanceTime: true });
    await press();
    await act(() => vi.advanceTimersByTimeAsync(10_000));
    const box = await screen.findByTestId("unresolved");
    expect(box).toHaveTextContent("Sonucu öğrenemedik");
    expect(text()).not.toContain("Sipariş oluşmadı");
    expect(within(box).getByRole("link")).toHaveAttribute("href", "/tr/market/orders");
    expect(screen.queryByRole("button", { name: "Siparişi ver" })).toBeNull();
    fireEvent.click(within(box).getByRole("button", { name: "Yeniden dene" }));
    await act(() => vi.advanceTimersByTimeAsync(10_000));
    vi.useRealTimers();

    reload();
    expect(await screen.findByText(/Yeniden basman ikinci sipariş açmaz/)).toBeVisible();
    routes["/market/orders"] = PLACED;
    await press();
    await waitFor(() => expect(nav.replace).toHaveBeenCalled());
    const sent = orders();
    expect(sent.length).toBeGreaterThanOrEqual(7);
    expect(new Set(sent.map((o) => o.clientRequestId)).size).toBe(1);
  });

  it.each(["MARKETPLACE_CLOSED", "MARKET_BUSY", "RATE_LIMIT_EXCEEDED", "ACCOUNT_SUSPENDED"])(
    "after a lost answer %s does not say there is no order",
    async (code) => {
      let times = 0;
      routes["/market/orders"] = () => (++times === 1 ? new TypeError("x") : refuse(code));
      show();
      await button();
      vi.useFakeTimers({ shouldAdvanceTime: true });
      await press();
      await act(() => vi.advanceTimersByTimeAsync(3_000));
      expect(await screen.findByTestId("unresolved")).toBeVisible();
      expect(text()).not.toContain("Sipariş oluşmadı");
    },
  );

  it("a request still being worked on is repeated as it is", async () => {
    let times = 0;
    routes["/market/orders"] = () =>
      ++times < 3 ? refuse("ORDER_REQUEST_IN_PROGRESS", { retryAfterSeconds: 2 }) : PLACED;
    show();
    await button();
    vi.useFakeTimers({ shouldAdvanceTime: true });
    await press();
    await act(() => vi.advanceTimersByTimeAsync(5_000));
    expect(nav.replace).toHaveBeenCalledTimes(1);
    expect(new Set(orders().map((o) => o.clientRequestId)).size).toBe(1);
  });

  it("a changed price: no order, old and new amounts, a new id only after agreeing", async () => {
    const now = {
      price: "52.00",
      commissionRate: 0.02,
      commissionAmount: "1.04",
      networkFeeAmount: "0.00",
      totalAmount: "53.04",
    };
    routes["/market/orders"] = refuse("ORDER_TOTAL_CHANGED", now);
    show();
    await button();
    routes[CHECKOUT] = checkout({
      price: "52.00",
      commissionAmount: "1.04",
      networkQuotes: [quote("ETHEREUM", "53.04")],
    });
    await press();
    const box = await screen.findByTestId("terms-changed");
    expect(box).toHaveTextContent("Satıcı fiyatı değiştirdi: 50.00 → 52.00 USDT.");
    expect(box).toHaveTextContent("Yeni toplam 53.04 USDT (önceki 51.00 USDT).");
    expect(screen.getByTestId("order-total")).toHaveTextContent("53.04 USDT");
    expect(screen.getByRole("link", { name: "Vazgeç" })).toHaveAttribute(
      "href",
      "/tr/market/items/ak-47-redline",
    );
    expect(orders()).toHaveLength(1);
    routes["/market/orders"] = PLACED;
    await press("Yeni fiyatla sipariş ver");
    await waitFor(() => expect(nav.replace).toHaveBeenCalled());
    const [first, second] = orders();
    expect(second).toMatchObject({ expectedPrice: "52.00", expectedTotal: "53.04" });
    expect(second.clientRequestId).not.toBe(first.clientRequestId);
  });

  it.each([
    ["is still awaited", () => new Promise(() => {})],
    ["fails", new TypeError("network")],
    ["is refused for a while", refuse("RATE_LIMIT_EXCEEDED", { retryAfterSeconds: 5 }, 429)],
  ])("old and new amounts stay when reading the page again %s", async (_, again) => {
    routes["/market/orders"] = refuse("ORDER_TOTAL_CHANGED", {
      price: "52.00",
      commissionRate: 0.02,
      commissionAmount: "1.04",
      networkFeeAmount: "0.00",
      totalAmount: "53.04",
    });
    show();
    await button();
    routes[CHECKOUT] = again;
    await press();
    await screen.findByTestId("terms-changed");
    await act(async () => {});
    expect(screen.getByTestId("terms-changed")).toHaveTextContent(
      "Yeni toplam 53.04 USDT (önceki 51.00 USDT).",
    );
    expect(screen.getByTestId("order-total")).toHaveTextContent("53.04 USDT");
  });

  it("a changed fee or commission names its line", async () => {
    routes["/market/orders"] = refuse("ORDER_TOTAL_CHANGED", {
      price: "50.00",
      commissionRate: 0.03,
      commissionAmount: "1.50",
      networkFeeAmount: "0.40",
      totalAmount: "51.90",
    });
    show();
    await button();
    routes[CHECKOUT] = checkout({
      commissionRate: 0.03,
      commissionAmount: "1.50",
      networkQuotes: [quote("ETHEREUM", "51.90", { networkFeeAmount: "0.40" })],
    });
    await press();
    const box = await screen.findByTestId("terms-changed");
    expect(box).toHaveTextContent("Komisyon değişti: %2 → %3.");
    expect(box).toHaveTextContent("Ağ ücreti değişti: 0.00 → 0.40 USDT.");
    expect(box).not.toHaveTextContent("Satıcı fiyatı değiştirdi");
    expect(await button("Yeni toplamla sipariş ver")).toBeVisible();
  });

  it("a refusal keeps the id of the same agreement", async () => {
    routes["/market/orders"] = refuse("STEAM_UNAVAILABLE", null, 503);
    show();
    await press();
    expect(await screen.findByTestId("refusal")).toHaveTextContent(
      "Hesabın Steam üzerinden doğrulanamadı. Bu geçici, biraz sonra yeniden dene. Sipariş oluşmadı.",
    );
    await press();
    await waitFor(() => expect(orders()).toHaveLength(2));
    expect(orders()[1].clientRequestId).toBe(orders()[0].clientRequestId);
  });

  it("MARKET_BUSY keeps the button closed for the time it gives", async () => {
    routes["/market/orders"] = refuse("MARKET_BUSY", { retryAfterSeconds: 5 }, 503);
    show();
    await button();
    vi.useFakeTimers({ shouldAdvanceTime: true });
    await press();
    expect(await screen.findByTestId("refusal")).toHaveTextContent(
      /yoğunluk var, \d sn sonra yeniden dene\. Siparişin oluşup oluşmadığını şu an bilemiyoruz\. Yeniden denemen ikinci sipariş açmaz\.$/,
    );
    expect(text()).not.toContain("Sipariş oluşmadı");
    expect(await button()).toBeDisabled();
    await act(() => vi.advanceTimersByTimeAsync(6_000));
    expect(await button()).toBeEnabled();
    expect(orders()).toHaveLength(1);
  });

  it("no amount, address or link is stored with anything but the attempt", async () => {
    show();
    await press();
    await waitFor(() => expect(nav.replace).toHaveBeenCalled());
    const all = JSON.stringify([{ ...localStorage }, { ...sessionStorage }]);
    expect(all).toContain(ORDER);
    expect(all).not.toMatch(/0x5aAe|steamcommunity|SeCrEt|Redline/i);
    expect(stored()).toHaveLength(1);
  });

  it("the listing can be bought again after the order ended: a new agreement", async () => {
    show();
    await press();
    await waitFor(() => expect(nav.replace).toHaveBeenCalledTimes(1));
    await act(() => new Promise((resolve) => setTimeout(resolve, 5)));
    reload();
    await press();
    await waitFor(() => expect(orders()).toHaveLength(2));
    expect(orders()[1].clientRequestId).not.toBe(orders()[0].clientRequestId);
  });
});

/** The screen shows one agreement and it is the one that goes out. */
function expectLockedTo(network: string, total: string, fee: string) {
  expect(screen.queryAllByRole("radio").filter((r) => !(r as HTMLInputElement).disabled)).toEqual(
    [],
  );
  expect(screen.getByTestId("network-text")).toHaveTextContent(`${network} — ${total} USDT`);
  expect(screen.getByTestId("order-total")).toHaveTextContent(`${total} USDT`);
  expect(screen.getByTestId("order-summary")).toHaveTextContent(`Ağ ücreti${fee}`);
  expect(screen.queryByTestId("terms-changed")).toBeNull();
  expect(screen.queryByRole("link", { name: "Değiştir" })).toBeNull();
}

describe("a request without an answer holds the page (⚠ PARA)", () => {
  const onTron = async () => {
    routes[CHECKOUT] = checkout({ networkQuotes: BOTH });
    show();
    fireEvent.click(await screen.findByRole("radio", { name: /TRON/ }));
  };

  it("while it is on its way", async () => {
    routes["/market/orders"] = () => new Promise(() => {});
    await onTron();
    await press();
    await screen.findByText("Eşyanın satıcıda olduğuna bakılıyor…");
    expectLockedTo("TRON (TRC-20)", "53.10", "2.10");
  });

  it("while it is being checked, also when the page is read again", async () => {
    let times = 0;
    routes["/market/orders"] = () =>
      ++times === 1 ? new TypeError("network") : new Promise(() => {});
    await onTron();
    await press();
    await screen.findByTestId("checking");
    expectLockedTo("TRON (TRC-20)", "53.10", "2.10");
    routes[CHECKOUT] = checkout();
    await readAgain();
    expectLockedTo("TRON (TRC-20)", "53.10", "2.10");
  });

  it("when the result is unknown: what is shown is what is sent", async () => {
    await onTron();
    await leaveOpen();
    expectLockedTo("TRON (TRC-20)", "53.10", "2.10");
    await press("Yeniden dene");
    await waitFor(() => expect(nav.replace).toHaveBeenCalled());
    expect(new Set(orders().map((o) => JSON.stringify(o))).size).toBe(1);
  });

  it("after a reload, though the amounts are others now and its network is closed", async () => {
    await onTron();
    await leaveOpen();
    sessionStorage.setItem("sk_market_network", `${LISTING} ETHEREUM`);
    routes[CHECKOUT] = checkout({ price: "70.00", networkQuotes: [quote("ETHEREUM", "71.00")] });
    reload();
    expect(await screen.findByText(/Yeniden basman ikinci sipariş açmaz/)).toBeVisible();
    expectLockedTo("TRON (TRC-20)", "53.10", "2.10");
    expect(screen.getByTestId("order-summary")).toHaveTextContent("Eşya fiyatı50.00");
    expect(text()).not.toContain("Ağı seçince görünür");
    const before = orders()[0];
    await press();
    await waitFor(() => expect(nav.replace).toHaveBeenCalled());
    expect(orders().at(-1)).toEqual(before);
    expect(before).toMatchObject({ network: "TRON", expectedTotal: "53.10" });
  });

  it("after a reload, though the buyer is blocked by now: it can still be asked for", async () => {
    await onTron();
    await leaveOpen();
    routes[CHECKOUT] = checkout({
      networkQuotes: BOTH,
      blockers: [{ code: "ACCOUNT_FLAGGED", details: null }],
    });
    reload();
    await press();
    await waitFor(() => expect(nav.replace).toHaveBeenCalled());
  });

  it("the trade link and the address cannot be written then", async () => {
    await onTron();
    await leaveOpen();
    routes[CHECKOUT] = checkout({
      hasTradeUrl: false,
      networkQuotes: [quote("TRON", "53.10", { hasRefundAddress: false })],
    });
    routes["/users/me"] = { ...PROFILE, wallets: [] };
    reload();
    expect(await screen.findByLabelText("Takas bağlantını yapıştır")).toBeDisabled();
    const address = await screen.findByLabelText(/TRON \(TRC-20\)/, { selector: "input" });
    expect(address).toBeDisabled();
    expect(screen.getByRole("button", { name: "Kaydet" })).toBeDisabled();
  });

  it("sent in another tab: this one shows that request and sends no other", async () => {
    await onTron();
    await leaveOpen();
    const open = localStorage.getItem(ATTEMPTS_STORAGE_KEY)!;
    const sent = orders().length;
    localStorage.clear();
    reload();
    fireEvent.click(await screen.findByRole("radio", { name: /Ethereum/ }));
    await waitFor(async () => expect(await button()).toBeEnabled());
    // The press is faster than the news of the other tab.
    localStorage.setItem(ATTEMPTS_STORAGE_KEY, open);
    fireEvent.click(await button());
    await act(async () => {});
    expect(orders()).toHaveLength(sent);
    act(() => void window.dispatchEvent(new StorageEvent("storage", { key: null })));
    expectLockedTo("TRON (TRC-20)", "53.10", "2.10");
    await press();
    await waitFor(() => expect(nav.replace).toHaveBeenCalled());
    expect(orders().at(-1)).toEqual(orders()[0]);
  });

  it("sent in another tab, refused here: the page stays on that network", async () => {
    await onTron();
    await leaveOpen();
    const open = localStorage.getItem(ATTEMPTS_STORAGE_KEY)!;
    localStorage.clear();
    reload();
    fireEvent.click(await screen.findByRole("radio", { name: /Ethereum/ }));
    localStorage.setItem(ATTEMPTS_STORAGE_KEY, open);
    act(() => void window.dispatchEvent(new StorageEvent("storage", { key: null })));
    routes["/market/orders"] = refuse("STEAM_UNAVAILABLE", null, 503);
    await press();
    expect(await screen.findByTestId("refusal")).toHaveTextContent("Sipariş oluşmadı.");
    expect(screen.getByRole("radio", { name: /TRON/ })).toBeChecked();
    expect(screen.getByTestId("order-total")).toHaveTextContent("53.10 USDT");
  });

  it("another tab hears 'no' while this one still waits: held until this answer comes", async () => {
    await onTron();
    routes["/market/orders"] = new TypeError("network");
    vi.useFakeTimers({ shouldAdvanceTime: true });
    await press();
    await screen.findByTestId("checking");
    const now = JSON.parse(localStorage.getItem(ATTEMPTS_STORAGE_KEY)!);
    localStorage.setItem(
      ATTEMPTS_STORAGE_KEY,
      JSON.stringify([{ ...now[0], state: "refused", at: now[0].at + 1 }]),
    );
    act(() => void window.dispatchEvent(new StorageEvent("storage", { key: null })));
    expectLockedTo("TRON (TRC-20)", "53.10", "2.10");
    await act(() => vi.advanceTimersByTimeAsync(10_000));
    await screen.findByTestId("unresolved");
    expect(stored().map((a) => a.state)).toEqual(["sent"]);
  });

  it("the backend's 'no' lets go, with the amounts that were agreed to beside the new ones", async () => {
    await onTron();
    await leaveOpen();
    const now = { price: "60.00", commissionAmount: "1.20" };
    routes[CHECKOUT] = checkout({
      ...now,
      networkQuotes: [quote("TRON", "63.30"), quote("ETHEREUM", "61.20")],
    });
    reload();
    routes["/market/orders"] = refuse("ORDER_TOTAL_CHANGED", {
      ...now,
      commissionRate: 0.02,
      networkFeeAmount: "2.10",
      totalAmount: "63.30",
    });
    await press();
    expect(await screen.findByTestId("terms-changed")).toHaveTextContent(
      "Yeni toplam 63.30 USDT (önceki 53.10 USDT).",
    );
    expect(await screen.findByRole("radio", { name: /TRON/ })).toBeChecked();
    expect(screen.getByRole("radio", { name: /Ethereum/ })).toBeEnabled();
  });
});

describe("only the backend's 'no' ends the uncertainty (⚠ PARA)", () => {
  const ANSWERS: [string, unknown][] = [
    ["RATE_LIMIT_EXCEEDED", refuse("RATE_LIMIT_EXCEEDED", null, 429)],
    ["MARKETPLACE_CLOSED", refuse("MARKETPLACE_CLOSED", null, 503)],
    ["ACCOUNT_SUSPENDED", refuse("ACCOUNT_SUSPENDED", null, 403)],
    ["VALIDATION_ERROR", refuse("VALIDATION_ERROR", null, 400)],
    ["MARKET_BUSY", refuse("MARKET_BUSY", null, 503)],
    ["ORDER_REQUEST_IN_PROGRESS", refuse("ORDER_REQUEST_IN_PROGRESS")],
    ["an unknown code", refuse("SOMETHING_NEW", null, 422)],
    ["a 5xx", refuse("INTERNAL_ERROR", null, 500)],
    ["a 5xx without a body", new Error("502")],
    ["no connection", new TypeError("network")],
  ];
  /** The first answer, whose wait is over. */
  const BUSY = refuse("MARKET_BUSY", { retryAfterSeconds: 1 }, 503);
  async function busyOnce() {
    routes["/market/orders"] = BUSY;
    show();
    await button();
    vi.useFakeTimers({ shouldAdvanceTime: true });
    await press();
    await screen.findByTestId("refusal");
    await act(() => vi.advanceTimersByTimeAsync(2_000));
  }
  async function expectStillOpen() {
    await act(() => vi.advanceTimersByTimeAsync(60_000));
    vi.useRealTimers();
    expect(await screen.findByTestId("unresolved")).toBeVisible();
    expect(text()).not.toContain("Sipariş oluşmadı");
    expect(screen.queryByTestId("market-closed")).toBeNull();
    // Now the offer is off sale, which may be this very order's doing.
    routes[CHECKOUT] = refuse("LISTING_TAKEN", { nextOffer: OFFER });
    reload();
    expect(await button("Sonucu denetle")).toBeVisible();
    expect(screen.queryByTestId("next-offer")).toBeNull();
    expect(text()).not.toContain("başkası aldı");
    routes["/market/orders"] = PLACED;
    await press("Sonucu denetle");
    await waitFor(() => expect(nav.replace).toHaveBeenCalled());
    expect(new Set(orders().map((o) => o.clientRequestId)).size).toBe(1);
  }

  it.each(ANSWERS)("busy, then %s on the same page", async (_, answer) => {
    await busyOnce();
    routes["/market/orders"] = answer;
    await press();
    await expectStillOpen();
  });

  it.each(ANSWERS)("busy, a reload, then %s", async (_, answer) => {
    await busyOnce();
    reload();
    routes["/market/orders"] = answer;
    await press();
    await expectStillOpen();
  });

  it.each(ANSWERS)("busy in another tab, then %s in this one", async (_, answer) => {
    await busyOnce();
    const open = localStorage.getItem(ATTEMPTS_STORAGE_KEY)!;
    localStorage.clear();
    reload();
    await button();
    localStorage.setItem(ATTEMPTS_STORAGE_KEY, open);
    act(() => void window.dispatchEvent(new StorageEvent("storage", { key: null })));
    routes["/market/orders"] = answer;
    await press();
    await expectStillOpen();
  });

  it("busy, then the listing leaves the page: the request is checked first", async () => {
    await busyOnce();
    vi.useRealTimers();
    routes[CHECKOUT] = refuse("LISTING_NOT_AVAILABLE", { nextOffer: OFFER });
    await readAgain();
    expect(await button("Sonucu denetle")).toBeVisible();
    expect(screen.queryByTestId("next-offer")).toBeNull();
    expect(text()).not.toContain("artık satışta değil");
  });

  it("busy, then LISTING_TAKEN: that is a 'no', and the next offer comes", async () => {
    await busyOnce();
    vi.useRealTimers();
    routes["/market/orders"] = refuse("LISTING_TAKEN", { nextOffer: OFFER });
    await press();
    expect(await screen.findByTestId("next-offer")).toBeVisible();
    expect(stored().map((a) => a.state)).toEqual(["refused"]);
  });

  it("a request that never reached the order is no reason to hold the page", async () => {
    routes[CHECKOUT] = checkout({ networkQuotes: BOTH });
    routes["/market/orders"] = refuse("RATE_LIMIT_EXCEEDED", { retryAfterSeconds: 1 }, 429);
    show();
    fireEvent.click(await screen.findByRole("radio", { name: /TRON/ }));
    await press();
    expect(await screen.findByTestId("refusal")).toHaveTextContent("Sipariş oluşmadı.");
    expect(screen.getByRole("radio", { name: /Ethereum/ })).toBeEnabled();
  });
});

describe("the wait", () => {
  const WAIT = refuse("RATE_LIMIT_EXCEEDED", { retryAfterSeconds: 40 }, 429);
  const waitsOn = async () => {
    expect(screen.queryByTestId("refusal")).toBeNull();
    expect(screen.getByTestId("order-bar")).toHaveTextContent(
      /\d+ sn sonra yeniden deneyebilirsin/,
    );
    fireEvent.click(await button());
    await act(async () => {});
    expect(orders()).toHaveLength(1);
    expect(await button()).toBeDisabled();
  };

  it("outlives another network, and ends by itself", async () => {
    routes[CHECKOUT] = checkout({ networkQuotes: BOTH });
    routes["/market/orders"] = WAIT;
    show();
    fireEvent.click(await screen.findByRole("radio", { name: /TRON/ }));
    vi.useFakeTimers({ shouldAdvanceTime: true });
    await press();
    await screen.findByTestId("refusal");
    fireEvent.click(screen.getByRole("radio", { name: /Ethereum/ }));
    await waitsOn();
    await readAgain();
    await waitsOn();
    await act(() => vi.advanceTimersByTimeAsync(41_000));
    expect(await button()).toBeEnabled();
    expect(screen.getByTestId("order-bar")).not.toHaveTextContent("yeniden deneyebilirsin");
  });

  it("outlives a saved address", async () => {
    const noTron = quote("TRON", "53.10", { hasRefundAddress: false });
    routes[CHECKOUT] = checkout({ networkQuotes: [quote("ETHEREUM", "51.00"), noTron] });
    routes["/users/me"] = { ...PROFILE, wallets: [] };
    routes["/users/me/wallet/refund"] = {};
    routes["/market/orders"] = WAIT;
    show();
    fireEvent.click(await screen.findByRole("radio", { name: /Ethereum/ }));
    await press();
    await screen.findByTestId("refusal");
    fireEvent.click(screen.getByRole("radio", { name: /TRON/ }));
    const field = await screen.findByLabelText(/TRON \(TRC-20\)/, { selector: "input[type=text]" });
    fireEvent.change(field, { target: { value: "TJRabPrwbZy45sbavfcjinPJC18kjpRTv8" } });
    fireEvent.submit(field.closest("form")!);
    routes[CHECKOUT] = checkout({ networkQuotes: BOTH });
    fireEvent.click(document.querySelector('[data-track="WALLET_ADDRESS_CONFIRM"]')!);
    await waitFor(() =>
      expect(
        screen.queryByLabelText(/TRON \(TRC-20\)/, { selector: "input[type=text]" }),
      ).toBeNull(),
    );
    await waitsOn();
  });

  it("outlives a saved trade link", async () => {
    let times = 0;
    routes["/market/orders"] = () =>
      ++times === 1 ? refuse("BUYER_TRADE_URL_MISSING", { retryAfterSeconds: 40 }, 422) : PLACED;
    routes["/users/me/settings/steam/trade-url"] = { tradeUrl: TRADE_URL };
    show();
    await press();
    fireEvent.change(await screen.findByLabelText("Takas bağlantını yapıştır"), {
      target: { value: TRADE_URL },
    });
    fireEvent.click(screen.getByRole("button", { name: "Kaydet" }));
    await waitFor(() => expect(screen.queryByLabelText("Takas bağlantını yapıştır")).toBeNull());
    await waitsOn();
  });

  it("holds the check when the offer is off sale", async () => {
    routes["/market/orders"] = refuse("MARKET_BUSY", { retryAfterSeconds: 30 }, 503);
    show();
    await press();
    await screen.findByTestId("refusal");
    routes[CHECKOUT] = refuse("LISTING_NOT_AVAILABLE", { nextOffer: OFFER });
    await readAgain();
    expect(await button("Sonucu denetle")).toBeDisabled();
    expect(screen.getByTestId("request-line")).toHaveTextContent("Ethereum (ERC-20) — 51.00 USDT");
    expect(text()).toMatch(/\d+ sn sonra yeniden deneyebilirsin/);
  });

  it("holds the check of an unanswered request too", async () => {
    let times = 0;
    routes["/market/orders"] = () => (++times === 1 ? new TypeError("x") : WAIT);
    show();
    await button();
    vi.useFakeTimers({ shouldAdvanceTime: true });
    await press();
    await act(() => vi.advanceTimersByTimeAsync(3_000));
    const box = await screen.findByTestId("unresolved");
    expect(box).toHaveTextContent(/\d+ sn sonra yeniden deneyebilirsin/);
    expect(within(box).getByRole("button", { name: "Yeniden dene" })).toBeDisabled();
    routes[CHECKOUT] = refuse("LISTING_NOT_AVAILABLE", { nextOffer: OFFER });
    await readAgain();
    await act(() => vi.advanceTimersByTimeAsync(41_000));
    expect(within(await screen.findByTestId("unresolved")).getByRole("button")).toBeEnabled();
  });
});

describe("the offer is gone", () => {
  it.each([
    ["LISTING_TAKEN", "Bu eşyayı az önce başkası aldı."],
    ["LISTING_NOT_AVAILABLE", "Bu teklif artık satışta değil."],
  ])("%s: the next offer is a link, never an order", async (code, sentence) => {
    routes["/market/orders"] = refuse(code, { nextOffer: OFFER });
    show();
    await press();
    expect(await screen.findByText(sentence)).toBeVisible();
    const card = screen.getByTestId("next-offer");
    expect(card).toHaveTextContent("52.00 USDT");
    expect(card).toHaveTextContent("53.04 USDT");
    expect(card).toHaveTextContent("+2.00 USDT");
    expect(card).toHaveTextContent("Aşınma 0.2000");
    const open = within(card).getByRole("link", { name: "Bu teklife bak" });
    expect(open).toHaveAttribute("href", `/tr/market/checkout/${OTHER}`);
    expect(within(card).queryByRole("button")).toBeNull();
    fireEvent.click(open);
    await act(async () => {});
    expect(orders()).toHaveLength(1);
    expect(orders()[0].listingId).toBe(LISTING);
    expect(nav.push).not.toHaveBeenCalled();
    expect(nav.replace).not.toHaveBeenCalled();
  });

  it("the next offer's own page does not order by itself either", async () => {
    routes[`/market/listings/${OTHER}/checkout`] = checkout({
      listing: { ...checkout().listing, listingId: OTHER },
    });
    show(undefined, OTHER);
    await button();
    await act(async () => {});
    expect(orders()).toHaveLength(0);
  });

  it("nobody else sells it", async () => {
    routes[CHECKOUT] = refuse("LISTING_NOT_AVAILABLE", { nextOffer: null });
    show();
    expect(await screen.findByText("Bu ürünü şu an başka satan yok.")).toBeVisible();
    expect(screen.getByRole("link", { name: "Pazar yerine dön" })).toHaveAttribute(
      "href",
      "/tr/market",
    );
  });

  it("gone because of the buyer's own order: that order, not another offer", async () => {
    show();
    await press();
    await waitFor(() => expect(nav.replace).toHaveBeenCalled());
    routes[CHECKOUT] = refuse("LISTING_NOT_AVAILABLE", { nextOffer: OFFER });
    reload();
    expect(await screen.findByRole("link", { name: "Siparişe git" })).toHaveAttribute(
      "href",
      `/tr/market/orders/${ORDER}`,
    );
    expect(screen.queryByTestId("next-offer")).toBeNull();
  });

  it("gone after an unanswered request: it is checked first, with the same id", async () => {
    routes["/market/orders"] = new TypeError("network");
    show();
    await button();
    vi.useFakeTimers({ shouldAdvanceTime: true });
    await press();
    await act(() => vi.advanceTimersByTimeAsync(10_000));
    vi.useRealTimers();
    routes[CHECKOUT] = refuse("LISTING_NOT_AVAILABLE", { nextOffer: OFFER });
    reload();
    const check = await button("Sonucu denetle");
    expect(screen.queryByTestId("next-offer")).toBeNull();
    const before = orders().length;
    await act(async () => {});
    expect(orders()).toHaveLength(before);
    routes["/market/orders"] = PLACED;
    fireEvent.click(check);
    await waitFor(() => expect(nav.replace).toHaveBeenCalled());
    expect(new Set(orders().map((o) => o.clientRequestId)).size).toBe(1);
  });
});

describe("refusals and blockers", () => {
  it("own listing", async () => {
    routes[CHECKOUT] = refuse("OWN_LISTING", null, 422);
    show();
    expect(await screen.findByText("Kendi ilanını satın alamazsın.")).toBeVisible();
    expect(screen.queryByRole("button", { name: "Siparişi ver" })).toBeNull();
  });

  it("no such listing", async () => {
    routes[CHECKOUT] = refuse("LISTING_NOT_FOUND", null, 404);
    show();
    expect(await screen.findByTestId("market-not-found")).toHaveTextContent("Bu ilan bulunamadı");
    expect(screen.getByRole("link", { name: "Pazar yerine dön" })).toBeVisible();
  });

  it("the page could not be loaded: try again keeps the network", async () => {
    sessionStorage.setItem("sk_market_network", `${LISTING} TRON`);
    routes[CHECKOUT] = new TypeError("x");
    show();
    const again = await button("Tekrar Dene");
    routes[CHECKOUT] = checkout({ networkQuotes: BOTH });
    fireEvent.click(again);
    expect(await screen.findByRole("radio", { name: /TRON/ })).toBeChecked();
  });

  it.each([
    [
      "BUYER_MARKET_BANNED",
      { bannedUntil: "2099-01-01T00:00:00Z" },
      /Özel satış işlemlerin etkilenmez/,
    ],
    ["OPEN_ORDER_LIMIT_REACHED", { limit: 3 }, /Ödemediğin 3 açık siparişin var/],
    ["ORDER_PENDING_WITH_SELLER", { orderId: ORDER }, /Bu satıcıda onay bekleyen siparişin var/],
    ["BUY_ATTEMPT_LIMIT_REACHED", { retryAfterSeconds: 3600 }, /Çok fazla deneme yaptın/],
    ["ACCOUNT_FLAGGED", null, /Hesabın incelemede/],
    ["STEAM_ACCOUNT_TOO_NEW", { remainingDays: 4 }, /4 gün sonra/],
    ["SOMETHING_NEW", null, /Şu an sipariş veremezsin/],
  ])("blocker %s is written and closes the button", async (code, details, sentence) => {
    routes[CHECKOUT] = checkout({ blockers: [{ code, details }] });
    show();
    expect(await screen.findByText(sentence)).toBeVisible();
    await waitFor(() => expect(screen.getByTestId("order-total")).toHaveTextContent("51.00"));
    expect(await button()).toBeDisabled();
    if (code === "ORDER_PENDING_WITH_SELLER")
      expect(screen.getByRole("link", { name: "Siparişe git" })).toHaveAttribute(
        "href",
        `/tr/market/orders/${ORDER}`,
      );
  });

  it.each([
    "MOBILE_AUTHENTICATOR_REQUIRED",
    "STEAM_ACCOUNT_LIMITED",
    "SANCTIONS_MATCH",
    "RATE_LIMIT_EXCEEDED",
    "VALIDATION_ERROR",
    "REQUEST_ID_REUSED",
  ] as const)("%s at the press is written beside the button", async (code) => {
    routes["/market/orders"] = refuse(code);
    show();
    await press();
    const start = messages.marketCheckout.refusal[code].split("<time>")[0].trim();
    expect(await screen.findByTestId("refusal")).toHaveTextContent(start);
  });

  it("the chosen network closed: which one, and those that are left", async () => {
    routes[CHECKOUT] = checkout({ networkQuotes: BOTH });
    routes["/market/orders"] = refuse("NETWORK_NOT_SELLABLE", {
      network: "TRON",
      sellableNetworks: ["ETHEREUM"],
    });
    show();
    fireEvent.click(await screen.findByRole("radio", { name: /TRON/ }));
    routes[CHECKOUT] = checkout();
    await press();
    expect(await screen.findByText("TRON (TRC-20) şu an yeni siparişe kapalı.")).toBeVisible();
    // The only one left is offered, not taken: its total was never agreed to.
    const left = await screen.findByRole("radio", { name: /Ethereum/ });
    expect(left).not.toBeChecked();
    expect(screen.getByTestId("order-total")).toHaveTextContent("–");
    await press();
    expect(orders()).toHaveLength(1);
    fireEvent.click(left);
    expect(screen.getByTestId("order-total")).toHaveTextContent("51.00 USDT");
    routes["/market/orders"] = PLACED;
    await press();
    await waitFor(() => expect(nav.replace).toHaveBeenCalled());
    expect(orders()[1]).toMatchObject({ network: "ETHEREUM", expectedTotal: "51.00" });
  });

  it("the chosen network is gone when the page is read again: nothing is chosen instead", async () => {
    routes[CHECKOUT] = checkout({ networkQuotes: BOTH });
    show();
    fireEvent.click(await screen.findByRole("radio", { name: /TRON/ }));
    routes[CHECKOUT] = checkout();
    await readAgain();
    expect(await screen.findByText(/TRON \(TRC-20\) şu an yeni siparişe kapalı/)).toBeVisible();
    expect(screen.getByTestId("order-total")).toHaveTextContent("–");
    await press();
    expect(await screen.findByText(/Önce ağı seç/)).toBeVisible();
    expect(orders()).toHaveLength(0);
  });

  it("the amount changed when the page is read again: asked again before it is sent", async () => {
    show();
    await button();
    routes[CHECKOUT] = checkout({ networkQuotes: [quote("ETHEREUM", "51.40")] });
    await readAgain();
    expect(await screen.findByTestId("terms-changed")).toHaveTextContent(
      "Yeni toplam 51.40 USDT (önceki 51.00 USDT).",
    );
    expect(screen.queryByRole("button", { name: "Siparişi ver" })).toBeNull();
    await press("Yeni toplamla sipariş ver");
    await waitFor(() => expect(orders()).toHaveLength(1));
    expect(orders()[0].expectedTotal).toBe("51.40");
  });

  const REFUND = "İade adresin, Ethereum (ERC-20)";
  it.each([
    ["NETWORK_MIN_AMOUNT_NOT_MET", "Ağ", "Bu fiyatta Ethereum (ERC-20) kullanılamaz."],
    ["BUYER_REFUND_ADDRESS_MISSING", REFUND, "Bu ağda iade adresin yok."],
    ["INVALID_WALLET_ADDRESS", REFUND, "Kayıtlı iade adresin geçerli değil."],
    ["WALLET_CHANGE_COOLDOWN_ACTIVE", REFUND, "İade adresini yeni değiştirdin."],
  ])("%s is written beside its field, not beside the button", async (code, field, start) => {
    const details = {
      availableAt: new Date(Date.now() + 3 * 3_600_000).toISOString(),
      network: "ETHEREUM",
    };
    routes["/market/orders"] = refuse(code, details, 422);
    show();
    await press();
    const box = screen.getByRole("group", { name: field });
    await waitFor(() => expect(box).toHaveTextContent(start));
    expect(within(box).getByRole("alert")).toHaveTextContent(start);
    expect(screen.getByTestId("order-bar")).not.toHaveTextContent(start);
    expect(text()).not.toContain("<time>");
  });
});

describe("delivery and refund", () => {
  it("a missing trade link is asked for and saved with U17", async () => {
    routes[CHECKOUT] = checkout({ hasTradeUrl: false });
    routes["/users/me/settings/steam/trade-url"] = {
      tradeUrl: TRADE_URL,
      mobileAuthenticatorActive: true,
      setupGuideUrl: null,
    };
    show();
    await press();
    expect(document.activeElement).toHaveAccessibleName("Steam takas bağlantın");
    const field = screen.getByLabelText("Takas bağlantını yapıştır");
    expect(field).toHaveAccessibleDescription(/Sipariş için takas bağlantını yaz ve kaydet/);
    const save = screen.getByRole("button", { name: "Kaydet" });
    fireEvent.change(field, { target: { value: TRADE_URL.replace("12345", "99") } });
    fireEvent.click(save);
    expect(await screen.findByText(/başka bir hesabın/)).toBeVisible();
    expect(calls("/users/me/settings/steam/trade-url")).toHaveLength(0);
    fireEvent.change(field, { target: { value: TRADE_URL } });
    routes[CHECKOUT] = checkout();
    fireEvent.click(save);
    await waitFor(() => expect(screen.queryByLabelText("Takas bağlantını yapıştır")).toBeNull());
    expect(calls("/users/me/settings/steam/trade-url")).toEqual([{ tradeUrl: TRADE_URL }]);
  });

  it("a saved link that is no longer valid is asked for again", async () => {
    routes["/market/orders"] = refuse("BUYER_TRADE_URL_MISSING", null, 422);
    show();
    await press();
    expect(await screen.findByLabelText("Takas bağlantını yapıştır")).toHaveAccessibleDescription(
      /artık geçerli değil/,
    );
  });

  it("no address anywhere: added here without Steam", async () => {
    const none = quote("ETHEREUM", "51.00", { hasRefundAddress: false });
    routes[CHECKOUT] = checkout({ networkQuotes: [none] });
    routes["/users/me"] = { ...PROFILE, wallets: [] };
    routes["/users/me/wallet/refund"] = { activeTransactionsUsingOldAddress: 0 };
    show();
    const field = await screen.findByLabelText(/Ethereum \(ERC-20\)/, { selector: "input" });
    expect(screen.queryByTestId("new-address-wait")).toBeNull();
    await press();
    expect(await screen.findByText(/bu ağda iade adresi gerekiyor/)).toBeVisible();
    expect(orders()).toHaveLength(0);
    fireEvent.change(field, { target: { value: ADDRESS } });
    fireEvent.submit(field.closest("form")!);
    routes[CHECKOUT] = checkout();
    fireEvent.click(document.querySelector('[data-track="WALLET_ADDRESS_CONFIRM"]')!);
    await waitFor(() => expect(calls("/users/me/wallet/refund")).toHaveLength(1));
    expect(calls("/users/me/wallet/refund")[0]).toEqual({
      walletAddress: ADDRESS,
      network: "ETHEREUM",
    });
    await waitFor(() => expect(screen.queryByText(/iade adresi gerekiyor/)).toBeNull());
  });

  it.each([
    ["it is there", true],
    ["it is not there", false],
  ])("the answer to saving an address is lost: looked up again, and %s", async (_, isSaved) => {
    const none = quote("ETHEREUM", "51.00", { hasRefundAddress: false });
    routes[CHECKOUT] = checkout({ networkQuotes: [none] });
    routes["/users/me"] = { ...PROFILE, wallets: [] };
    routes["/users/me/wallet/refund"] = new TypeError("network");
    show();
    const field = await screen.findByLabelText(/Ethereum \(ERC-20\)/, { selector: "input" });
    fireEvent.change(field, { target: { value: ADDRESS } });
    fireEvent.submit(field.closest("form")!);
    if (isSaved) {
      routes[CHECKOUT] = checkout();
      routes["/users/me"] = PROFILE;
    }
    fireEvent.click(document.querySelector('[data-track="WALLET_ADDRESS_CONFIRM"]')!);
    expect(
      await screen.findByText(
        isSaved ? "0x5aAe...eAed" : /Kaydedilip kaydedilmediğini öğrenemedik/,
      ),
    ).toBeVisible();
    expect(text()).not.toContain("Kaydedilemedi.");
  });

  it("the answer to saving the trade link is lost: looked up again", async () => {
    routes[CHECKOUT] = checkout({ hasTradeUrl: false });
    routes["/users/me/settings/steam/trade-url"] = new TypeError("network");
    show();
    const field = await screen.findByLabelText("Takas bağlantını yapıştır");
    fireEvent.change(field, { target: { value: TRADE_URL } });
    fireEvent.click(screen.getByRole("button", { name: "Kaydet" }));
    expect(await screen.findByText(/Kaydedilip kaydedilmediğini öğrenemedik/)).toBeVisible();
    routes[CHECKOUT] = checkout();
    fireEvent.click(screen.getByRole("button", { name: "Kaydet" }));
    await waitFor(() => expect(screen.queryByLabelText("Takas bağlantını yapıştır")).toBeNull());
  });

  it("an address on another network: the wait is told before anything can be typed", async () => {
    routes[CHECKOUT] = checkout({
      networkQuotes: [
        quote("TRON", "53.10", { hasRefundAddress: false, newAddressCooldownHours: 24 }),
      ],
    });
    routes["/auth/steam/re-verify"] = new TypeError("stay here");
    show();
    expect(await screen.findByTestId("new-address-wait")).toHaveTextContent(
      "güvenlik için 24 saat bu ağda sipariş veremezsin",
    );
    expect(screen.queryByLabelText(/TRON \(TRC-20\)/, { selector: "input" })).toBeNull();
    const ask = screen.getByRole("button", { name: "Steam ile onayla ve adres ekle" });
    // 05 §12.12: the network chosen on the marketplace is not recorded.
    expect(ask.getAttribute("data-track")).toBe("WALLET_CHANGE_START");
    expect(ask.getAttribute("data-track-detail") ?? "").toBe("");
    fireEvent.click(ask);
    await waitFor(() => expect(calls("/auth/steam/re-verify")).toHaveLength(1));
    expect(calls("/auth/steam/re-verify")[0]).toEqual({
      purpose: "wallet_change",
      returnUrl: `/tr/market/checkout/${LISTING}?walletNetwork=TRON`,
    });
  });

  it("back from Steam: the field opens, the approval leaves the address and goes along", async () => {
    window.history.replaceState(
      null,
      "",
      "/tr/market/checkout/x?walletNetwork=TRON&reAuthToken=tok",
    );
    const quotes = [
      quote("TRON", "53.10", { hasRefundAddress: false, newAddressCooldownHours: 24 }),
      quote("ETHEREUM", "51.00"),
    ];
    routes[CHECKOUT] = checkout({ networkQuotes: quotes });
    routes["/users/me/wallet/refund"] = {};
    show();
    const field = await screen.findByLabelText(/TRON \(TRC-20\)/, { selector: "input[type=text]" });
    expect(screen.getByTestId("new-address-wait")).toBeVisible();
    expect(window.location.search).toBe("");
    fireEvent.change(field, { target: { value: "TJRabPrwbZy45sbavfcjinPJC18kjpRTv8" } });
    fireEvent.submit(field.closest("form")!);
    const until = new Date(Date.now() + 24 * 3_600_000).toISOString();
    routes[CHECKOUT] = checkout({
      networkQuotes: [
        quote("TRON", "53.10", { hasRefundAddress: true, refundCooldownEndsAt: until }),
        quote("ETHEREUM", "51.00"),
      ],
    });
    fireEvent.click(document.querySelector('[data-track="WALLET_ADDRESS_CONFIRM"]')!);
    expect(await screen.findByTestId("refund-cooldown")).toHaveTextContent("24 saat");
    const call = api.apiClient.mock.calls.find(([p]) => p === "/users/me/wallet/refund")!;
    expect(JSON.stringify((call[1] as RequestInit).headers)).toContain("tok");
    expect(await button()).toBeDisabled();
    expect(JSON.stringify([{ ...localStorage }, { ...sessionStorage }])).not.toMatch(/tok|TJRab/);
  });
});

describe("who may see S28", () => {
  it("closed marketplace: nothing is asked for", () => {
    show({ kind: "closed" });
    expect(screen.getByTestId("market-closed")).toBeVisible();
    expect(api.apiClient).not.toHaveBeenCalled();
  });

  it("closed while the page is open", async () => {
    routes["/market/orders"] = refuse("MARKETPLACE_CLOSED", null, 503);
    show();
    await press();
    expect(await screen.findByTestId("market-closed")).toBeVisible();
  });

  it("signed out: sign in, nothing is asked for", () => {
    auth.isAuthenticated = false;
    show();
    expect(screen.getByText("Giriş yapman gerekiyor")).toBeVisible();
    expect(api.apiClient).not.toHaveBeenCalled();
  });

  it("suspended: S03d, whether the browser or the backend says so", async () => {
    auth.isSuspended = true;
    show();
    expect(screen.getByText(messages.auth.suspended.title)).toBeVisible();
    expect(api.apiClient).not.toHaveBeenCalled();
    cleanup();
    auth.isSuspended = false;
    routes[CHECKOUT] = refuse("ACCOUNT_SUSPENDED", null, 403);
    show();
    expect(await screen.findByText(messages.auth.suspended.title)).toBeVisible();
  });

  it("refused country: S03a; a signed-in visitor is asked for again", async () => {
    auth.isAuthenticated = false;
    show({ kind: "blocked" });
    expect(screen.getByText(messages.auth.geoBlock.title)).toBeVisible();
    expect(screen.queryByText("Satışa koy")).toBeNull();
    cleanup();
    auth.isAuthenticated = true;
    routes["/market/status"] = STATUS;
    show({ kind: "blocked" });
    expect(await button()).toBeVisible();
  });
});

describe("the order's page until T211", () => {
  const open = () =>
    render(
      <QueryClientProvider client={client}>
        <NextIntlClientProvider locale="tr" messages={messages}>
          <SiteStateProvider marketplaceOpen initialTheme="light">
            <MarketOrder orderId={ORDER} />
          </SiteStateProvider>
        </NextIntlClientProvider>
      </QueryClientProvider>,
    );

  it("says what was just ordered, and claims nothing about any other order", async () => {
    show();
    await press();
    await waitFor(() => expect(nav.replace).toHaveBeenCalled());
    cleanup();
    open();
    expect(screen.getByTestId("order-placeholder")).toHaveTextContent(
      /Siparişin verildi.*37 dakikası var.*SK-1 · AK-47 \| Redline · Ethereum \(ERC-20\) · 51.00 USDT/,
    );
    cleanup();
    client = new QueryClient();
    open();
    expect(screen.getByTestId("order-placeholder")).toHaveTextContent("henüz hazır değil");
  });
});
