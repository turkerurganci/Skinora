import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { NextIntlClientProvider } from "next-intl";
import messages from "@/i18n/messages/tr.json";
import { Header } from "@/components/layout/Header";
import { LandingPage } from "@/components/landing/LandingPage";
import { ItemImage } from "@/components/ui/ItemImage";
import { SiteStateProvider } from "@/lib/site/SiteState";
import { EMPTY_HOME_QUERY } from "@/lib/market/homeQuery";
import type { MarketHomeAccess, MarketStatus } from "@/lib/market/types";
import {
  AvailabilitySwitch,
  MarketFooter,
  MarketHeader,
  MarketHome,
  MarketTag,
  NetworkChoice,
  OrderProgress,
  ProductCard,
  SellerMetrics,
  SellerName,
  WearBar,
  sellerMetrics,
} from ".";

const nav = vi.hoisted(() => ({
  replace: vi.fn(),
  push: vi.fn(),
  refresh: vi.fn(),
  path: "/tr/market",
  search: "",
}));
vi.mock("next/navigation", () => ({
  useRouter: () => ({ replace: nav.replace, push: nav.push, refresh: nav.refresh }),
  usePathname: () => nav.path,
  useSearchParams: () => new URLSearchParams(nav.search),
  useParams: () => ({ locale: "tr" }),
  redirect: vi.fn(),
  permanentRedirect: vi.fn(),
  notFound: vi.fn(),
}));

const auth = vi.hoisted(() => ({
  isAuthenticated: false,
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
const fetchMarketHome = vi.hoisted(() => vi.fn());
vi.mock("@/lib/api/market", () => ({ fetchMarketHome }));

function show(ui: React.ReactElement, marketplaceOpen = true) {
  return render(
    <QueryClientProvider client={new QueryClient()}>
      <NextIntlClientProvider locale="tr" messages={messages}>
        <SiteStateProvider marketplaceOpen={marketplaceOpen} initialTheme="light">
          {ui}
        </SiteStateProvider>
      </NextIntlClientProvider>
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  Object.assign(auth, { isAuthenticated: false, isSuspended: false, isAdmin: false });
  Object.assign(nav, { path: "/tr/market", search: "" });
});
afterEach(() => {
  cleanup();
  vi.clearAllMocks();
});

const STATUS: MarketStatus = {
  isOpen: true,
  acceptsNewOrders: true,
  networks: [],
  commissionRate: 0.02,
  approvalTimeoutMinutes: 45,
  paymentTimeoutMinutes: 30,
  deliveryTimeoutMinutes: 720,
  listingLifetimeDays: 30,
  settlementDays: 7,
  minPrice: "10.00",
  maxPrice: "2900.00",
};
const PRODUCT = {
  itemSlug: "ak-47-redline",
  name: "AK-47 | Redline",
  exterior: "FIELD_TESTED",
  isStatTrak: true,
  isSouvenir: false,
  rarity: "Classified",
  imageUrl: null,
  lowestPrice: "1240.00",
  sellerCount: 3,
};
const ALL = EMPTY_HOME_QUERY;
const open = (items = [PRODUCT], status: Partial<MarketStatus> = {}): MarketHomeAccess => ({
  kind: "open",
  status: { ...STATUS, ...status },
  products: { items, exteriorCounts: {}, totalCount: items.length, page: 1, pageSize: 24 },
});

describe("MarketHeader (04 §7.8)", () => {
  it("sends a signed-out visitor through sign-in and back to selling", () => {
    show(<MarketHeader />);
    expect(screen.getByTestId("market-sell")).toHaveAttribute(
      "href",
      "/tr/auth/login?returnUrl=%2Ftr%2Fmarket%2Fsell",
    );
    expect(screen.getByTestId("market-private-sale")).toHaveAttribute("href", "/tr/private-sale");
    expect(screen.queryByTestId("nav-notifications")).toBeNull();
    expect(screen.queryByTestId("user-menu")).toBeNull();
  });

  it("brings the visitor back to the page they signed in from, and from / to the marketplace", () => {
    nav.search = "category=RIFLE";
    show(<MarketHeader />);
    expect(screen.getByTestId("header-sign-in")).toHaveAttribute(
      "href",
      `/tr/auth/login?returnUrl=${encodeURIComponent("/tr/market?category=RIFLE")}`,
    );
    cleanup();
    Object.assign(nav, { path: "/tr", search: "" });
    show(<MarketHeader />);
    expect(screen.getByTestId("header-sign-in")).toHaveAttribute(
      "href",
      "/tr/auth/login?returnUrl=%2Ftr%2Fmarket",
    );
  });

  // 04 §7.8: 1024 px'in altında üst iki satır sayfayla kayar, kategori satırı kalır.
  it("below 1024 px the rows above the categories scroll away and come back for the keyboard", () => {
    show(<MarketHeader />);
    const header = screen.getByTestId("market-header");
    const above = screen.getByTestId("market-categories").previousElementSibling!;
    expect(header).toHaveClass("sticky", "top-0", "max-lg:has-[:focus-visible]:top-0");
    // As far up as the rows are high.
    const height = [...above.classList].find((name) => /^h-\d+$/.test(name))!;
    expect(header).toHaveClass(`max-lg:-top-${height.slice(2)}`);
  });

  it("gives a signed-in user selling, notifications and the whole menu", () => {
    Object.assign(auth, { isAuthenticated: true, isAdmin: true });
    show(<MarketHeader unreadNotifications={2} />);
    expect(screen.getByTestId("market-sell")).toHaveAttribute("href", "/tr/market/sell");
    expect(screen.getByTestId("market-private-sale")).toHaveAttribute("href", "/tr/dashboard");
    expect(screen.queryByTestId("header-sign-in")).toBeNull();
    expect(screen.getByTestId("nav-notifications")).toHaveAccessibleName(/2/);
    fireEvent.click(screen.getByTestId("user-menu"));
    const hrefs = within(screen.getByRole("menu"))
      .getAllByRole("menuitem")
      .map((item) => item.getAttribute("href"));
    expect(hrefs).toEqual([
      "/tr/market/orders",
      "/tr/market/selling",
      "/tr/dashboard",
      "/tr/admin/dashboard",
      "/tr/profile",
      "/tr/settings",
      "/tr/support",
      null, // çıkış düğmesi
    ]);
  });

  it("marks the open category and searches by address", () => {
    nav.search = "category=KNIFE";
    show(<MarketHeader />);
    const categories = within(screen.getByTestId("market-categories"));
    expect(categories.getByRole("link", { current: "page" })).toHaveTextContent("Bıçak");
    const box = screen.getByRole("searchbox", { name: messages.marketCommon.search.label });
    fireEvent.change(box, { target: { value: " ak 47 " } });
    fireEvent.submit(screen.getByRole("search"));
    expect(nav.push).toHaveBeenLastCalledWith("/tr/market?q=ak+47");
    fireEvent.change(box, { target: { value: "a" } });
    fireEvent.submit(screen.getByRole("search"));
    expect(nav.push).toHaveBeenLastCalledWith("/tr/market");
  });
});

describe("MarketHome (S24)", () => {
  it("draws the introduction from the settings and a card per product", () => {
    show(<MarketHome access={open()} query={ALL} />);
    expect(screen.getByRole("heading", { level: 1 })).toHaveTextContent(
      messages.marketHome.banner.title,
    );
    expect(screen.getByText("45 dakikada onay")).toBeInTheDocument();
    expect(screen.getByText(/%2 komisyonu/)).toBeInTheDocument();
    expect(screen.getAllByTestId("product-card")).toHaveLength(1);
  });

  it("hides the introduction while searching and offers a way out of no results", () => {
    show(<MarketHome access={open([])} query={{ ...ALL, q: "zzz" }} />);
    expect(screen.queryByTestId("market-introduction")).toBeNull();
    expect(screen.getByRole("link", { name: "Süzgeçleri temizle" })).toHaveAttribute(
      "href",
      "/tr/market",
    );
  });

  it("invites to sell when empty, but not while no order is accepted", () => {
    show(<MarketHome access={open([])} query={ALL} />);
    expect(screen.getByText(messages.marketHome.empty.description)).toBeInTheDocument();
    cleanup();
    show(<MarketHome access={open([], { acceptsNewOrders: false })} query={ALL} />);
    expect(screen.getByText(messages.marketHome.congested)).toBeInTheDocument();
    expect(screen.queryByText(messages.marketHome.empty.description)).toBeNull();
  });

  it("closed: one sentence; the two links only for a signed-in user", () => {
    show(<MarketHome access={{ kind: "closed" }} query={ALL} />);
    const links = () => within(screen.getByTestId("market-closed")).queryAllByRole("link");
    expect(links()).toHaveLength(0);
    cleanup();
    auth.isAuthenticated = true;
    show(<MarketHome access={{ kind: "closed" }} query={ALL} />);
    expect(links().map((l) => l.getAttribute("href"))).toEqual([
      "/tr/market/orders",
      "/tr/dashboard",
    ]);
  });

  it("failed: says so and asks again", () => {
    show(<MarketHome access={{ kind: "failed", reason: "server" }} query={ALL} />);
    fireEvent.click(screen.getByRole("button", { name: messages.common.retry }));
    expect(nav.refresh).toHaveBeenCalledOnce();
  });

  it("a list that did not come: wait when there were too many requests, else our fault", () => {
    const access = { kind: "open", status: STATUS, products: null } as const;
    show(<MarketHome access={{ ...access, reason: "rateLimited" }} query={ALL} />);
    expect(screen.getByText(messages.marketCommon.failed.rateLimited)).toBeInTheDocument();
    expect(screen.queryByText(messages.marketCommon.failed.message)).toBeNull();
    cleanup();
    show(<MarketHome access={{ ...access, reason: "server" }} query={ALL} />);
    expect(screen.getByText(messages.marketCommon.failed.message)).toBeInTheDocument();
  });

  it("blocked: S03a without the marketplace; a signed-in user is asked for again", async () => {
    show(<MarketHome access={{ kind: "blocked" }} query={ALL} />);
    expect(screen.getByText(messages.auth.geoBlock.title)).toBeInTheDocument();
    expect(screen.queryByTestId("market-header")).toBeNull();
    expect(fetchMarketHome).not.toHaveBeenCalled();
    cleanup();
    auth.isAuthenticated = true;
    fetchMarketHome.mockResolvedValue(open());
    show(<MarketHome access={{ kind: "blocked" }} query={ALL} />);
    await waitFor(() => expect(screen.getByTestId("product-card")).toBeInTheDocument());
  });

  it("sends a signed-in user from / to the dashboard and leaves /market alone", () => {
    auth.isAuthenticated = true;
    show(<MarketHome access={open()} query={ALL} redirectSignedIn />);
    expect(nav.replace).toHaveBeenCalledWith("/tr/dashboard");
    expect(screen.queryByTestId("product-card")).toBeNull();
    cleanup();
    nav.replace.mockClear();
    show(<MarketHome access={open()} query={ALL} />);
    expect(nav.replace).not.toHaveBeenCalled();
  });

  it("a suspended user browses under the suspended header", () => {
    Object.assign(auth, { isAuthenticated: true, isSuspended: true });
    const { container } = show(<MarketHome access={open()} query={ALL} />);
    expect(container.querySelector("[data-suspended]")).not.toBeNull();
    expect(screen.queryByTestId("market-header")).toBeNull();
    expect(screen.getByTestId("product-card")).toBeInTheDocument();
  });
});

describe("private-sale pages beside the marketplace", () => {
  it("the P2P header carries marketplace links only while it is open", () => {
    auth.isAuthenticated = true;
    show(<Header />, false);
    fireEvent.click(screen.getByTestId("user-menu"));
    expect(document.querySelector('a[href*="/market"]')).toBeNull();
    cleanup();
    show(<Header />, true);
    expect(screen.getByTestId("nav-market")).toHaveAttribute("href", "/tr/market");
    fireEvent.click(screen.getByTestId("user-menu"));
    expect(screen.getByTestId("nav-market-orders")).toHaveAttribute("href", "/tr/market/orders");
    expect(screen.getByTestId("nav-market-selling")).toHaveAttribute("href", "/tr/market/selling");
  });

  // 04 §9.1: 768–1023 px'te satır "Yeni işlem" düğmesinin altına giriyordu.
  it.each([
    [true, "lg"],
    [false, "md"],
  ])("open=%s: row and menu change places at the same width (%s)", (isOpen, width) => {
    Object.assign(auth, { isAuthenticated: true, isAdmin: true });
    show(<Header />, isOpen);
    const breakpoints = (element: HTMLElement) =>
      [...element.classList].filter((name) => /^(sm|md|lg|xl):(flex|hidden)$/.test(name));
    expect(screen.getByTestId("nav-row")).toHaveClass("hidden");
    expect(breakpoints(screen.getByTestId("nav-row"))).toEqual([`${width}:flex`]);
    fireEvent.click(screen.getByTestId("user-menu"));
    expect(breakpoints(screen.getByTestId("nav-row-in-menu"))).toEqual([`${width}:hidden`]);
    if (isOpen) {
      expect(breakpoints(screen.getByTestId("nav-market-menu"))).toEqual(["lg:hidden"]);
    } else {
      expect(screen.queryByTestId("nav-market-menu")).toBeNull();
    }
  });

  it("the public menu points at the page the introduction is on", () => {
    show(<Header />, false);
    expect(document.querySelector('a[href="/tr#fees"]')).not.toBeNull();
    cleanup();
    show(<Header />, true);
    expect(document.querySelector('a[href="/tr/private-sale#fees"]')).not.toBeNull();
  });

  it("the introduction stays for a signed-in user only at /private-sale", () => {
    auth.isAuthenticated = true;
    show(<LandingPage redirectSignedIn={false} />);
    expect(document.getElementById("how-it-works")).not.toBeNull();
    expect(nav.replace).not.toHaveBeenCalled();
    cleanup();
    show(<LandingPage />);
    expect(document.getElementById("how-it-works")).toBeNull();
    expect(nav.replace).toHaveBeenCalledWith("/tr/dashboard");
  });

  it("the footer says there is no tie to Valve", () => {
    show(<MarketFooter />);
    expect(screen.getByText(messages.marketCommon.footer.disclaimer)).toBeInTheDocument();
  });
});

describe("components (04 §11.9)", () => {
  it("a product card is one link that says the rarity, the variant and the price", () => {
    show(<ProductCard product={PRODUCT} />);
    const card = screen.getByRole("link");
    expect(card).toHaveAttribute("href", "/tr/market/items/ak-47-redline");
    expect(card).toHaveTextContent("Nadirlik: Classified");
    expect(card).toHaveTextContent("StatTrak™ · Görevde kullanılmış");
    expect(card).toHaveTextContent("1,240.00 USDT");
    expect(card.querySelector("[data-backdrop]")).toHaveAttribute("data-backdrop", "stage");
  });

  it("an item image is the private-sale one unless a page asks for the stage", () => {
    const { container } = show(<ItemImage name="AK-47 | Redline" type="Classified Rifle" />);
    const image = container.querySelector("[data-rarity]")!;
    expect(image).not.toHaveAttribute("data-backdrop");
    expect(image).not.toHaveClass("item-stage");
    expect(image).toHaveClass("border", "bg-surface-2", "h-24", "w-full");
    // Işık ve alt şerit.
    expect(image.querySelectorAll(":scope > div[aria-hidden]")).toHaveLength(2);
  });

  it.each([
    [1, 1],
    [60, 1],
    [61, 2],
    [120, 2],
  ])("an approval time of %s seconds reads %s min: never faster than it is", (seconds, minutes) => {
    expect(sellerMetrics(metric({ averageApprovalSeconds: seconds }))).toContainEqual({
      kind: "approval",
      minutes,
    });
  });

  const metric = (over: object) => ({
    reputationScore: 4.8,
    completedSaleCount: 5,
    averageApprovalSeconds: 61,
    deliveryRate: 0.985,
    ...over,
  });
  it.each<[string, object, string[]]>([
    ["all three", {}, ["score", "sales", "approval", "delivery"]],
    ["no score", { reputationScore: null }, ["noScore", "sales", "approval", "delivery"]],
    [
      "no approval time",
      { averageApprovalSeconds: null },
      ["score", "sales", "delivery", "newSeller"],
    ],
    ["no delivery rate", { deliveryRate: null }, ["score", "sales", "approval", "newSeller"]],
    [
      "none",
      { reputationScore: null, averageApprovalSeconds: null, deliveryRate: null },
      ["noScore", "sales", "newSeller"],
    ],
  ])("seller metrics with %s", (_, over, expected) => {
    show(<SellerMetrics seller={metric(over)} />);
    const items = screen.getAllByRole("listitem");
    expect(items.map((li) => li.getAttribute("data-metric"))).toEqual(expected);
    // Kriter 8: "Yeni satıcı" hiçbir hâlde iki kez yazmaz.
    expect(screen.queryAllByText(messages.marketCommon.seller.newSeller).length).toBeLessThan(2);
  });

  it("a seller without a name or letter still has both, and never an image", () => {
    const { container } = show(<SellerName seller={{ displayName: null, initial: null }} />);
    expect(screen.getByText(messages.marketCommon.seller.fallbackName)).toBeInTheDocument();
    expect(container.querySelector("img")).toBeNull();
  });

  it("one open network is plain text, two are a choice", () => {
    const onChange = vi.fn();
    const tron = { network: "TRON", acceptsNewOrders: true };
    const ethereum = { network: "ETHEREUM", acceptsNewOrders: true };
    show(<NetworkChoice networks={[ethereum]} value="ETHEREUM" onChange={onChange} />);
    expect(screen.getByTestId("network-text")).toHaveTextContent("Ethereum (ERC-20)");
    expect(screen.queryByRole("radio")).toBeNull();
    cleanup();
    show(<NetworkChoice networks={[tron, ethereum]} value="TRON" onChange={onChange} />);
    fireEvent.click(screen.getByRole("radio", { name: "Ethereum (ERC-20)" }));
    expect(onChange).toHaveBeenCalledWith("ETHEREUM");
    cleanup();
    const paused = { ...ethereum, acceptsNewOrders: false };
    show(<NetworkChoice networks={[tron, paused]} value="TRON" onChange={onChange} />);
    expect(screen.getByRole("radio", { name: /Ethereum/ })).toBeDisabled();
    cleanup();
    show(<NetworkChoice networks={[]} value={null} onChange={onChange} />);
    expect(screen.getByTestId("network-text")).toHaveTextContent(
      messages.marketCommon.network.none,
    );
  });

  it("the wear bar: position in the class, value in text", () => {
    show(<WearBar wear={0.265} exterior="FIELD_TESTED" />);
    expect(parseFloat(screen.getByTestId("wear-mark").style.left)).toBeCloseTo(50);
    expect(screen.getByText("Aşınma 0.2650")).toBeInTheDocument();
  });

  it("the order progress says every step's state in words", () => {
    const states = () => screen.getAllByRole("listitem").map((li) => li.getAttribute("data-state"));
    show(<OrderProgress step="payment" remaining="12:40" />);
    expect(states()).toEqual(["done", "done", "current", "pending", "pending"]);
    expect(screen.getByRole("listitem", { current: "step" })).toHaveTextContent("12:40");
    cleanup();
    show(<OrderProgress step="approval" stopped remaining="12:40" />);
    expect(states()).toEqual(["done", "stopped", "pending", "pending", "pending"]);
    expect(screen.queryByText("12:40")).toBeNull();
    expect(screen.getByText(/burada durdu/)).toBeInTheDocument();
    cleanup();
    show(<OrderProgress step="completed" />);
    expect(states()).toEqual(Array(5).fill("done"));
  });

  it("the availability switch is a switch and says its state", () => {
    const onChange = vi.fn();
    show(<AvailabilitySwitch on={false} onChange={onChange} />);
    const control = screen.getByRole("switch", { name: "Satıştayım" });
    expect(control).toHaveAttribute("aria-checked", "false");
    expect(control).toHaveTextContent("Kapalı");
    fireEvent.click(control);
    expect(onChange).toHaveBeenCalledWith(true);
  });

  it("a tag carries its text", () => {
    show(<MarketTag kind="ownCheapest" />);
    expect(screen.getByText("En ucuz sensin")).toBeInTheDocument();
  });
});
