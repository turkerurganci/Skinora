"use client";

import { useEffect } from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { useQuery } from "@tanstack/react-query";
import { useLocale, useTranslations } from "next-intl";
import { Clock3, ReceiptText, ShieldCheck } from "lucide-react";
import { EmptyState } from "@/components/common/EmptyState";
import { Spinner } from "@/components/common/LoadingState";
import { ItemImage } from "@/components/ui/ItemImage";
import { buttonClasses } from "@/components/ui/Button";
import { fetchMarketHome } from "@/lib/api/market";
import { MARKET_PATHS, asMarketCategory, signInHref } from "@/lib/market/catalog";
import type {
  MarketHomeAccess,
  MarketHomeQuery,
  MarketProductList,
  MarketStatus,
} from "@/lib/market/types";
import { useAuthStore } from "@/lib/stores/auth-store";
import { formatPercent } from "@/lib/utils/format";
import { MarketBlocked, MarketClosed, MarketFailed } from "./MarketAccessScreens";
import { MarketShell } from "./MarketShell";
import { ProductCard } from "./ProductCard";
import { StatusBox } from "./parts";

export interface MarketHomeProps {
  /** Sunucunun bu ziyaretçi için aldığı yanıt; ilk HTML bundan çizilir. */
  access: MarketHomeAccess;
  query: MarketHomeQuery;
  /** `/` adresinde: giriş yapmış kullanıcı bugünkü gibi panele gider (04 §7.17). */
  redirectSignedIn?: boolean;
}

/** S24 — pazar yeri girişi (T208). Süzgeç, sıralama ve sayfalama T209'dadır. */
export function MarketHome({ access, query, redirectSignedIn = false }: MarketHomeProps) {
  const isAuthenticated = useAuthStore((s) => s.isAuthenticated);
  const locale = useLocale();
  const router = useRouter();
  const leaving = redirectSignedIn && isAuthenticated;

  useEffect(() => {
    if (leaving) router.replace(`/${locale}/dashboard`);
  }, [leaving, router, locale]);

  // Ülke kuralı girişli kullanıcıya uygulanmaz (07 §13.3), ama oturum yalnız
  // tarayıcıda bilinir: sunucu engel dediyse girişli kullanıcı için bir kez de
  // buradan, jetonla sorulur.
  const askAgain = access.kind === "blocked" && isAuthenticated && !leaving;
  const own = useQuery({
    queryKey: ["market", "home", query],
    queryFn: () => fetchMarketHome(query),
    enabled: askAgain,
    retry: false,
  });

  if (leaving) return null;
  if (askAgain) {
    if (own.data) return <MarketHomeBody access={own.data} query={query} retry={own.refetch} />;
    return (
      <MarketShell>
        <Spinner />
      </MarketShell>
    );
  }
  return <MarketHomeBody access={access} query={query} />;
}

function MarketHomeBody({
  access,
  query,
  retry,
}: {
  access: MarketHomeAccess;
  query: MarketHomeQuery;
  retry?: () => void;
}) {
  if (access.kind === "blocked") return <MarketBlocked />;
  return (
    <MarketShell>
      {access.kind === "closed" && <MarketClosed />}
      {access.kind === "failed" && <MarketFailed reason={access.reason} onRetry={retry} />}
      {access.kind === "open" && (
        <OpenHome status={access.status} products={access.products} query={query} retry={retry} />
      )}
    </MarketShell>
  );
}

function OpenHome({
  status,
  products,
  query,
  retry,
}: {
  status: MarketStatus;
  products: MarketProductList | null;
  query: MarketHomeQuery;
  retry?: () => void;
}) {
  const t = useTranslations("marketHome");
  const tNav = useTranslations("marketCommon.nav");
  const locale = useLocale();
  const isAuthenticated = useAuthStore((s) => s.isAuthenticated);
  const category = asMarketCategory(query.category);
  const filtered = query.q !== null || category !== null;
  const heading = query.q !== null ? t("list.results") : tNav(category ?? "all");
  const Heading = filtered ? "h1" : "h2";

  return (
    <div className="space-y-6 sm:space-y-8">
      {!filtered && (
        <Introduction status={status} image={products?.items.find((p) => p.imageUrl) ?? null} />
      )}
      {!status.acceptsNewOrders && <StatusBox>{t("congested")}</StatusBox>}
      <section id="offers" aria-labelledby="offers-title" className="scroll-mt-36">
        <div className="mb-4 flex flex-wrap items-baseline gap-x-3">
          <Heading id="offers-title" className="text-xl font-semibold tracking-[-0.01em] text-fg">
            {heading}
          </Heading>
          {products && (
            <span className="text-sm text-fg-muted" data-testid="product-count">
              {t("list.count", { count: products.totalCount })}
            </span>
          )}
        </div>
        {products === null ? (
          <MarketFailed reason="server" onRetry={retry} />
        ) : products.items.length > 0 ? (
          <ul className="grid grid-cols-2 gap-3 md:grid-cols-3 lg:grid-cols-4 lg:gap-4">
            {products.items.map((product) => (
              <li key={product.itemSlug} className="min-w-0">
                <ProductCard product={product} />
              </li>
            ))}
          </ul>
        ) : filtered ? (
          <EmptyState
            title={t("noResults.title")}
            action={
              <Link
                href={`/${locale}${MARKET_PATHS.home}`}
                className={buttonClasses({ variant: "secondary" })}
              >
                {t("noResults.action")}
              </Link>
            }
          />
        ) : (
          <EmptyState
            title={t("empty.title")}
            description={status.acceptsNewOrders ? t("empty.description") : undefined}
            action={
              status.acceptsNewOrders && (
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
        )}
      </section>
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
