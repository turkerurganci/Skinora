"use client";

import { useEffect, useState } from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { useLocale, useTranslations } from "next-intl";
import {
  Clock3,
  LayoutGrid,
  ReceiptText,
  Rows3,
  ShieldCheck,
  SlidersHorizontal,
} from "lucide-react";
import { EmptyState } from "@/components/common/EmptyState";
import { Pagination } from "@/components/common/Pagination";
import { ItemImage } from "@/components/ui/ItemImage";
import { buttonClasses } from "@/components/ui/Button";
import { fetchMarketHome } from "@/lib/api/market";
import { MARKET_PATHS, signInHref } from "@/lib/market/catalog";
import {
  MARKET_SORTS,
  SEARCH_LIMITS,
  activeFilters,
  hasProblems,
  marketHomePath,
  type MarketHomeQuery,
  type MarketSort,
} from "@/lib/market/homeQuery";
import type { MarketHomeAccess, MarketProductList, MarketStatus } from "@/lib/market/types";
import { useOwnAnswer } from "@/lib/market/useOwnAnswer";
import {
  MARKET_VIEWS,
  rememberMarketView,
  startingMarketView,
  type MarketView,
} from "@/lib/market/view";
import { useAuthStore } from "@/lib/stores/auth-store";
import { cn } from "@/lib/utils/cn";
import { formatPercent } from "@/lib/utils/format";
import { MarketBlocked, MarketClosed, MarketFailed } from "./MarketAccessScreens";
import { ActiveFilters, MarketFilters, panelFilterCount } from "./MarketFilters";
import { MarketShell } from "./MarketShell";
import { ProductCard, ProductRow } from "./ProductCard";
import { CardGrid, CardSkeletons, SortSelect } from "./lists";
import { StatusBox } from "./parts";
import { useMarketFilters } from "./useMarketFilters";

export interface MarketHomeProps {
  /** Sunucunun bu ziyaretçi için aldığı yanıt; ilk HTML bundan çizilir. */
  access: MarketHomeAccess;
  query: MarketHomeQuery;
  /** Çerezdeki seçim (T209): ızgara ya da satır. */
  initialView?: MarketView;
  /** `/` adresinde: giriş yapmış kullanıcı bugünkü gibi panele gider (04 §7.17). */
  redirectSignedIn?: boolean;
}

/** S24 — pazar yeri (04 §7.9): giriş T208, süzgeç, sıralama, sayfa ve görünüm T209. */
export function MarketHome({
  access,
  query,
  initialView = "grid",
  redirectSignedIn = false,
}: MarketHomeProps) {
  const isAuthenticated = useAuthStore((s) => s.isAuthenticated);
  const locale = useLocale();
  const router = useRouter();
  const leaving = redirectSignedIn && isAuthenticated;

  useEffect(() => {
    if (leaving) router.replace(`/${locale}/dashboard`);
  }, [leaving, router, locale]);

  const own = useOwnAnswer({
    server: access,
    queryKey: ["home", query],
    ask: () => fetchMarketHome(query),
    enabled: !leaving,
  });

  if (leaving) return null;
  if (own.access?.kind === "blocked") return <MarketBlocked />;
  return (
    <MarketShell>
      {own.access === null && <CardSkeletons />}
      {own.access?.kind === "closed" && <MarketClosed />}
      {own.access?.kind === "failed" && (
        <MarketFailed reason={own.access.reason} onRetry={own.retry} />
      )}
      {own.access?.kind === "open" && (
        <OpenHome
          access={own.access}
          query={query}
          stale={own.stale}
          initialView={initialView}
          retry={own.retry}
        />
      )}
    </MarketShell>
  );
}

type OpenAccess = Extract<MarketHomeAccess, { kind: "open" }>;

function OpenHome({
  access,
  query: settled,
  stale,
  initialView,
  retry,
}: {
  access: OpenAccess;
  query: MarketHomeQuery;
  stale: boolean;
  initialView: MarketView;
  retry: () => void;
}) {
  const { status, products } = access;
  const t = useTranslations("marketHome");
  const tNav = useTranslations("marketCommon.nav");
  const filters = useMarketFilters(settled);
  const { query, go, panelOpen, setPanelOpen } = filters;
  const pending = filters.pending || stale;
  const [view, setView] = useState(() => startingMarketView(initialView));
  // Artınca paneldeki aralık alanları baştan kurulur: yazılıp uygulanmamış yanlış
  // aralık adreste yoktur, "temizle" onu yalnız böyle siler.
  const [clearings, setClearings] = useState(0);
  const forgetTyped = () => setClearings((n) => n + 1);

  const filterCount = panelFilterCount(query);
  // Tanıtım yalnız süzülmemiş ilk sayfada (04 §7.9).
  const introduced = activeFilters(query).length === 0 && !hasProblems(query) && query.page === 1;
  const Heading = introduced ? "h2" : "h1";
  const heading = query.q !== null ? t("list.results") : tNav(query.category ?? "all");

  function chooseView(next: MarketView) {
    setView(next);
    rememberMarketView(next);
  }
  function openPage(page: number) {
    go({ ...query, page });
    document.getElementById("offers")?.scrollIntoView?.();
  }

  return (
    <div className="space-y-6 sm:space-y-8">
      {introduced && (
        <Introduction status={status} image={products?.items.find((p) => p.imageUrl) ?? null} />
      )}
      {!status.acceptsNewOrders && <StatusBox>{t("congested")}</StatusBox>}
      <div className="lg:grid lg:grid-cols-[232px_minmax(0,1fr)] lg:items-start lg:gap-6">
        <MarketFilters
          query={query}
          onChange={go}
          clearings={clearings}
          onClear={forgetTyped}
          networks={status.networks}
          exteriorCounts={products?.exteriorCounts ?? null}
          resultCount={pending || !products ? null : products.totalCount}
          open={panelOpen}
          onClose={() => setPanelOpen(false)}
        />
        <section
          id="offers"
          aria-labelledby="offers-title"
          aria-busy={pending}
          className="scroll-mt-16 lg:scroll-mt-36"
        >
          <div className="mb-4 flex flex-wrap items-center gap-x-3 gap-y-3">
            <Heading id="offers-title" className="text-xl font-semibold tracking-[-0.01em] text-fg">
              {heading}
            </Heading>
            <span role="status" className="text-sm text-fg-muted">
              {pending ? (
                <span className="sr-only">{t("list.loading")}</span>
              ) : (
                products && (
                  <span data-testid="product-count">
                    {t("list.count", { count: products.totalCount })}
                  </span>
                )
              )}
            </span>
            <div className="flex items-center gap-2 max-sm:w-full sm:ml-auto">
              <button
                type="button"
                onClick={() => setPanelOpen(true)}
                aria-haspopup="dialog"
                aria-controls="market-filters"
                className={buttonClasses({
                  variant: "secondary",
                  className: "h-11 shrink-0 lg:hidden",
                })}
                data-testid="open-filters"
                data-track="MARKET_FILTER_OPEN"
              >
                <SlidersHorizontal className="h-4 w-4" aria-hidden="true" />
                {filterCount > 0
                  ? t("filters.openCount", { count: filterCount })
                  : t("filters.open")}
              </button>
              <SortSelect
                label={t("sort.label")}
                value={query.sort}
                options={MARKET_SORTS.map((sort) => ({ value: sort, text: t(`sort.${sort}`) }))}
                onChange={(sort: MarketSort) => go({ ...query, sort, page: 1 })}
                track="MARKET_SORT_CHANGE"
              />
              <ViewSwitch view={view} onChange={chooseView} />
            </div>
          </div>
          <ActiveFilters query={query} onChange={go} />
          {pending ? (
            <CardSkeletons rows={view === "list"} />
          ) : access.products === null ? (
            access.reason === "invalidQuery" ? (
              <InvalidQuery query={query} onClear={forgetTyped} />
            ) : (
              <MarketFailed reason={access.reason} onRetry={retry} />
            )
          ) : (
            <Products
              products={access.products}
              view={view}
              filtered={activeFilters(query).length > 0}
              acceptsNewOrders={status.acceptsNewOrders}
              firstPage={marketHomePath({ ...query, page: 1 })}
              onPage={openPage}
              onClear={forgetTyped}
            />
          )}
        </section>
      </div>
    </div>
  );
}

function ViewSwitch({
  view,
  onChange,
}: {
  view: MarketView;
  onChange: (view: MarketView) => void;
}) {
  const t = useTranslations("marketHome.view");
  const Icon = { grid: LayoutGrid, list: Rows3 };
  return (
    <div
      role="group"
      aria-label={t("label")}
      className="flex shrink-0 overflow-hidden rounded-[var(--radius-control)] border border-line-strong"
    >
      {MARKET_VIEWS.map((option) => {
        const Glyph = Icon[option];
        return (
          <button
            key={option}
            type="button"
            aria-pressed={view === option}
            aria-label={t(option)}
            title={t(option)}
            onClick={() => onChange(option)}
            className={cn(
              "inline-flex h-11 w-11 items-center justify-center transition-colors focus-visible:outline-offset-[-2px] lg:h-10 lg:w-10",
              view === option
                ? "bg-accent-soft text-accent-text"
                : "bg-surface text-fg-subtle hover:text-fg",
            )}
            data-track="MARKET_VIEW_CHANGE"
          >
            <Glyph className="h-4 w-4" aria-hidden="true" />
          </button>
        );
      })}
    </div>
  );
}

function Products({
  products,
  view,
  filtered,
  acceptsNewOrders,
  firstPage,
  onPage,
  onClear,
}: {
  products: MarketProductList;
  view: MarketView;
  filtered: boolean;
  acceptsNewOrders: boolean;
  firstPage: string;
  onPage: (page: number) => void;
  onClear: () => void;
}) {
  const t = useTranslations("marketHome");
  const locale = useLocale();
  if (products.items.length > 0) {
    return (
      <>
        {view === "list" ? (
          <ul className="space-y-2.5">
            {products.items.map((product) => (
              <li key={product.itemSlug}>
                <ProductRow product={product} />
              </li>
            ))}
          </ul>
        ) : (
          <CardGrid>
            {products.items.map((product) => (
              <li key={product.itemSlug} className="min-w-0">
                <ProductCard product={product} />
              </li>
            ))}
          </CardGrid>
        )}
        <div className="mt-6 flex justify-center sm:justify-end" data-track="MARKET_PAGE_CHANGE">
          <Pagination
            currentPage={products.page}
            totalPages={Math.ceil(products.totalCount / products.pageSize)}
            onPageChange={onPage}
          />
        </div>
      </>
    );
  }
  if (products.totalCount > 0) {
    return (
      <EmptyState
        title={t("pastEnd.title")}
        action={
          <Link href={`/${locale}${firstPage}`} className={buttonClasses({ variant: "secondary" })}>
            {t("pastEnd.action")}
          </Link>
        }
      />
    );
  }
  return filtered ? (
    <EmptyState title={t("noResults.title")} action={<ClearAll onClear={onClear} />} />
  ) : (
    <NothingOnSale acceptsNewOrders={acceptsNewOrders} />
  );
}

/** Süzgeci, aramayı ve sıralamayı bırakıp en baştan. */
function ClearAll({ onClear }: { onClear: () => void }) {
  const t = useTranslations("marketHome.noResults");
  const locale = useLocale();
  return (
    <Link
      href={`/${locale}${MARKET_PATHS.home}`}
      onClick={onClear}
      className={buttonClasses({ variant: "secondary" })}
      data-track="MARKET_FILTER_CLEAR"
    >
      {t("action")}
    </Link>
  );
}

function NothingOnSale({ acceptsNewOrders }: { acceptsNewOrders: boolean }) {
  const t = useTranslations("marketHome.empty");
  const tNav = useTranslations("marketCommon.nav");
  const locale = useLocale();
  const isAuthenticated = useAuthStore((s) => s.isAuthenticated);
  return (
    <EmptyState
      title={t("title")}
      description={acceptsNewOrders ? t("description") : undefined}
      action={
        acceptsNewOrders && (
          <Link
            href={
              isAuthenticated
                ? `/${locale}${MARKET_PATHS.sell}`
                : signInHref(locale, MARKET_PATHS.sell)
            }
            className={buttonClasses()}
            data-track="MARKET_SELL_OPEN"
          >
            {tNav("sell")}
          </Link>
        )
      }
    />
  );
}

/** Adres anlaşılamadı; hiçbir ürün sorulmadı. Nedeni burada, panel kapalıyken de yazar. */
function InvalidQuery({
  query: { problems },
  onClear,
}: {
  query: MarketHomeQuery;
  onClear: () => void;
}) {
  const t = useTranslations("marketHome");
  const range = (["price", "wear"] as const).find((kind) => problems[kind]);
  const description = problems.search
    ? t("invalid.search", {
        min: SEARCH_LIMITS.minLength,
        max: SEARCH_LIMITS.maxLength,
        words: SEARCH_LIMITS.maxWords,
      })
    : range
      ? `${t(`filters.${range}`)}: ${t(
          problems[range] === "order" ? "filters.errors.order" : `filters.errors.${range}`,
        )}`
      : t("invalid.filter");
  return (
    <div data-testid="invalid-query">
      <EmptyState
        title={t(problems.search ? "invalid.searchTitle" : "invalid.title")}
        description={description}
        action={<ClearAll onClear={onClear} />}
      />
    </div>
  );
}

/** Tanıtım bandı ve üç güvence. Süre ve oran yönetici ayarından gelir (MK1). */
function Introduction({
  status,
  image,
}: {
  status: MarketStatus;
  image: MarketProductList["items"][number] | null;
}) {
  const t = useTranslations("marketHome");
  const locale = useLocale();
  const promises = [
    { icon: ShieldCheck, title: t("promises.escrowTitle"), text: t("promises.escrowText") },
    {
      icon: Clock3,
      title: t("promises.approvalTitle", { minutes: status.approvalTimeoutMinutes }),
      text: t("promises.approvalText"),
    },
    {
      icon: ReceiptText,
      title: t("promises.costTitle"),
      text: t("promises.costText", { rate: formatPercent(status.commissionRate * 100, locale, 2) }),
    },
  ];
  return (
    <div className="grid gap-4 lg:grid-cols-[2fr_1fr]" data-testid="market-introduction">
      <div className="market-banner relative flex min-h-56 items-center overflow-hidden rounded-[var(--radius-card)] p-6 sm:p-10">
        <div className="relative z-10 max-w-md">
          <h1 className="text-[28px] font-semibold leading-tight tracking-[-0.02em] text-banner-text sm:text-[32px]">
            {t("banner.title")}
          </h1>
          <p className="mt-3 text-[15px] text-banner-muted">{t("banner.subtitle")}</p>
          <a
            href="#offers"
            className={buttonClasses({ size: "lg", className: "mt-6" })}
            data-track="MARKET_OFFERS_BROWSE"
          >
            {t("banner.cta")}
          </a>
        </div>
        {image && (
          <div
            aria-hidden="true"
            className="absolute inset-y-0 right-4 hidden w-2/5 items-center md:flex"
          >
            <ItemImage
              src={image.imageUrl}
              name=""
              type={image.rarity ?? undefined}
              backdrop="stage"
              className="h-3/4 w-full !bg-none"
            />
          </div>
        )}
      </div>
      <ul
        aria-label={t("promises.label")}
        className="surface-card grid content-center gap-5 p-5 sm:grid-cols-3 sm:p-6 lg:grid-cols-1"
      >
        {promises.map((promise) => (
          <li key={promise.title} className="flex items-start gap-3">
            <promise.icon className="mt-0.5 h-5 w-5 shrink-0 text-accent-text" aria-hidden="true" />
            <div className="min-w-0">
              <p className="text-sm font-semibold text-fg">{promise.title}</p>
              <p className="mt-0.5 text-sm text-fg-muted">{promise.text}</p>
            </div>
          </li>
        ))}
      </ul>
    </div>
  );
}
