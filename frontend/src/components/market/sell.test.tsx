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
import { SELL_DRAFT_STORAGE_KEY } from "@/lib/market/sellDraft";
import type { MarketAccess, MarketStatus } from "@/lib/market/types";
import { SiteStateProvider } from "@/lib/site/SiteState";
import { MarketSell } from ".";

/** T210 — S27 (04 §7.12). Only the network is fake: parsing and refusals are the real ones. */

configure({ asyncUtilTimeout: 10_000 }); // the first render is slow on a loaded machine

const nav = vi.hoisted(() => ({ replace: vi.fn(), push: vi.fn(), refresh: vi.fn() }));
vi.mock("next/navigation", () => ({
  useRouter: () => nav,
  usePathname: () => "/tr/market/sell",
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

const STATUS: MarketStatus = {
  isOpen: true,
  acceptsNewOrders: true,
  networks: [{ network: "TRON", acceptsNewOrders: true }],
  commissionRate: 0.02,
  approvalTimeoutMinutes: 30,
  paymentTimeoutMinutes: 60,
  deliveryTimeoutMinutes: 720,
  listingLifetimeDays: 29,
  settlementDays: 8,
  minPrice: "10.00",
  maxPrice: "2900.00",
};
const ADDRESS = "0x5aAeb6053F3E94C9b9A09f33669435E7Ef1BeAed";
const ETHEREUM = {
  network: "ETHEREUM",
  acceptsNewOrders: true,
  payoutAddress: ADDRESS,
  cooldownEndsAt: null,
  newAddressCooldownHours: null,
  minPrice: "10.00",
};
const TRON = {
  ...ETHEREUM,
  network: "TRON",
  payoutAddress: "TJRabPrwbZy45sbavfcjinPJC18kjpRTv8",
  minPrice: "50.00",
};
const item = (assetId: string, name: string, unsellableReason: string | null = null) => ({
  assetId,
  name,
  exterior: "FIELD_TESTED",
  imageUrl: null,
  wear: 0.2,
  unsellableReason,
});
const ITEMS = [
  item("11", "AK-47 | Redline"),
  item("12", "AWP | Asiimov", "TRADE_LOCKED"),
  item("13", "M4A4 | Howl"),
  item("14", "Glock-18 | Fade"),
];
const inventory = (over = {}) => ({
  blockers: [],
  networks: [ETHEREUM],
  remainingListingSlots: 88,
  inventoryComplete: true,
  items: ITEMS,
  ...over,
});
const hint = (assetId: string, cheapestPrice: string | null, steamPriceStatus = "READY") => ({
  assetId,
  listingId: null,
  cheapestPrice,
  steamPrice: steamPriceStatus === "READY" ? "61.20" : null,
  steamPriceStatus,
});
const row = (assetId: string, outcome: string, over = {}) => ({
  assetId,
  outcome,
  listingId: null,
  hiddenReasons: [],
  reviewReasons: [],
  reason: null,
  ...over,
});
const refuse = (
  code: string,
  details: unknown = null,
  status = 422,
  retryAfter: number | null = null,
) => new ApiError({ code, message: "m", details: details as never }, "trace", status, retryAfter);

let routes: Record<string, unknown>;
const INVENTORY = "/market/sell/inventory";
const HINTS = "/market/sell/price-hints";
const PUBLISH = "/market/listings";
const OWN = "/market/selling/listings";
const calls = (path: string) =>
  api.apiClient.mock.calls.filter(([p]) => (p as string).split("?")[0] === path);
const published = () =>
  calls(PUBLISH).map(([, o]) => JSON.parse((o as RequestInit).body as string));

let client: QueryClient;
const show = (access: MarketAccess = { kind: "open", status: STATUS }) =>
  render(
    <QueryClientProvider client={client}>
      <NextIntlClientProvider locale="tr" messages={messages}>
        <SiteStateProvider marketplaceOpen initialTheme="light">
          <MarketSell access={access} />
        </SiteStateProvider>
      </NextIntlClientProvider>
    </QueryClientProvider>,
  );
const reload = () => {
  cleanup();
  client = new QueryClient();
  show();
};
const click = (name: string | RegExp) => fireEvent.click(screen.getByRole("button", { name }));
const card = (name: RegExp) => screen.findByRole("button", { name });
const price = (name: RegExp) => screen.getByRole("textbox", { name }) as HTMLInputElement;
const type = (name: RegExp, value: string) => fireEvent.change(price(name), { target: { value } });
/** Chooses Redline and Howl and opens step 2 with the given prices. */
const toPrices = async (redline = "50", howl = "1250.5") => {
  show();
  fireEvent.click(await card(/Redline/));
  fireEvent.click(await card(/Howl/));
  click("2 eşyayla devam");
  type(/Redline/, redline);
  type(/Howl/, howl);
};
const text = () => document.body.textContent ?? "";

beforeEach(() => {
  localStorage.clear();
  sessionStorage.clear();
  Object.assign(auth, { isAuthenticated: true, isSuspended: false });
  client = new QueryClient();
  routes = {
    [INVENTORY]: inventory(),
    [HINTS]: { items: [hint("11", "48.00"), hint("13", null)] },
    [PUBLISH]: { results: [row("11", "PUBLISHED"), row("13", "PUBLISHED")] },
    [OWN]: { items: [], totalCount: 0 },
  };
  api.apiClient.mockImplementation(async (path: string, options?: RequestInit) => {
    let answer = routes[path.split("?")[0]];
    if (answer === undefined) throw new Error(`no route: ${path}`);
    if (typeof answer === "function") answer = await answer(path, options);
    if (answer instanceof Error) throw answer;
    return answer;
  });
});
afterEach(() => {
  cleanup();
  vi.useRealTimers();
  vi.clearAllMocks();
});

describe("step 1: choosing", () => {
  it("items that cannot be sold stand last, closed, with their reason", async () => {
    show();
    const closed = await card(/Asiimov/);
    expect(closed).toBeDisabled();
    expect(screen.getByTestId("unsellable-reason")).toHaveTextContent("Steam takas kilidinde");
    const names = screen.getAllByRole("button", { pressed: false }).map((b) => b.textContent);
    expect(names.at(-1)).toContain("Asiimov");
    expect(screen.getByRole("button", { name: "Devam etmek için eşya seç" })).toBeDisabled();
    fireEvent.change(screen.getByRole("searchbox", { name: "Envanterinde ara" }), {
      target: { value: "howl" },
    });
    expect(screen.queryByRole("button", { name: /Redline/ })).toBeNull();
    expect(text()).toContain("1 eşya");
  });

  it.each([
    ["ice", /Ice Coaled/],
    ["ıce", /Ice Coaled/],
    ["İCE", /Ice Coaled/],
    ["ICE", /Ice Coaled/],
    ["fıre", /FIRE SERPENT/],
    ["fire", /FIRE SERPENT/],
  ])("the search takes every i for the same letter: %s", async (wanted, name) => {
    routes[INVENTORY] = inventory({
      items: [
        item("21", "AK-47 | Ice Coaled"),
        item("22", "AK-47 | FIRE SERPENT"),
        item("23", "AWP | Dragon Lore"),
      ],
    });
    show();
    await card(/Dragon/);
    fireEvent.change(screen.getByRole("searchbox", { name: "Envanterinde ara" }), {
      target: { value: wanted },
    });
    expect(await card(name)).toBeVisible();
    expect(text()).toContain("1 eşya");
  });

  it("no more than the free listing slots", async () => {
    routes[INVENTORY] = inventory({ remainingListingSlots: 1 });
    show();
    fireEvent.click(await card(/Redline/));
    expect(screen.getByText("En çok 1 eşya seçebilirsin.")).toBeVisible();
    expect(await card(/Howl/)).toBeDisabled();
    fireEvent.click(await card(/Redline/));
    expect(await card(/Howl/)).toBeEnabled();
  });

  it("an incomplete list never says there is nothing to sell", async () => {
    routes[INVENTORY] = inventory({ inventoryComplete: false, items: [ITEMS[1]] });
    show();
    expect(await screen.findByText(/Bazı eşyaların burada görünmeyebilir/)).toBeVisible();
    expect(text()).not.toContain("satışa konabilecek eşya yok");
    cleanup();
    client = new QueryClient();
    routes[INVENTORY] = inventory({ items: [ITEMS[1]] });
    show();
    expect(await screen.findByText("Envanterinde satışa konabilecek eşya yok.")).toBeVisible();
    expect(screen.getByTestId("nothing-to-sell")).toHaveTextContent("Steam takas kilidinde1 eşya");
  });

  it("a slow read says what it waits for", async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    routes[INVENTORY] = () => new Promise(() => {});
    show();
    expect(screen.getByTestId("market-loading")).toBeInTheDocument();
    expect(text()).not.toContain("Steam'den okunuyor");
    await act(() => vi.advanceTimersByTimeAsync(3_100));
    expect(screen.getByText("Steam'den okunuyor…")).toBeVisible();
  });

  it("'read again' asks Steam, other reads do not", async () => {
    show();
    await card(/Redline/);
    click("Yeniden oku");
    await waitFor(() => expect(calls(INVENTORY)).toHaveLength(2));
    expect(calls(INVENTORY).map(([p]) => p)).toEqual([INVENTORY, `${INVENTORY}?refresh=true`]);
  });
});

describe("blockers stand in the form's place", () => {
  it.each([
    ["MARKET_SALES_BANNED", { bannedUntil: "2099-01-01T00:00:00Z" }, /3 siparişi tamamlamadın/],
    ["SELLER_UNDER_REVIEW", null, /Satışların incelemede/],
    ["SELLER_REVIEW_REJECTED", null, /incelendi ve onaylanmadı/],
    ["LISTING_LIMIT_REACHED", { limit: 100, current: 100 }, /En çok 100 ilanın olabilir/],
    ["SELLER_WALLET_ADDRESS_MISSING", { networks: [] }, /Açık ağlarda ödeme adresin yok/],
    ["PAYOUT_ADDRESS_COOLDOWN_ACTIVE", { availableAt: "2099-01-01T00:00:00Z" }, /adresini yeni/],
    ["MARKET_CONGESTED", null, /kendiliğinden açılacak/],
    ["MOBILE_AUTHENTICATOR_REQUIRED", null, /Mobile Authenticator/],
    ["STEAM_ACCOUNT_LIMITED", null, /hesabın kısıtlı/],
    ["STEAM_ACCOUNT_TOO_NEW", { remainingDays: 4 }, /4 gün sonra/],
    ["ACCOUNT_FLAGGED", null, /Hesabın incelemede/],
    ["SANCTIONS_MATCH", null, /Ödeme adresin kullanılamıyor/],
    ["SOMETHING_NEW", null, /Şu an satışa koyamazsın/],
  ])("%s", async (code, details, sentence) => {
    routes[INVENTORY] = inventory({ blockers: [{ code, details }] });
    show();
    expect(await screen.findByText(sentence)).toBeVisible();
    expect(screen.queryByRole("button", { name: /Redline/ })).toBeNull();
  });

  it("all of them, not the first", async () => {
    routes[INVENTORY] = inventory({
      blockers: [{ code: "SELLER_UNDER_REVIEW" }, { code: "STEAM_ACCOUNT_LIMITED" }],
    });
    show();
    expect(await screen.findAllByTestId("market-status-box")).toHaveLength(2);
  });

  it("no address here but one elsewhere: the wait is told with the blocker", async () => {
    routes[INVENTORY] = inventory({
      blockers: [{ code: "SELLER_WALLET_ADDRESS_MISSING" }],
      networks: [{ ...ETHEREUM, payoutAddress: null, newAddressCooldownHours: 24 }],
    });
    show();
    expect(await screen.findByText(/24 saat bu ağda satışa koyamazsın/)).toBeVisible();
    expect(screen.getByRole("link", { name: "Profilinden adres ekle" })).toHaveAttribute(
      "href",
      "/tr/profile",
    );
  });

  it.each([
    ["INVENTORY_PRIVATE", /envanterin gizli/, "Yeniden oku"],
    ["INVENTORY_NOT_FOUND", /envanterin bulunamadı/, "Tekrar Dene"],
    ["STEAM_UNAVAILABLE", /Steam şu an cevap vermiyor/, "Tekrar Dene"],
  ])("the inventory could not be read: %s", async (code, sentence, retry) => {
    routes[INVENTORY] = refuse(code);
    show();
    expect(await screen.findByText(sentence)).toBeVisible();
    routes[INVENTORY] = inventory();
    click(retry);
    expect(await card(/Redline/)).toBeVisible();
    expect((calls(INVENTORY)[1][0] as string).includes("refresh=true")).toBe(
      code === "INVENTORY_PRIVATE",
    );
  });

  it("a failure without a name can be tried again", async () => {
    routes[INVENTORY] = new TypeError("x");
    show();
    expect(await screen.findByText("Pazar yeri yüklenemedi")).toBeVisible();
    routes[INVENTORY] = inventory();
    click("Tekrar Dene");
    expect(await card(/Redline/)).toBeVisible();
  });
});

describe("step 2: prices", () => {
  it("guide prices, what the buyer pays and the summary", async () => {
    await toPrices();
    const rows = screen.getAllByTestId("price-row");
    await waitFor(() => expect(rows[0]).toHaveTextContent("Sitede en ucuz: 48.00"));
    expect(rows[0]).toHaveTextContent("Steam fiyatı: 61.20");
    expect(rows[0]).toHaveTextContent("Alıcı öder: 51.00");
    expect(rows[1]).toHaveTextContent("Sitede en ucuz: Teklif yok");
    expect(rows[1]).toHaveTextContent("Alıcı öder: 1,275.51");
    const summary = screen.getByRole("region", { name: "Yayın özeti" });
    expect(summary).toHaveTextContent("Eşya2");
    expect(summary).toHaveTextContent("29 gün");
    expect(summary).toHaveTextContent("Ethereum (ERC-20)0x5aAe...eAed");
    expect(summary).toHaveTextContent("Eline geçecek toplam1,300.50 USDT");
    expect(screen.getByTestId("payout-note")).toHaveTextContent(
      "Ödemen teslimden en erken 8 gün sonra gönderilir; yoğun günlerde sırada bekleyebilir.",
    );
    expect(text()).not.toContain(ADDRESS);
    expect(text()).not.toContain("TRON");
  });

  it("only the rows on the page are asked for; a failure is not 'no offer'", async () => {
    routes[HINTS] = new TypeError("x");
    await toPrices();
    const rows = screen.getAllByTestId("price-row");
    await waitFor(() => expect(rows[0]).toHaveTextContent("Sitede en ucuz: Alınamadı"));
    expect(text()).not.toContain("Teklif yok");
    const asked = calls(HINTS).map(([, o]) => JSON.parse((o as RequestInit).body as string));
    expect(asked).toEqual([{ assetIds: ["11", "13"] }]);
  });

  it("a queued Steam price is asked for again every 3 seconds, at most 5 times", async () => {
    routes[HINTS] = { items: [hint("11", null, "PENDING"), hint("13", null)] };
    vi.useFakeTimers({ shouldAdvanceTime: true });
    await toPrices();
    await act(() => vi.advanceTimersByTimeAsync(40_000));
    const asked = calls(HINTS).map(([, o]) => JSON.parse((o as RequestInit).body as string));
    expect(asked).toHaveLength(6);
    expect(asked[1]).toEqual({ assetIds: ["11"] });
  });

  it("after the last time the Steam price is 'not learnt', not 'asking'", async () => {
    routes[HINTS] = { items: [hint("11", null, "PENDING"), hint("13", null)] };
    vi.useFakeTimers({ shouldAdvanceTime: true });
    await toPrices();
    await act(() => vi.advanceTimersByTimeAsync(1_000));
    const [first] = screen.getAllByTestId("price-row");
    expect(first).toHaveTextContent("Steam fiyatı: Soruluyor…");
    await act(() => vi.advanceTimersByTimeAsync(40_000));
    expect(first).toHaveTextContent("Steam fiyatı: Alınamadı");
    expect(first).toHaveTextContent("Sitede en ucuz: Teklif yok");
  });

  it.each([
    ["dearer than the cheapest", "50", "48.00", "48.00", "1 eşyanın fiyatı en ucuza eşitlendi."],
    ["as cheap", "48", "48.00", "48", "1 eşyanın fiyatı zaten en ucuz, değişmedi."],
    ["cheaper", "45", "48.00", "45", "1 eşyanın fiyatı zaten en ucuz, değişmedi."],
    ["a cent cheaper", "47.99", "48.00", "47.99", "1 eşyanın fiyatı zaten en ucuz, değişmedi."],
    ["a cent dearer", "48.01", "48.00", "48.00", "1 eşyanın fiyatı en ucuza eşitlendi."],
    ["cheaper with fewer digits", "9", "10.00", "9", "1 eşyanın fiyatı zaten en ucuz, değişmedi."],
    ["not written yet", "", "48.00", "48.00", "1 eşyanın fiyatı en ucuza eşitlendi."],
  ])("matching the cheapest never raises a price: %s", async (_, own, others, after, said) => {
    routes[HINTS] = { items: [hint("11", others), hint("13", null)] };
    await toPrices(own, "60");
    await waitFor(() => expect(text()).toContain("Teklif yok"));
    click("Hepsini en ucuza eşitle");
    await waitFor(() => expect(text()).toContain(said));
    expect(price(/Redline/).value).toBe(after);
    expect(price(/Howl/).value).toBe("60");
    expect(text()).toContain("1 eşyada başka teklif yok.");
    expect(text()).not.toMatch(/\b0 eşya/);
  });

  it("a price typed while the cheapest ones are being read counts", async () => {
    let answer: (value: unknown) => void = () => {};
    routes[HINTS] = () => new Promise((resolve) => (answer = resolve));
    await toPrices("50", "60");
    click("Hepsini en ucuza eşitle");
    await waitFor(() => expect(calls(HINTS)).toHaveLength(1));
    type(/Redline/, "45");
    await act(async () => answer({ items: [hint("11", "48.00"), hint("13", null)] }));
    await waitFor(() => expect(text()).toContain("zaten en ucuz"));
    expect(price(/Redline/).value).toBe("45");
  });

  it("the two tools fill the fields and publish nothing", async () => {
    await toPrices();
    await waitFor(() => expect(text()).toContain("Teklif yok"));
    click("Hepsini en ucuza eşitle");
    await waitFor(() => expect(price(/Redline/).value).toBe("48.00"));
    expect(price(/Howl/).value).toBe("1250.5");
    expect(text()).toContain("1 eşyanın fiyatı en ucuza eşitlendi. 1 eşyada başka teklif yok.");
    fireEvent.change(screen.getByLabelText("Yüzdeyle değiştir"), { target: { value: "-5" } });
    click("Uygula");
    expect(price(/Redline/).value).toBe("45.60");
    expect(price(/Howl/).value).toBe("1187.98");
    fireEvent.change(screen.getByLabelText("Yüzdeyle değiştir"), { target: { value: "0" } });
    click("Uygula");
    expect(screen.getByLabelText("Yüzdeyle değiştir")).toHaveAccessibleDescription(/0 olmayan/);
    expect(published()).toHaveLength(0);
  });

  it("wrong prices: the reason is tied to the field, the first gets the focus", async () => {
    await toPrices("50", "5");
    type(/Redline/, "1,000");
    click("Yayınla");
    expect(price(/Redline/)).toHaveAccessibleDescription("En çok iki ondalık hane");
    expect(price(/Redline/)).toHaveFocus();
    expect(price(/Howl/)).toHaveAccessibleDescription("En az 10.00, en çok 2,900.00 USDT");
    type(/Howl/, "");
    expect(price(/Howl/)).toHaveAccessibleDescription("Fiyat yaz");
    expect(published()).toHaveLength(0);
  });

  it("networks: all usable ones ticked; why the others cannot be", async () => {
    routes[INVENTORY] = inventory({
      networks: [TRON, { ...ETHEREUM, payoutAddress: null, newAddressCooldownHours: 24 }],
    });
    await toPrices("40", "60");
    expect(screen.getByRole("checkbox", { name: "TRON (TRC-20)" })).toBeChecked();
    const closed = screen.getByRole("checkbox", { name: "Ethereum (ERC-20)" });
    expect(closed).toBeDisabled();
    expect(closed).toHaveAccessibleDescription(/Profilinden adres ekle.*24 saat bu ağda/);
    expect(text()).toContain("TRON'da ağ ücreti eklenir");
    expect(text()).toContain("TRON'da gönderim ücretinin bir kısmı alacağından düşebilir");
    click("Yayınla");
    expect(price(/Redline/)).toHaveAccessibleDescription(
      "Bu fiyatta kabul edebileceğin açık ağ yok",
    );
    fireEvent.click(screen.getByRole("checkbox", { name: "TRON (TRC-20)" }));
    click("Yayınla");
    expect(screen.getByText("En az bir ağ seç.")).toBeVisible();
    expect(document.activeElement).toHaveAccessibleName("Ağlar");
    expect(published()).toHaveLength(0);
  });

  it("a price one of two networks cannot take is a note, not an error", async () => {
    routes[INVENTORY] = inventory({ networks: [TRON, ETHEREUM] });
    await toPrices("40", "60");
    expect(text()).toContain("Bu fiyatta TRON (TRC-20) kullanılamaz");
    click("Yayınla");
    await waitFor(() => expect(published()).toHaveLength(1));
    expect(published()[0].networks).toEqual(["TRON", "ETHEREUM"]);
  });

  it("a network whose address waits says until when", async () => {
    const until = new Date(Date.now() + 5 * 3_600_000).toISOString();
    routes[INVENTORY] = inventory({ networks: [{ ...TRON, cooldownEndsAt: until }, ETHEREUM] });
    await toPrices();
    const tron = screen.getByRole("checkbox", { name: "TRON (TRC-20)" });
    expect(tron).toBeDisabled();
    expect(tron).toHaveAccessibleDescription(/5 saat sonra bu ağda satışa koyabilirsin/);
  });

  it("a network opens when the wait of its address ends, without a reload", async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const until = new Date(Date.now() + 20_000).toISOString();
    routes[INVENTORY] = inventory({ networks: [{ ...TRON, cooldownEndsAt: until }, ETHEREUM] });
    await toPrices("60", "70");
    const tron = screen.getByRole("checkbox", { name: "TRON (TRC-20)" });
    expect(tron).toBeDisabled();
    await act(() => vi.advanceTimersByTimeAsync(22_000));
    expect(tron).toBeEnabled();
    expect(tron).not.toHaveAccessibleDescription(/satışa koyabilirsin/);
  });

  it("the only network that was ticked closed: the one that is left is not taken by itself", async () => {
    routes[INVENTORY] = inventory({ networks: [TRON, ETHEREUM] });
    await toPrices("60", "70");
    fireEvent.click(screen.getByRole("checkbox", { name: "Ethereum (ERC-20)" }));
    routes[PUBLISH] = refuse("NETWORK_NOT_SELLABLE", { networks: ["TRON"] });
    routes[INVENTORY] = inventory({ networks: [ETHEREUM] });
    click("Yayınla");
    expect(await screen.findByTestId("refusal")).toHaveTextContent("Hiçbir eşya yayınlanmadı");
    const left = await screen.findByRole("checkbox", { name: "Ethereum (ERC-20)" });
    await waitFor(() =>
      expect(screen.queryByRole("checkbox", { name: "TRON (TRC-20)" })).toBeNull(),
    );
    expect(calls(INVENTORY)).toHaveLength(2);
    expect(left).not.toBeChecked();
    expect(price(/Redline/).value).toBe("60");
    click("Yayınla");
    expect(await screen.findByText("En az bir ağ seç.")).toBeVisible();
    expect(published()).toHaveLength(1);
    routes[PUBLISH] = { results: [row("11", "PUBLISHED"), row("13", "PUBLISHED")] };
    fireEvent.click(screen.getByRole("checkbox", { name: "Ethereum (ERC-20)" }));
    click("Yayınla");
    await waitFor(() => expect(published()).toHaveLength(2));
    expect(published()[1].networks).toEqual(["ETHEREUM"]);
  });

  it("an item is taken out; the choice and the prices outlive a reload", async () => {
    await toPrices("50", "60");
    click("Çıkar: M4A4 | Howl");
    expect(screen.getAllByTestId("price-row")).toHaveLength(1);
    reload();
    await screen.findByTestId("price-row");
    expect(price(/Redline/).value).toBe("50");
    expect(JSON.stringify({ ...sessionStorage })).not.toMatch(/0x5aAe|Redline/);
    expect(localStorage.getItem(SELL_DRAFT_STORAGE_KEY)).toBeNull();
  });

  it("a chosen item that can no longer be sold is named, not silently dropped", async () => {
    await toPrices("50", "60");
    routes[INVENTORY] = inventory({
      items: [ITEMS[0], item("13", "M4A4 | Howl", "ALREADY_LISTED")],
    });
    reload();
    expect(await screen.findByText(/Seçtiğin 1 eşya şu an satışa konamıyor/)).toBeVisible();
    click("Yayınla");
    await waitFor(() => expect(published()).toHaveLength(1));
    expect(published()[0].items).toEqual([{ assetId: "11", price: "50.00" }]);
  });
});

describe("publishing (⚠ PARA)", () => {
  it("one request for two presses, prices in one form", async () => {
    await toPrices("050", "1250,5");
    const publish = screen.getByRole("button", { name: "Yayınla" });
    act(() => {
      publish.click();
      publish.click();
    });
    await screen.findByText("Yayın sonucu");
    expect(published()).toEqual([
      {
        networks: ["ETHEREUM"],
        items: [
          { assetId: "11", price: "50.00" },
          { assetId: "13", price: "1250.50" },
        ],
      },
    ]);
  });

  it("the result item by item, with every reason; the rest can be fixed", async () => {
    show();
    for (const name of [/Redline/, /Howl/, /Fade/]) fireEvent.click(await card(name));
    click("3 eşyayla devam");
    for (const name of [/Redline/, /Howl/, /Fade/]) type(name, "77");
    routes[PUBLISH] = {
      results: [
        row("11", "PUBLISHED_HIDDEN", { hiddenReasons: ["NOT_SELLING", "ORDER_LIMIT"] }),
        row("13", "IN_REVIEW", { reviewReasons: ["PRICE", "GENERAL"] }),
        row("14", "NOT_PUBLISHED", { reason: "PRICE_OUT_OF_RANGE" }),
      ],
    };
    click("Yayınla");
    const title = await screen.findByRole("heading", { name: "Yayın sonucu" });
    expect(title).toHaveFocus();
    expect(screen.getByTestId("result-summary")).toHaveAttribute("role", "status");
    const rows = [...document.querySelectorAll("[data-outcome]")].map((li) => li.textContent);
    expect(rows[0]).toMatch(/Redline.*Satıştayım kapalı.*Sipariş sınırın dolu.*şu an gizli/);
    expect(rows[1]).toMatch(/Howl.*çok farklı.*Ekibimiz bakacak.*İncelemede/);
    expect(rows[2]).toMatch(/Fade.*izin verilen aralıkta değil.*Yayınlanmadı/);
    expect(screen.getByRole("link", { name: "Satıcı paneline git" })).toHaveAttribute(
      "href",
      "/tr/market/selling",
    );
    click("Kalanları düzelt (1)");
    await screen.findByTestId("price-row");
    expect(price(/Fade/).value).toBe("77");
  });

  it("a request stopped halfway: the row says what stopped it", async () => {
    routes[PUBLISH] = {
      results: [
        row("11", "PUBLISHED"),
        row("13", "NOT_PUBLISHED", { reason: "MARKETPLACE_CLOSED" }),
      ],
    };
    await toPrices();
    click("Yayınla");
    expect(await screen.findByText("Pazar yeri şu an kapalı.")).toBeVisible();
  });

  it("UNEXPECTED_ERROR and a missing row are looked up, not called 'not published'", async () => {
    routes[PUBLISH] = { results: [row("11", "NOT_PUBLISHED", { reason: "UNEXPECTED_ERROR" })] };
    routes[OWN] = {
      totalCount: 1,
      items: [{ assetId: "11", status: "ACTIVE", closeReason: null, hiddenReasons: [] }],
    };
    await toPrices();
    click("Yayınla");
    await screen.findByText("Yayın sonucu");
    const rows = [...document.querySelectorAll("[data-outcome]")];
    expect(rows[0]).toHaveAttribute("data-outcome", "PUBLISHED");
    expect(rows[1]).toHaveTextContent(/Sonucu öğrenemedik/);
    expect(rows[1]).toHaveTextContent("Sonuç belirsiz");
    expect(rows[1]).not.toHaveTextContent("Yayınlanmadı");
    expect(published()).toHaveLength(1);
  });

  it("a lost answer: what was published is looked up, nothing is sent again", async () => {
    routes[PUBLISH] = new TypeError("network");
    routes[OWN] = {
      totalCount: 2,
      items: [
        { assetId: "11", status: "ACTIVE", closeReason: null, hiddenReasons: [] },
        { assetId: "13", status: "CLOSED", closeReason: "SELLER_REMOVED", hiddenReasons: [] },
      ],
    };
    await toPrices("50", "60");
    vi.useFakeTimers({ shouldAdvanceTime: true });
    click("Yayınla");
    expect(await screen.findByText("Sonuç denetleniyor…")).toBeVisible();
    expect(screen.getByRole("button", { name: "Yayınla" })).toBeDisabled();
    await act(() => vi.advanceTimersByTimeAsync(3_500));
    expect(await screen.findByTestId("result-summary")).toHaveTextContent(
      "1 eşyan için ilan açılmış",
    );
    expect(calls(OWN)[0][0]).toContain("assetIds=11,13");
    click("Kalanları düzelt (1)");
    await screen.findByTestId("price-row");
    expect(price(/Howl/).value).toBe("60");
    await act(() => vi.advanceTimersByTimeAsync(60_000));
    expect(published()).toHaveLength(1);
  });

  it("the check fails too: says so, offers the check, never publishes", async () => {
    routes[PUBLISH] = new TypeError("network");
    routes[OWN] = new TypeError("network");
    await toPrices("50", "60");
    vi.useFakeTimers({ shouldAdvanceTime: true });
    click("Yayınla");
    await act(() => vi.advanceTimersByTimeAsync(3_500));
    const box = await screen.findByTestId("unresolved");
    expect(box).toHaveTextContent("Yeniden denemeden önce Satıcı paneline bak");
    expect(screen.queryByRole("button", { name: "Yayınla" })).toBeNull();
    routes[OWN] = { items: [], totalCount: 0 };
    fireEvent.click(within(box).getByRole("button", { name: "Yeniden denetle" }));
    await act(() => vi.advanceTimersByTimeAsync(3_500));
    expect(await screen.findByTestId("result-summary")).toHaveTextContent("ilan görmedik");
    expect(published()).toHaveLength(1);
  });

  it.each([
    ["MARKET_BUSY", refuse("MARKET_BUSY", { retryAfterSeconds: 7 }, 503), /yoğunluk var/],
    ["429", refuse("RATE_LIMIT_EXCEEDED", null, 429, 7), /çok fazla istek yaptın/],
  ])("%s: everything typed stays, the button opens again on time", async (_, error, sentence) => {
    routes[PUBLISH] = error;
    await toPrices("50", "60");
    vi.useFakeTimers({ shouldAdvanceTime: true });
    click("Yayınla");
    const refusal = await screen.findByTestId("refusal");
    expect(refusal).toHaveTextContent(sentence);
    expect(refusal).toHaveTextContent(/[67] sn/);
    const publish = screen.getByRole("button", { name: "Yayınla" });
    expect(publish).toBeDisabled();
    fireEvent.click(publish);
    expect(price(/Redline/).value).toBe("50");
    expect(price(/Howl/).value).toBe("60");
    await act(() => vi.advanceTimersByTimeAsync(5_000));
    expect(publish).toBeDisabled();
    await act(() => vi.advanceTimersByTimeAsync(3_000));
    expect(publish).toBeEnabled();
    expect(published()).toHaveLength(1);
  });

  it("the wait outlives the way back to the items and another network", async () => {
    routes[INVENTORY] = inventory({ networks: [TRON, ETHEREUM] });
    routes[PUBLISH] = refuse("RATE_LIMIT_EXCEEDED", null, 429, 30);
    await toPrices("60", "70");
    vi.useFakeTimers({ shouldAdvanceTime: true });
    click("Yayınla");
    await screen.findByTestId("refusal");
    fireEvent.click(screen.getByRole("checkbox", { name: "TRON (TRC-20)" }));
    click("Eşya seçimine dön");
    click("2 eşyayla devam");
    expect(screen.getByRole("button", { name: "Yayınla" })).toBeDisabled();
    await act(() => vi.advanceTimersByTimeAsync(31_000));
    expect(screen.getByRole("button", { name: "Yayınla" })).toBeEnabled();
    expect(published()).toHaveLength(1);
  });

  it("'check again' waits as long as the refused check asked for", async () => {
    routes[PUBLISH] = new TypeError("network");
    routes[OWN] = refuse("RATE_LIMIT_EXCEEDED", null, 429, 20);
    await toPrices("50", "60");
    vi.useFakeTimers({ shouldAdvanceTime: true });
    click("Yayınla");
    await act(() => vi.advanceTimersByTimeAsync(3_500));
    const box = await screen.findByTestId("unresolved");
    const check = within(box).getByRole("button", { name: "Yeniden denetle" });
    expect(check).toBeDisabled();
    expect(box).toHaveTextContent(/\d+ sn sonra yeniden deneyebilirsin/);
    await act(() => vi.advanceTimersByTimeAsync(21_000));
    expect(check).toBeEnabled();
    expect(calls(OWN)).toHaveLength(1);
  });

  it("guide prices are not asked for while a request is on its way or being checked", async () => {
    routes[HINTS] = { items: [hint("11", null, "PENDING"), hint("13", null)] };
    let answer: (value: unknown) => void = () => {};
    routes[PUBLISH] = () => new Promise((_, reject) => (answer = reject));
    routes[OWN] = () => new Promise(() => {});
    vi.useFakeTimers({ shouldAdvanceTime: true });
    await toPrices("50", "60");
    await act(() => vi.advanceTimersByTimeAsync(1_000));
    click("Yayınla");
    const asked = calls(HINTS).length;
    await act(() => vi.advanceTimersByTimeAsync(20_000));
    expect(calls(HINTS)).toHaveLength(asked);
    await act(async () => answer(new TypeError("network")));
    await act(() => vi.advanceTimersByTimeAsync(20_000));
    expect(calls(OWN)).toHaveLength(1);
    expect(calls(HINTS)).toHaveLength(asked);
  });

  it("a blocker at the press takes the form's place; the draft comes back", async () => {
    routes[PUBLISH] = refuse("SELLER_UNDER_REVIEW", null, 403);
    await toPrices("50", "60");
    click("Yayınla");
    expect(await screen.findByText(/Satışların incelemede/)).toBeVisible();
    expect(text()).toContain("yazdığın fiyatlar duruyor");
    click("Tekrar Dene");
    await screen.findAllByTestId("price-row");
    expect(price(/Redline/).value).toBe("50");
  });
});

describe("who may see S27", () => {
  it("closed marketplace: no form, nothing is asked for", () => {
    show({ kind: "closed" });
    expect(screen.getByTestId("market-closed")).toBeVisible();
    expect(api.apiClient).not.toHaveBeenCalled();
  });

  it("signed out: sign in; the draft waits for the same account", async () => {
    await toPrices("50", "60");
    auth.isAuthenticated = false;
    reload();
    expect(screen.getByText("Giriş yapman gerekiyor")).toBeVisible();
    auth.isAuthenticated = true;
    reload();
    await screen.findAllByTestId("price-row");
    expect(price(/Howl/).value).toBe("60");
  });

  it("suspended: S03d, whether the browser or the backend says so", async () => {
    auth.isSuspended = true;
    show();
    expect(screen.getByText(messages.auth.suspended.title)).toBeVisible();
    expect(api.apiClient).not.toHaveBeenCalled();
    cleanup();
    auth.isSuspended = false;
    routes[INVENTORY] = refuse("ACCOUNT_SUSPENDED", null, 403);
    show();
    expect(await screen.findByText(messages.auth.suspended.title)).toBeVisible();
  });

  it("refused country: S03a without a form", () => {
    auth.isAuthenticated = false;
    show({ kind: "blocked" });
    expect(screen.getByText(messages.auth.geoBlock.title)).toBeVisible();
    expect(screen.queryByText("Satışa koy")).toBeNull();
  });
});
