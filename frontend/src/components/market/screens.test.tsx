import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { NextIntlClientProvider } from "next-intl";
import messages from "@/i18n/messages/tr.json";
import { EMPTY_HOME_QUERY, parseMarketHomeQuery } from "@/lib/market/homeQuery";
import { SiteStateProvider } from "@/lib/site/SiteState";
import type {
  MarketHomeAccess,
  MarketOffer,
  MarketPageAccess,
  MarketProductPage,
  MarketSellerPage,
  MarketStatus,
  SellerSummary,
} from "@/lib/market/types";
import { MarketHome, MarketProduct, MarketSeller } from ".";

/** T209 — S24's list, S25 and S26 (04 §7.9–§7.11). */

const nav = vi.hoisted(() => ({ replace: vi.fn(), push: vi.fn(), refresh: vi.fn() }));
vi.mock("next/navigation", () => ({
  useRouter: () => nav,
  usePathname: () => "/tr/market",
  useSearchParams: () => new URLSearchParams(),
  useParams: () => ({ locale: "tr" }),
  notFound: vi.fn(),
  redirect: vi.fn(),
  permanentRedirect: vi.fn(),
}));
const auth = vi.hoisted(() => ({
  isAuthenticated: false,
  accessToken: null as string | null,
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
const api = vi.hoisted(() => ({
  fetchMarketHome: vi.fn(),
  fetchMarketProduct: vi.fn(),
  fetchMarketSeller: vi.fn(),
}));
vi.mock("@/lib/api/market", () => api);

function show(ui: React.ReactElement) {
  return render(
    <QueryClientProvider client={new QueryClient()}>
      <NextIntlClientProvider locale="tr" messages={messages}>
        <SiteStateProvider marketplaceOpen initialTheme="light">
          {ui}
        </SiteStateProvider>
      </NextIntlClientProvider>
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  auth.isAuthenticated = false;
  auth.accessToken = null;
  document.cookie = "sk_market_view=; path=/; max-age=0";
});
afterEach(() => {
  cleanup();
  vi.clearAllMocks();
});

const STATUS: MarketStatus = {
  isOpen: true,
  acceptsNewOrders: true,
  networks: [
    { network: "TRON", acceptsNewOrders: true },
    { network: "ETHEREUM", acceptsNewOrders: true },
  ],
  commissionRate: 0.02,
  approvalTimeoutMinutes: 45,
  paymentTimeoutMinutes: 30,
  deliveryTimeoutMinutes: 720,
  listingLifetimeDays: 30,
  settlementDays: 7,
  minPrice: "10.00",
  maxPrice: "2900.00",
};
const ITEM = {
  itemSlug: "ak-47-redline",
  name: "AK-47 | Redline",
  exterior: "FIELD_TESTED",
  isStatTrak: false,
  isSouvenir: false,
  rarity: "Classified",
  imageUrl: null,
};
const ID = "0f8fad5b-d9cb-469f-a165-70867728950e";
const seller = (over: Partial<SellerSummary> = {}): SellerSummary => ({
  sellerId: ID,
  displayName: "Ada",
  initial: "A",
  reputationScore: 4.8,
  completedSaleCount: 12,
  averageApprovalSeconds: 240,
  deliveryRate: 0.98,
  ...over,
});
const hrefs = () => [...document.querySelectorAll("a")].map((a) => a.getAttribute("href") ?? "");
/** Ölçüt 3: onaydan önce S09'a (Steam kimlikli profil) hiçbir bağlantı yok. */
const expectNoPrivateLink = () =>
  expect(hrefs().filter((href) => /\/users\/|steamcommunity|\d{17}/.test(href))).toEqual([]);

describe("S24 list", () => {
  type Home = { items?: number; total?: number; status?: Partial<MarketStatus> };
  const home = ({ items = 1, total = items, status = {} }: Home = {}): MarketHomeAccess => ({
    kind: "open",
    status: { ...STATUS, ...status },
    products: {
      items: Array.from({ length: items }, (_, index) => ({
        ...ITEM,
        itemSlug: `p${index}`,
        lowestPrice: "33.75",
        sellerCount: 2,
      })),
      exteriorCounts: { FIELD_TESTED: 7 },
      totalCount: total,
      page: 1,
      pageSize: 20,
    },
  });
  const draw = (access: MarketHomeAccess, params: Record<string, string> = {}, view?: "list") =>
    show(<MarketHome access={access} query={parseMarketHomeQuery(params)} initialView={view} />);
  const panel = () => within(screen.getByTestId("market-filters"));
  const lastAddress = () => nav.push.mock.lastCall?.[0];

  it("each filter goes into the address, starts from page one and keeps the order", () => {
    draw(home(), { category: "RIFLE", sort: "newest", page: "3" });
    fireEvent.click(panel().getByRole("checkbox", { name: /Görevde kullanılmış/ }));
    expect(lastAddress()).toBe("/tr/market?category=RIFLE&exterior=FIELD_TESTED&sort=newest");
    fireEvent.change(panel().getByRole("combobox", { name: "Silah" }), {
      target: { value: "AK-47" },
    });
    expect(lastAddress()).toContain("weapon=AK-47");
    fireEvent.click(panel().getByRole("checkbox", { name: "4.5 puan ve üzeri" }));
    expect(lastAddress()).toContain("minReputation=4.5");
    fireEvent.click(panel().getByRole("radio", { name: "TRON (TRC-20)" }));
    expect(lastAddress()).toContain("network=TRON");
    expect(nav.push.mock.lastCall?.[1]).toEqual({ scroll: false });
  });

  it("the order and the page go into the address", () => {
    draw(home({ items: 20, total: 45 }), { q: "red line" });
    fireEvent.change(screen.getByTestId("market-sort"), { target: { value: "price_desc" } });
    expect(lastAddress()).toBe("/tr/market?q=red+line&sort=price_desc");
    fireEvent.click(screen.getByRole("button", { name: "2" }));
    expect(lastAddress()).toBe("/tr/market?q=red+line&page=2");
  });

  it("a wrong range says so under the fields and never leaves the page", () => {
    draw(home());
    const price = (end: string) => panel().getByRole("textbox", { name: `Fiyat, USDT, ${end}` });
    fireEvent.change(price("En az"), { target: { value: "50" } });
    fireEvent.change(price("En çok"), { target: { value: "10" } });
    fireEvent.submit(price("En çok").closest("form")!);
    expect(screen.getByRole("alert")).toHaveTextContent("En az, en çoktan büyük olamaz");
    expect(price("En çok")).toHaveAccessibleDescription("En az, en çoktan büyük olamaz");
    expect(nav.push).not.toHaveBeenCalled();
    fireEvent.change(price("En çok"), { target: { value: "1,250.50" } });
    fireEvent.submit(price("En çok").closest("form")!);
    expect(lastAddress()).toBe("/tr/market?priceMin=50&priceMax=1250.50");
    expect(screen.queryByRole("alert")).toBeNull();
  });

  it.each([
    [{ wearMin: "0.5", wearMax: "0.1" }, "Aşınma değeri: En az, en çoktan büyük olamaz"],
    [{ q: "a b c d e f g h i j k" }, "Arama 2–100 karakter ve en çok 10 kelime olabilir."],
    [{ category: "STICKER" }, "Bağlantı eksik ya da değiştirilmiş olabilir."],
  ])("an address that is not understood (%j) says why and offers a way out", (params, text) => {
    draw({ kind: "open", status: STATUS, products: null, reason: "invalidQuery" }, params);
    const box = within(screen.getByTestId("invalid-query"));
    expect(box.getByText(text)).toBeInTheDocument();
    expect(box.getByRole("link")).toHaveAttribute("href", "/tr/market");
  });

  it("an active filter is written above the list and can be taken away", () => {
    draw(home(), { exterior: "FIELD_TESTED", priceMax: "1500" });
    const chips = screen.getAllByTestId("active-filter").map((chip) => chip.textContent);
    expect(chips).toEqual(["Görevde kullanılmış", "En çok 1,500 USDT"]);
    fireEvent.click(screen.getByRole("button", { name: "Kaldır: En çok 1,500 USDT" }));
    expect(lastAddress()).toBe("/tr/market?exterior=FIELD_TESTED");
  });

  it("the narrow panel is a dialog: focus goes in, stays in and comes back", () => {
    draw(home({ total: 37 }), { statTrak: "true" });
    const opener = screen.getByTestId("open-filters");
    expect(opener).toHaveTextContent("Filtrele (1)");
    opener.focus();
    fireEvent.click(opener);
    const dialog = screen.getByRole("dialog", { name: "Filtrele" });
    expect(dialog).toHaveFocus();
    expect(document.body.style.overflow).toBe("hidden");
    const close = within(dialog).getByRole("button", { name: "Süzgeçleri kapat" });
    const last = within(dialog).getByRole("button", { name: "37 ürünü göster" });
    last.focus();
    fireEvent.keyDown(last, { key: "Tab" });
    expect(close).toHaveFocus();
    fireEvent.keyDown(close, { key: "Tab", shiftKey: true });
    expect(last).toHaveFocus();
    fireEvent.keyDown(last, { key: "Escape" });
    expect(screen.queryByRole("dialog")).toBeNull();
    expect(opener).toHaveFocus();
    expect(document.body.style.overflow).toBe("");
  });

  it("the panel's 'Temizle' leaves the search and the category", () => {
    draw(home(), { q: "red", category: "RIFLE", statTrak: "true", wearMin: "0.1" });
    fireEvent.click(screen.getByTestId("open-filters"));
    fireEvent.click(screen.getByRole("button", { name: "Temizle" }));
    expect(lastAddress()).toBe("/tr/market?q=red&category=RIFLE");
  });

  it("the panel's 'Temizle' also empties a range that was typed wrong", () => {
    const price = () => panel().getByRole("textbox", { name: "Fiyat, USDT, En az" });
    const typeWrong = () => {
      fireEvent.change(price(), { target: { value: "abc" } });
      fireEvent.submit(price().closest("form")!);
      expect(screen.getByRole("alert")).toHaveTextContent("Yalnız sayı yaz");
    };
    const expectEmpty = () => {
      expect(price()).toHaveValue("");
      expect(price()).toHaveAttribute("aria-invalid", "false");
      expect(screen.queryByRole("alert")).toBeNull();
    };
    draw(home());
    fireEvent.click(screen.getByTestId("open-filters"));
    typeWrong();
    fireEvent.click(screen.getByRole("button", { name: "Temizle" }));
    expectEmpty();
    expect(nav.push).not.toHaveBeenCalled(); // the address had nothing to clear
    fireEvent.click(screen.getByTestId("show-products"));
    expect(screen.queryByRole("dialog")).toBeNull();
    cleanup();

    draw(home(), { statTrak: "true" });
    fireEvent.click(screen.getByTestId("open-filters"));
    typeWrong();
    fireEvent.click(screen.getByRole("button", { name: "Temizle" }));
    expectEmpty();
    expect(lastAddress()).toBe("/tr/market");
    cleanup();

    // The same for the way out of an empty list.
    draw(home({ items: 0 }), { statTrak: "true" });
    typeWrong();
    fireEvent.click(screen.getByRole("link", { name: "Süzgeçleri temizle" }));
    expectEmpty();
  });

  it("the panel's 'Temizle' takes a wrong range out of the address", () => {
    draw(
      { kind: "open", status: STATUS, products: null, reason: "invalidQuery" },
      { priceMin: "x" },
    );
    fireEvent.click(screen.getByTestId("open-filters"));
    fireEvent.click(screen.getByRole("button", { name: "Temizle" }));
    expect(lastAddress()).toBe("/tr/market");
  });

  it("the place of a range's message is there before the message", () => {
    draw(home());
    const form = panel().getByRole("textbox", { name: "Fiyat, USDT, En az" }).closest("form")!;
    const place = within(form).getByTestId("range-message");
    // Every message it can carry is laid out in it, unseen and unread.
    for (const text of ["En az, en çoktan büyük olamaz", "Yalnız sayı yaz"]) {
      const room = within(place).getByText(text);
      expect(room).toHaveClass("invisible");
      expect(room).toHaveAttribute("aria-hidden", "true");
    }
    fireEvent.change(within(form).getAllByRole("textbox")[0], { target: { value: "abc" } });
    fireEvent.submit(form);
    expect(within(place).getByRole("alert")).toHaveTextContent("Yalnız sayı yaz");
  });

  it("leaving a range with the mouse applies it after the click, not under it", () => {
    vi.useFakeTimers();
    try {
      const leave = (value: string, { pressing }: { pressing: boolean }) => {
        cleanup();
        nav.push.mockClear();
        draw(home());
        const price = panel().getByRole("textbox", { name: "Fiyat, USDT, En az" });
        const other = panel().getByRole("checkbox", { name: "Souvenir" });
        fireEvent.change(price, { target: { value } });
        if (pressing) fireEvent.pointerDown(other);
        fireEvent.blur(price, { relatedTarget: other });
        return other;
      };
      const pressed = leave("5", { pressing: true });
      expect(nav.push).not.toHaveBeenCalled();
      fireEvent.pointerUp(pressed);
      fireEvent.click(pressed);
      // The clicked filter first, then the range beside it; once.
      vi.runAllTimers();
      expect(nav.push.mock.calls.map(([address]) => address)).toEqual([
        "/tr/market?souvenir=true",
        "/tr/market?priceMin=5&souvenir=true",
      ]);
      // A click that leads elsewhere is not overtaken by the range.
      leave("6", { pressing: true });
      const link = screen.getAllByTestId("product-card")[0];
      link.addEventListener("click", (event) => event.preventDefault());
      fireEvent.pointerUp(link);
      fireEvent.click(link);
      vi.runAllTimers();
      expect(nav.push).not.toHaveBeenCalled();
      // Let go without a click: applied all the same.
      leave("7", { pressing: true });
      fireEvent.pointerUp(document.body);
      vi.runAllTimers();
      expect(lastAddress()).toContain("priceMin=7");
      // Without the mouse there is nothing to wait for.
      leave("8", { pressing: false });
      expect(lastAddress()).toContain("priceMin=8");
    } finally {
      vi.useRealTimers();
    }
  });

  it("a range left for a link goes back to what the address says", () => {
    vi.useFakeTimers();
    try {
      for (const [params, before] of [
        [{}, ""],
        [{ priceMin: "20" }, "20"],
      ] as const) {
        for (const [value, touch] of [
          ["60", false],
          ["abc", false],
          ["abc", true],
        ] as const) {
          cleanup();
          draw(home(), params);
          const price = panel().getByRole("textbox", { name: "Fiyat, USDT, En az" });
          const link = screen.getAllByTestId("product-card")[0];
          link.addEventListener("click", (event) => event.preventDefault());
          fireEvent.change(price, { target: { value } });
          // A touch lets go first; the field is left just before the click.
          fireEvent.pointerDown(link);
          if (touch) fireEvent.pointerUp(link);
          fireEvent.blur(price, { relatedTarget: link });
          if (!touch) fireEvent.pointerUp(link);
          fireEvent.click(link);
          vi.runAllTimers();
          expect(price).toHaveValue(before);
          expect(screen.queryByRole("alert")).toBeNull();
          expect(nav.push).not.toHaveBeenCalled();
        }
      }
    } finally {
      vi.useRealTimers();
    }
  });

  it("grid or rows is remembered for the next page", () => {
    draw(home());
    expect(screen.getAllByTestId("product-card")).toHaveLength(1);
    fireEvent.click(screen.getByRole("button", { name: "Satır" }));
    expect(screen.getAllByTestId("product-row")).toHaveLength(1);
    expect(screen.getByRole("button", { name: "Satır" })).toHaveAttribute("aria-pressed", "true");
    expect(document.cookie).toContain("sk_market_view=list");
    cleanup();
    draw(home(), {}, "list");
    expect(screen.getAllByTestId("product-row")).toHaveLength(1);
  });

  it("'be the first to sell' is said only when nothing is on sale and orders are taken", () => {
    const invitation = messages.marketHome.empty.description;
    draw(home({ items: 0 }));
    expect(screen.getByText(invitation)).toBeInTheDocument();
    const others: [MarketHomeAccess, Record<string, string>][] = [
      [home({ items: 0, status: { acceptsNewOrders: false } }), {}],
      [home({ items: 0 }), { statTrak: "true" }],
      [home({ items: 0, total: 3 }), { page: "9" }],
      [{ kind: "open", status: STATUS, products: null, reason: "server" }, {}],
      [{ kind: "open", status: STATUS, products: null, reason: "rateLimited" }, {}],
      [{ kind: "failed", reason: "server" }, {}],
    ];
    for (const [access, params] of others) {
      cleanup();
      draw(access, params);
      expect(screen.queryByText(invitation)).toBeNull();
    }
  });

  it("a page past the end leads back to the first", () => {
    draw(home({ items: 0, total: 3 }), { sort: "newest", page: "9" });
    expect(screen.getByRole("link", { name: "İlk sayfaya dön" })).toHaveAttribute(
      "href",
      "/tr/market?sort=newest",
    );
  });

  it("the time and the rate of the promises come from the settings", () => {
    draw(home({ status: { approvalTimeoutMinutes: 17, commissionRate: 0.035 } }));
    const introduction = screen.getByTestId("market-introduction");
    expect(introduction).toHaveTextContent("17 dakikada onay");
    expect(introduction).toHaveTextContent("%3,5 komisyonu");
  });

  it("choices are reported without what was chosen", () => {
    draw(home(), { category: "RIFLE" });
    for (const select of document.querySelectorAll("select[data-track]")) {
      expect(select).toHaveAttribute("data-track-detail", "");
    }
    expect(document.querySelectorAll("select[data-track]").length).toBeGreaterThan(1);
    expect(screen.getByRole("searchbox")).not.toHaveAttribute("data-track");
  });
});

describe("S25", () => {
  const offer = (over: Partial<MarketOffer> = {}): MarketOffer => ({
    listingId: "l1",
    price: "33.75",
    seller: seller(),
    wear: 0.2512,
    paintSeed: 412,
    phase: null,
    stickers: [],
    sellableNetworks: ["TRON"],
    isCheapest: true,
    isOwn: false,
    ...over,
  });
  const product = (
    offers: MarketOffer[] = [offer()],
    status: Partial<MarketStatus> = {},
  ): MarketPageAccess<MarketProductPage> => ({
    kind: "open",
    status: { ...STATUS, ...status },
    data: {
      product: {
        ...ITEM,
        category: "RIFLE",
        weapon: "AK-47",
        sellerCount: offers.length,
        wearMin: offers.length ? 0.2512 : null,
        wearMax: offers.length ? 0.31 : null,
      },
      cheapestOffer: offers.length
        ? {
            listingId: "l1",
            price: "33.75",
            commissionAmount: "0.68",
            network: "ETHEREUM",
            networkFeeAmount: "0.00",
            totalAmount: "34.43",
            seller: seller(),
            isOwn: offers.some((o) => o.isOwn && o.listingId === "l1"),
            severalNetworks: offers.some((o) => o.sellableNetworks.length > 1),
          }
        : null,
      offers: { items: offers, totalCount: offers.length, page: 1, pageSize: 20 },
    },
  });
  const draw = (
    access: MarketPageAccess<MarketProductPage>,
    sort: "price" | "wear" | "approvalTime" = "price",
  ) => show(<MarketProduct itemSlug={ITEM.itemSlug} access={access} query={{ sort, page: 1 }} />);
  const box = () => within(screen.getByTestId("cheapest-offer"));

  it("the box writes the network and the total the backend chose", () => {
    draw(product([offer({ sellableNetworks: ["TRON", "ETHEREUM"] })]));
    expect(box().getByTestId("cheapest-network")).toHaveTextContent("Ethereum (ERC-20)");
    expect(box().getByTestId("cheapest-total")).toHaveTextContent("34.43 USDT");
    expect(box().getByText("Komisyon (%2)").nextSibling).toHaveTextContent("0.68");
    expect(box().getByText("Ağ ücreti").nextSibling).toHaveTextContent("Yok");
    expect(box().getByText(messages.marketProduct.box.networkNote)).toBeInTheDocument();
    expectNoPrivateLink();
  });

  it("the note on several networks stays on a page without the cheapest row", async () => {
    const NOTE = messages.marketProduct.box.networkNote;
    const both = offer({ sellableNetworks: ["TRON", "ETHEREUM"] });
    const second = product([offer()]);
    if (second.kind !== "open") throw new Error();
    second.data.offers.items = [offer({ listingId: "l2", isCheapest: false })];
    second.data.cheapestOffer!.severalNetworks = null;
    const site = (access: MarketPageAccess<MarketProductPage>, page: number) => (
      <QueryClientProvider client={new QueryClient()}>
        <NextIntlClientProvider locale="tr" messages={messages}>
          <MarketProduct itemSlug={ITEM.itemSlug} access={access} query={{ sort: "price", page }} />
        </NextIntlClientProvider>
      </QueryClientProvider>
    );
    // Seen on the first page, remembered on the second.
    const { rerender } = render(site(product([both]), 1));
    expect(box().getByText(NOTE)).toBeInTheDocument();
    rerender(site(second, 2));
    expect(box().getByText(NOTE)).toBeInTheDocument();
    // Another offer is the cheapest now: nothing is known about it.
    const other = structuredClone(second);
    other.data.cheapestOffer!.listingId = "l9";
    rerender(site(other, 2));
    expect(box().queryByText(NOTE)).toBeNull();
    cleanup();
    // Opened at the second page: not known, not written.
    draw(second);
    expect(box().queryByText(NOTE)).toBeNull();
    cleanup();
    // The browser's own answer knows it.
    auth.isAuthenticated = true;
    const own = structuredClone(second);
    own.data.cheapestOffer!.severalNetworks = true;
    api.fetchMarketProduct.mockResolvedValue(own);
    draw(second);
    await waitFor(() => expect(box().getByText(NOTE)).toBeInTheDocument());
  });

  /** The page as the router draws it: one screen, one answer after another. */
  function walk() {
    const client = new QueryClient();
    const site = (
      access: MarketPageAccess<MarketProductPage>,
      sort: "price" | "wear",
      page: number,
    ) => (
      <QueryClientProvider client={client}>
        <NextIntlClientProvider locale="tr" messages={messages}>
          <MarketProduct itemSlug={ITEM.itemSlug} access={access} query={{ sort, page }} />
        </NextIntlClientProvider>
      </QueryClientProvider>
    );
    const { rerender } = render(<div />);
    return (
      access: MarketPageAccess<MarketProductPage>,
      sort: "price" | "wear" = "price",
      page = 1,
    ) => rerender(site(access, sort, page));
  }
  /** A page that does not carry the row of the cheapest offer. */
  const withoutRow = (
    change: Partial<NonNullable<MarketProductPage["cheapestOffer"]>> = {},
  ): MarketPageAccess<MarketProductPage> => {
    const access = product([offer()]);
    if (access.kind !== "open") throw new Error();
    access.data.offers.items = [offer({ listingId: "l2", isCheapest: false })];
    Object.assign(access.data.cheapestOffer!, { severalNetworks: null }, change);
    return access;
  };

  it("the note on several networks follows what was seen last", () => {
    const NOTE = messages.marketProduct.box.networkNote;
    const both = product([offer({ sellableNetworks: ["TRON", "ETHEREUM"] })]);
    const go = walk();
    // The same offer takes one network by the time its row is seen again.
    go(both);
    go(product([offer()]));
    go(withoutRow(), "price", 2);
    expect(box().queryByText(NOTE)).toBeNull();
    go(both);
    go(withoutRow(), "price", 2);
    expect(box().getByText(NOTE)).toBeInTheDocument();
  });

  it.each([{ network: "TRON" }, { totalAmount: "35.43" }])(
    "the note is forgotten when the offer changes: %j",
    (change) => {
      const NOTE = messages.marketProduct.box.networkNote;
      const go = walk();
      go(product([offer({ sellableNetworks: ["TRON", "ETHEREUM"] })]));
      go(withoutRow(change), "price", 2);
      expect(box().queryByText(NOTE)).toBeNull();
      // Forgotten, not hidden: the old values coming back say nothing either.
      go(withoutRow(), "price", 3);
      expect(box().queryByText(NOTE)).toBeNull();
    },
  );

  describe("one's own listing, once known", () => {
    const tokenOf = (sub: string, issue = 1) => `h.${btoa(JSON.stringify({ sub, issue }))}.s`;
    const signIn = (sub: string, issue = 1) => {
      auth.isAuthenticated = true;
      auth.accessToken = tokenOf(sub, issue);
    };
    const mine = product([offer({ isOwn: true })]);
    const silence = () => api.fetchMarketProduct.mockReturnValue(new Promise(() => {}));
    const expectOwn = (links: number) => {
      expect(screen.getAllByRole("link", { name: /^Düzenle/ })).toHaveLength(links);
      expect(screen.queryByRole("link", { name: /^Satın al: Ada, 33.75/ })).toBeNull();
    };
    const expectNotOwn = () => {
      expect(screen.queryByRole("link", { name: /^Düzenle/ })).toBeNull();
      expect(screen.getAllByRole("link", { name: /^Satın al/ })).toHaveLength(3);
    };
    async function learnt() {
      signIn("ada");
      api.fetchMarketProduct.mockResolvedValue(mine);
      const go = walk();
      go(product());
      await waitFor(() => expectOwn(3));
      silence();
      return go;
    }

    it("stays known in another order and on another page while the answer is awaited", async () => {
      const go = await learnt();
      go(product(), "wear");
      expectOwn(3);
      // Renewing the session is not another session.
      signIn("ada", 2);
      go(product(), "wear", 2);
      expectOwn(3);
      // Only that offer: the box says 'Düzenle', the row of another one does not.
      go(withoutRow(), "wear", 3);
      expect(box().getByRole("link", { name: /^Düzenle/ })).toBeInTheDocument();
      expect(screen.getAllByRole("link", { name: /^Düzenle/ })).toHaveLength(1);
    });

    it("is forgotten after signing out", async () => {
      const go = await learnt();
      auth.isAuthenticated = false;
      auth.accessToken = null;
      go(product(), "wear");
      expectNotOwn();
    });

    it("is forgotten when another account signs in, also at the same address", async () => {
      const go = await learnt();
      signIn("bora");
      go(product());
      expectNotOwn();
      go(product(), "wear");
      expectNotOwn();
    });

    it("another account never sees it where only the browser's answer is drawn", async () => {
      signIn("ada");
      api.fetchMarketProduct.mockResolvedValue(mine);
      const go = walk();
      go({ kind: "blocked" });
      await waitFor(() => expectOwn(3));
      silence();
      signIn("bora");
      go({ kind: "blocked" }, "wear");
      expect(screen.queryByRole("link", { name: /^Düzenle/ })).toBeNull();
    });
  });

  it("signed out, 'Satın al' comes back to the same offer after sign-in", () => {
    draw(product());
    const back = encodeURIComponent("/tr/market/checkout/l1");
    const buttons = screen.getAllByRole("link", { name: "Satın al: Ada, 33.75 USDT" });
    expect(buttons).toHaveLength(3); // kutu, tablo, kart
    for (const button of buttons) {
      expect(button).toHaveAttribute("href", `/tr/auth/login?returnUrl=${back}`);
    }
    cleanup();
    auth.isAuthenticated = true;
    api.fetchMarketProduct.mockReturnValue(new Promise(() => {}));
    draw(product());
    expect(screen.getAllByRole("link", { name: /^Satın al/ })[0]).toHaveAttribute(
      "href",
      "/tr/market/checkout/l1",
    );
  });

  it("another order changes the rows, not whose tag 'En ucuz' is", () => {
    draw(
      product([
        offer({ listingId: "fast", price: "40.00", isCheapest: false }),
        offer({ listingId: "l1" }),
      ]),
      "approvalTime",
    );
    const tags = screen
      .getAllByTestId("offer-row")
      .map((row) => within(row).queryByText("En ucuz") !== null);
    expect(tags).toEqual([false, true]);
    fireEvent.change(screen.getByTestId("market-sort"), { target: { value: "wear" } });
    expect(nav.push).toHaveBeenLastCalledWith("/tr/market/items/ak-47-redline?sort=wear", {
      scroll: false,
    });
  });

  it("one's own listing says 'Düzenle' everywhere once the browser has asked", async () => {
    auth.isAuthenticated = true;
    api.fetchMarketProduct.mockResolvedValue(product([offer({ isOwn: true })]));
    draw(product());
    await waitFor(() => expect(screen.getAllByRole("link", { name: /^Düzenle/ })).toHaveLength(3));
    expect(screen.queryByRole("link", { name: /^Satın al/ })).toBeNull();
    expect(screen.getAllByText("Senin ilanın")).toHaveLength(2);
    for (const link of screen.getAllByRole("link", { name: /^Düzenle/ })) {
      expect(link).toHaveAttribute("href", "/tr/market/selling");
    }
  });

  it("the browser's failure leaves the server's page on the screen", async () => {
    auth.isAuthenticated = true;
    api.fetchMarketProduct.mockResolvedValue({ kind: "failed", reason: "server" });
    draw(product());
    await waitFor(() => expect(api.fetchMarketProduct).toHaveBeenCalled());
    await waitFor(() => expect(screen.getByTestId("cheapest-offer")).toBeInTheDocument());
    expect(screen.getAllByTestId("offer-row")).toHaveLength(1);
  });

  it("details: pattern, phase and the stickers' names", () => {
    draw(product([offer({ phase: "Phase 2", stickers: [{ name: "Crown (Foil)" }] })]));
    const row = within(screen.getByTestId("offer-row"));
    expect(row.getByText(/Phase 2/)).toHaveTextContent("Desen 412 · Phase 2");
    expect(row.getByTestId("stickers")).toHaveTextContent("1 çıkartma");
    expect(row.getByText("Crown (Foil)")).toBeInTheDocument();
  });

  it("nobody sells it: one sentence and similar items, no table", () => {
    draw(product([]));
    expect(box().getByText("Şu an satan yok.")).toBeInTheDocument();
    expect(box().getByRole("link", { name: "Benzer eşyalara bak" })).toHaveAttribute(
      "href",
      "/tr/market?category=RIFLE&weapon=AK-47",
    );
    expect(screen.queryByTestId("offer-row")).toBeNull();
  });

  it("no new orders: the rows stay, nothing can be bought", () => {
    draw(product([offer()], { acceptsNewOrders: false }));
    expect(screen.getByText(messages.marketHome.congested)).toBeInTheDocument();
    expect(screen.getAllByTestId("offer-row")).toHaveLength(1);
    expect(screen.queryByRole("link", { name: /^Satın al/ })).toBeNull();
  });

  it("closed, blocked, not found, too many requests and our fault", () => {
    draw({ kind: "closed" });
    expect(screen.getByTestId("market-closed")).toBeInTheDocument();
    cleanup();
    draw({ kind: "blocked" });
    expect(screen.getByText(messages.auth.geoBlock.title)).toBeInTheDocument();
    expect(screen.queryByTestId("market-header")).toBeNull();
    cleanup();
    draw({ kind: "notFound" });
    expect(screen.getByText("Ürün bulunamadı")).toBeInTheDocument();
    cleanup();
    draw({ kind: "failed", reason: "rateLimited" });
    expect(screen.getByText(messages.marketCommon.failed.rateLimited)).toBeInTheDocument();
    cleanup();
    draw({ kind: "failed", reason: "server" });
    fireEvent.click(screen.getByRole("button", { name: messages.common.retry }));
    expect(nav.refresh).toHaveBeenCalledOnce();
  });
});

describe("S26", () => {
  const LISTING = {
    ...ITEM,
    listingId: "l1",
    price: "33.75",
    wear: 0.2512,
  };
  const page = (over: Partial<MarketSellerPage> = {}, total = 1) =>
    ({
      kind: "open",
      status: STATUS,
      data: {
        seller: seller(),
        memberSince: "2026-03",
        labels: ["STEAM_SIGN_IN", "MOBILE_AUTHENTICATOR", "SELLING_NOW"],
        isOwn: false,
        listings: { items: total ? [LISTING] : [], totalCount: total, page: 1, pageSize: 20 },
        ...over,
      },
    }) satisfies MarketPageAccess<MarketSellerPage>;
  const draw = (access: MarketPageAccess<MarketSellerPage>) =>
    show(<MarketSeller sellerId={ID} access={access} page={1} />);

  it("writes the labels, the measures and since when, without a private link", () => {
    draw(page());
    expect(screen.getByRole("heading", { level: 1 })).toHaveTextContent("Ada");
    expect(screen.getByText("Mart 2026'dan beri üye")).toBeInTheDocument();
    for (const label of Object.values(messages.marketSeller.labels)) {
      expect(screen.getByText(label)).toBeInTheDocument();
    }
    expect(screen.getByTestId("measure-score")).toHaveTextContent("4,8");
    expect(screen.getByTestId("measure-approval")).toHaveTextContent("4 dk");
    expect(screen.getByTestId("measure-delivery")).toHaveTextContent("%98");
    expect(screen.getByTestId("listing-card")).toHaveAttribute(
      "href",
      `/tr/auth/login?returnUrl=${encodeURIComponent("/tr/market/checkout/l1")}`,
    );
    expectNoPrivateLink();
  });

  it.each([
    ["2023-01", "Ocak 2023'ten beri üye"],
    ["2026-01", "Ocak 2026'dan beri üye"],
    ["2027-01", "Ocak 2027'den beri üye"],
    ["2030-01", "Ocak 2030'dan beri üye"],
  ])("%s reads %s", (memberSince, text) => {
    draw(page({ memberSince }));
    expect(screen.getByText(text)).toBeInTheDocument();
  });

  it("a new seller: words instead of zero, 'Yeni satıcı' once", () => {
    const fresh = { reputationScore: null, averageApprovalSeconds: null, deliveryRate: null };
    draw(page({ seller: seller(fresh), labels: ["STEAM_SIGN_IN", "SOMETHING_NEW"] }));
    expect(screen.getByTestId("measure-score")).toHaveTextContent(
      messages.marketCommon.seller.noScore,
    );
    expect(screen.getAllByText(messages.marketCommon.seller.newSeller)).toHaveLength(1);
    expect(screen.queryByText(/SOMETHING_NEW/)).toBeNull();
  });

  it("without listings no reason is written, whatever it is", () => {
    draw(page({ labels: ["STEAM_SIGN_IN"] }, 0));
    const listings = screen.getByRole("region", { name: "İlanları" });
    expect(listings.textContent).toBe("İlanlarıŞu an satışta ilanı yok.");
  });

  it("no new orders: the cards stay and lead to the product, nothing calls to buy", async () => {
    const congested = { ...page(), status: { ...STATUS, acceptsNewOrders: false } };
    draw(congested);
    const card = () => screen.getByTestId("listing-card");
    expect(card()).toHaveAttribute("href", "/tr/market/items/ak-47-redline");
    expect(card()).toHaveAttribute("data-track", "MARKET_PRODUCT_OPEN");
    expect(card()).toHaveTextContent("33.75 USDT");
    expect(screen.queryByText("Hemen al")).toBeNull();
    expect(screen.getByText(messages.marketHome.congested)).toBeInTheDocument();
    cleanup();
    auth.isAuthenticated = true;
    api.fetchMarketSeller.mockResolvedValue({
      ...congested,
      data: { ...congested.data, isOwn: true },
    });
    draw(congested);
    await waitFor(() => expect(card()).toHaveTextContent("Düzenle"));
    expect(card()).toHaveAttribute("href", "/tr/market/selling");
  });

  it("one's own profile says how buyers see it and leads to the selling page", async () => {
    auth.isAuthenticated = true;
    api.fetchMarketSeller.mockResolvedValue(page({ isOwn: true }));
    draw(page());
    expect(screen.queryByTestId("own-profile")).toBeNull();
    await waitFor(() => expect(screen.getByTestId("own-profile")).toBeInTheDocument());
    expect(screen.getByTestId("listing-card")).toHaveAttribute("href", "/tr/market/selling");
    expect(screen.getByTestId("listing-card")).toHaveTextContent("Düzenle");
  });

  it("one's own profile stays known on its next page while the answer is awaited", async () => {
    auth.isAuthenticated = true;
    auth.accessToken = `h.${btoa(JSON.stringify({ sub: "ada" }))}.s`;
    api.fetchMarketSeller.mockResolvedValue(page({ isOwn: true }));
    const client = new QueryClient();
    const site = (number: number) => (
      <QueryClientProvider client={client}>
        <NextIntlClientProvider locale="tr" messages={messages}>
          <MarketSeller sellerId={ID} access={page()} page={number} />
        </NextIntlClientProvider>
      </QueryClientProvider>
    );
    const { rerender } = render(site(1));
    await waitFor(() => expect(screen.getByTestId("own-profile")).toBeInTheDocument());
    api.fetchMarketSeller.mockReturnValue(new Promise(() => {}));
    rerender(site(2));
    expect(screen.getByTestId("own-profile")).toBeInTheDocument();
    expect(screen.getByTestId("listing-card")).toHaveTextContent("Düzenle");
    auth.isAuthenticated = false;
    auth.accessToken = null;
    rerender(site(2));
    expect(screen.queryByTestId("own-profile")).toBeNull();
  });

  it("not found, blocked and too many requests", () => {
    draw({ kind: "notFound" });
    expect(screen.getByText("Satıcı bulunamadı")).toBeInTheDocument();
    cleanup();
    draw({ kind: "blocked" });
    expect(screen.getByText(messages.auth.geoBlock.title)).toBeInTheDocument();
    cleanup();
    draw({ kind: "failed", reason: "rateLimited" });
    expect(screen.getByText(messages.marketCommon.failed.rateLimited)).toBeInTheDocument();
  });

  it("a refused country asks again only for a signed-in visitor", async () => {
    draw({ kind: "blocked" });
    expect(api.fetchMarketSeller).not.toHaveBeenCalled();
    cleanup();
    auth.isAuthenticated = true;
    api.fetchMarketSeller.mockResolvedValue(page());
    draw({ kind: "blocked" });
    await waitFor(() => expect(screen.getByTestId("listing-card")).toBeInTheDocument());
  });
});

it("the empty query is the page without an address", () => {
  expect(parseMarketHomeQuery({})).toEqual(EMPTY_HOME_QUERY);
});
