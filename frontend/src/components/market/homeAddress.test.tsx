import { useSyncExternalStore } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, cleanup, fireEvent, render, screen, within } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { NextIntlClientProvider } from "next-intl";
import messages from "@/i18n/messages/tr.json";
import { EMPTY_HOME_QUERY, parseMarketHomeQuery } from "@/lib/market/homeQuery";
import { SiteStateProvider } from "@/lib/site/SiteState";
import type { MarketHomeAccess } from "@/lib/market/types";
import { MarketHome } from ".";
import { MarketFilters } from "./MarketFilters";

/**
 * T209 — S24 is drawn at two addresses. The first change at `/` moves to
 * `/market`, where the whole screen is built anew; these tests go through that
 * move, as the router does.
 */

const site = vi.hoisted(() => ({
  address: "/tr",
  /** False: a navigation has started and has not arrived yet. */
  arrives: true,
  redraw: () => {},
  move(address: string) {
    site.address = address;
    site.redraw();
  },
  push(address: string) {
    if (site.arrives) site.move(address);
  },
}));
vi.mock("next/navigation", () => ({
  useRouter: () => ({ push: site.push, replace: vi.fn(), refresh: vi.fn() }),
  usePathname: () => site.address.split("?")[0],
  useSearchParams: () => new URLSearchParams(site.address.split("?")[1]),
  useParams: () => ({ locale: "tr" }),
  notFound: vi.fn(),
  redirect: vi.fn(),
  permanentRedirect: vi.fn(),
}));
vi.mock("@/lib/stores/auth-store", () => ({
  useAuthStore: (selector: (s: Record<string, unknown>) => unknown) =>
    selector({ isAuthenticated: false }),
}));

const ACCESS: MarketHomeAccess = {
  kind: "open",
  status: {
    isOpen: true,
    acceptsNewOrders: true,
    networks: [{ network: "TRON", acceptsNewOrders: true }],
    commissionRate: 0.02,
    approvalTimeoutMinutes: 30,
    paymentTimeoutMinutes: 30,
    deliveryTimeoutMinutes: 720,
    listingLifetimeDays: 30,
    settlementDays: 7,
    minPrice: "10.00",
    maxPrice: "2900.00",
  },
  products: {
    items: Array.from({ length: 20 }, (_, index) => ({
      itemSlug: `p${index}`,
      name: "AK-47 | Redline",
      exterior: "FIELD_TESTED",
      isStatTrak: false,
      isSouvenir: false,
      rarity: "Classified",
      imageUrl: null,
      lowestPrice: "33.75",
      sellerCount: 2,
    })),
    exteriorCounts: {},
    totalCount: 45,
    page: 1,
    pageSize: 20,
  },
};

function Site() {
  const address = useSyncExternalStore(
    (redraw) => {
      site.redraw = redraw;
      return () => {};
    },
    () => site.address,
  );
  const [path, search] = address.split("?");
  if (path !== "/tr" && path !== "/tr/market") return <p>elsewhere</p>;
  const query = parseMarketHomeQuery(Object.fromEntries(new URLSearchParams(search)));
  return <MarketHome key={path} access={ACCESS} query={query} initialView="grid" />;
}

let width: number;
let widthListeners: Set<() => void>;
function resize(to: number) {
  width = to;
  act(() => widthListeners.forEach((listener) => listener()));
}

function start(address: string, at: number) {
  site.address = address;
  width = at;
  render(
    <QueryClientProvider client={new QueryClient()}>
      <NextIntlClientProvider locale="tr" messages={messages}>
        <SiteStateProvider marketplaceOpen initialTheme="light">
          <Site />
        </SiteStateProvider>
      </NextIntlClientProvider>
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  site.arrives = true;
  widthListeners = new Set();
  document.cookie = "sk_market_view=; path=/; max-age=0";
  vi.stubGlobal("matchMedia", (media: string) => ({
    media,
    get matches() {
      return width >= Number(/min-width: (\d+)px/.exec(media)?.[1]);
    },
    addEventListener: (_: string, listener: () => void) => widthListeners.add(listener),
    removeEventListener: (_: string, listener: () => void) => widthListeners.delete(listener),
  }));
});
afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

const NARROW = 375;
const WIDE = 1280;
const panel = () => screen.getByTestId("market-filters");
const statTrak = () => within(panel()).getByRole("checkbox", { name: "StatTrak™" });
const openPanel = () => fireEvent.click(screen.getByTestId("open-filters"));
const move = (address: string) => act(() => site.move(address));

function expectFreePage() {
  expect(screen.queryByRole("dialog")).toBeNull();
  expect(panel()).not.toHaveAttribute("aria-modal");
  expect(document.body.style.overflow).toBe("");
}
function expectOpenPanel() {
  expect(screen.getByRole("dialog", { name: "Filtrele" })).toBe(panel());
  expect(document.body.style.overflow).toBe("hidden");
}

describe.each(["/tr", "/tr/market"])("S24 at %s", (home) => {
  it.each([
    ["the order", NARROW, () => sortBy("newest"), "sort=newest"],
    ["the order", WIDE, () => sortBy("newest"), "sort=newest"],
    ["the page", NARROW, () => pressButton("2"), "page=2"],
    ["the page", WIDE, () => pressButton("2"), "page=2"],
    ["a filter", NARROW, () => fireEvent.click(statTrak()), "statTrak=true"],
    ["a filter", WIDE, () => fireEvent.click(statTrak()), "statTrak=true"],
  ])("%s changed at %i px with the panel closed: it stays closed", (_, at, change, search) => {
    start(home, at);
    change();
    expect(site.address).toBe(`/tr/market?${search}`);
    expectFreePage();
  });

  it("a tag taken away with the panel closed: it stays closed", () => {
    start(`${home}?statTrak=true`, WIDE);
    pressButton("Kaldır: StatTrak™");
    expect(site.address).toBe("/tr/market");
    expectFreePage();
  });

  it("a filter chosen in the open panel leaves it open", () => {
    start(home, NARROW);
    openPanel();
    fireEvent.click(statTrak());
    expect(site.address).toBe("/tr/market?statTrak=true");
    expectOpenPanel();
    fireEvent.keyDown(panel(), { key: "Escape" });
    expectFreePage();
    expect(screen.getByTestId("open-filters")).toHaveFocus();
    // Used up: the same address opens nothing the next time.
    move("/tr/support");
    move("/tr/market?statTrak=true");
    expectFreePage();
  });

  it("the panel closed while the list is on its way stays closed", () => {
    start(home, NARROW);
    site.arrives = false;
    openPanel();
    fireEvent.click(statTrak());
    fireEvent.keyDown(panel(), { key: "Escape" });
    move("/tr/market?statTrak=true");
    expectFreePage();
  });

  it("a change that was left for another page opens nothing later", () => {
    start(home, NARROW);
    site.arrives = false;
    openPanel();
    fireEvent.click(statTrak());
    move("/tr/support");
    expect(document.body.style.overflow).toBe("");
    move("/tr/market?statTrak=true");
    expectFreePage();
  });

  it("from 1024 px the panel is never a dialog", () => {
    start(home, NARROW);
    openPanel();
    expectOpenPanel();
    resize(WIDE);
    expectFreePage();
    resize(NARROW);
    expectFreePage();
    openPanel();
    site.arrives = false;
    fireEvent.click(statTrak());
    resize(WIDE);
    move("/tr/market?statTrak=true");
    expectFreePage();
    openPanel(); // the button is not drawn at this width; nothing else may open it
    expectFreePage();
  });

  it("rows chosen once stay when the page is drawn anew from an older answer", () => {
    start(home, WIDE);
    pressButton("Satır");
    move("/tr/support");
    move(home);
    expect(screen.getAllByTestId("product-row")).toHaveLength(20);
  });
});

it("a change that did not arrive opens nothing at another address of the list", () => {
  start("/tr", NARROW);
  site.arrives = false;
  openPanel();
  fireEvent.click(statTrak());
  move("/tr/market");
  expectFreePage();
});

it("arriving at a different list address leaves the panel closed", () => {
  start("/tr", NARROW);
  site.arrives = false;
  openPanel();
  // In one go: the change is still on its way when the other page is drawn.
  act(() => {
    fireEvent.click(statTrak());
    site.move("/tr/market?sort=newest");
  });
  expectFreePage();
});

it("told to be open on a wide screen, the panel is still not a dialog", () => {
  width = WIDE;
  const onClose = vi.fn();
  render(
    <NextIntlClientProvider locale="tr" messages={messages}>
      <MarketFilters
        query={EMPTY_HOME_QUERY}
        onChange={vi.fn()}
        clearings={0}
        onClear={vi.fn()}
        networks={[]}
        exteriorCounts={null}
        resultCount={null}
        open
        onClose={onClose}
      />
    </NextIntlClientProvider>,
  );
  expectFreePage();
  expect(onClose).toHaveBeenCalled();
});

function sortBy(sort: string) {
  fireEvent.change(screen.getByTestId("market-sort"), { target: { value: sort } });
}
function pressButton(name: string) {
  fireEvent.click(screen.getByRole("button", { name }));
}
