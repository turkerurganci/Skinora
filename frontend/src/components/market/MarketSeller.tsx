"use client";

import { useTransition } from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { useLocale, useTranslations } from "next-intl";
import { Info } from "lucide-react";
import { EmptyState } from "@/components/common/EmptyState";
import { Skeleton } from "@/components/common/LoadingState";
import { Pagination } from "@/components/common/Pagination";
import { Badge, type BadgeTone } from "@/components/ui/Badge";
import { buttonClasses } from "@/components/ui/Button";
import { fetchMarketSeller } from "@/lib/api/market";
import { MARKET_PATHS, signInHref } from "@/lib/market/catalog";
import { listingsSearch } from "@/lib/market/pageQuery";
import type {
  MarketListing,
  MarketPageAccess,
  MarketSellerPage,
  SellerSummary,
} from "@/lib/market/types";
import { useKnownOwn, useOwnAnswer } from "@/lib/market/useOwnAnswer";
import { useAuthStore } from "@/lib/stores/auth-store";
import { cn } from "@/lib/utils/cn";
import { formatNumber } from "@/lib/utils/format";
import { MarketBlocked, MarketClosed, MarketFailed, MarketNotFound } from "./MarketAccessScreens";
import { MarketShell } from "./MarketShell";
import { ListingCard } from "./ProductCard";
import { useMeasureTexts } from "./SellerMetrics";
import { CardGrid, CardSkeletons, LoadingArea } from "./lists";
import { StatusBox } from "./parts";

export interface MarketSellerProps {
  /** Adresteki satıcı; kimlik biçiminde değilse `null`. */
  sellerId: string | null;
  access: MarketPageAccess<MarketSellerPage>;
  page: number;
}

/** S26 — pazar yerindeki satıcı profili (T209, 04 §7.11). */
export function MarketSeller({ sellerId, access: server, page }: MarketSellerProps) {
  const own = useOwnAnswer<MarketPageAccess<MarketSellerPage>>({
    server,
    queryKey: ["seller", sellerId, page],
    ask: () => fetchMarketSeller(sellerId, page, server.kind === "open" ? server.status : null),
    always: true,
  });
  const { access } = own;
  if (access?.kind === "blocked") return <MarketBlocked />;
  if (access?.kind === "notFound") return <MarketNotFound kind="seller" />;
  return (
    <MarketShell>
      {access === null && (
        <>
          <LoadingArea>
            <Skeleton className="mb-6 h-40 rounded-[var(--radius-card)]" />
          </LoadingArea>
          <CardSkeletons />
        </>
      )}
      {access?.kind === "closed" && <MarketClosed />}
      {access?.kind === "failed" && <MarketFailed reason={access.reason} onRetry={own.retry} />}
      {access?.kind === "open" && (
        <OpenSeller
          data={access.data}
          acceptsNewOrders={access.status.acceptsNewOrders}
          stale={own.stale}
        />
      )}
    </MarketShell>
  );
}

function OpenSeller({
  data: answer,
  acceptsNewOrders,
  stale,
}: {
  data: MarketSellerPage;
  acceptsNewOrders: boolean;
  stale: boolean;
}) {
  const { seller } = answer;
  const isOwn = useKnownOwn(answer.isOwn ? [seller.sellerId] : [])(seller.sellerId);
  const data = { ...answer, isOwn };
  const t = useTranslations("marketSeller");
  const tCommon = useTranslations("marketCommon");
  const tHome = useTranslations("marketHome");
  const locale = useLocale();
  return (
    <div className="space-y-4">
      {!acceptsNewOrders && <StatusBox>{tHome("congested")}</StatusBox>}
      {isOwn && (
        <div
          className="flex flex-wrap items-center gap-3 rounded-[var(--radius-card)] border border-accent/30 bg-accent-soft p-4 text-sm text-fg"
          data-testid="own-profile"
        >
          <p className="min-w-0 flex-1 basis-48">{t("own")}</p>
          <Link
            href={`/${locale}${MARKET_PATHS.selling}`}
            className={buttonClasses({ variant: "secondary" })}
            data-track="MARKET_SELLING_OPEN"
          >
            {tCommon("nav.selling")}
          </Link>
        </div>
      )}
      <SellerHeader data={data} />
      <div className="flex items-start gap-2.5 rounded-[var(--radius-card)] border border-line bg-surface-2 p-4 text-sm text-fg-muted">
        <Info className="mt-0.5 h-4 w-4 shrink-0" aria-hidden="true" />
        <p>
          {t("warning")}{" "}
          <Link href={`/${locale}/support`} className="font-medium text-accent-text underline">
            {tCommon("footer.support")}
          </Link>
        </p>
      </div>
      <Listings
        data={data}
        acceptsNewOrders={acceptsNewOrders}
        stale={stale}
        sellerId={seller.sellerId}
      />
    </div>
  );
}

const LABELS: Record<string, { key: "steam" | "mobile" | "selling"; tone: BadgeTone }> = {
  STEAM_SIGN_IN: { key: "steam", tone: "success" },
  MOBILE_AUTHENTICATOR: { key: "mobile", tone: "success" },
  SELLING_NOW: { key: "selling", tone: "neutral" },
};

/** "2026-03" → "Mart 2026"; Türkçe ek yılın okunuşuna göre değişir (metinde). */
function useMemberSince(): (memberSince: string) => string {
  const t = useTranslations("marketSeller");
  const locale = useLocale();
  return (memberSince) => {
    const year = Number(memberSince.slice(0, 4));
    const month = new Intl.DateTimeFormat(locale, {
      month: "long",
      year: "numeric",
      timeZone: "UTC",
    }).format(new Date(`${memberSince}-01T00:00:00Z`));
    return t("memberSince", { month, ending: `y${year % 10 || year % 100}` });
  };
}

function SellerHeader({ data: { seller, memberSince, labels } }: { data: MarketSellerPage }) {
  const t = useTranslations("marketSeller");
  const tSeller = useTranslations("marketCommon.seller");
  const since = useMemberSince();
  const name = seller.displayName ?? tSeller("fallbackName");
  return (
    <section
      aria-labelledby="seller-name"
      className="surface-card flex flex-col gap-5 p-5 sm:p-6 lg:flex-row lg:items-center lg:justify-between"
    >
      <div className="flex min-w-0 items-center gap-4">
        <span
          aria-hidden="true"
          className="inline-flex h-16 w-16 shrink-0 items-center justify-center rounded-full bg-accent-soft text-[28px] font-semibold text-accent-text"
        >
          {seller.initial ?? name.charAt(0).toUpperCase()}
        </span>
        <div className="min-w-0">
          <h1
            id="seller-name"
            className="text-xl font-semibold tracking-[-0.01em] text-fg [overflow-wrap:anywhere]"
          >
            {name}
          </h1>
          <p className="mt-0.5 text-sm text-fg-muted">{since(memberSince)}</p>
          <ul className="mt-2 flex flex-wrap gap-1.5">
            {labels
              .filter((label) => Object.hasOwn(LABELS, label))
              .map((label) => (
                <li key={label}>
                  <Badge tone={LABELS[label].tone}>{t(`labels.${LABELS[label].key}`)}</Badge>
                </li>
              ))}
          </ul>
        </div>
      </div>
      <Measures seller={seller} />
    </section>
  );
}

function Measures({ seller }: { seller: SellerSummary }) {
  const t = useTranslations("marketSeller.measures");
  const tSeller = useTranslations("marketCommon.seller");
  const locale = useLocale();
  const { approval, delivery } = useMeasureTexts()(seller);
  const score = seller.reputationScore;
  const measures = [
    {
      key: "score",
      value:
        score === null
          ? tSeller("noScore")
          : formatNumber(score, locale, { maximumFractionDigits: 1 }),
      words: score === null,
    },
    { key: "sales", value: formatNumber(seller.completedSaleCount, locale), words: false },
    { key: "approval", value: approval, words: seller.averageApprovalSeconds === null },
    {
      key: "delivery",
      value: delivery,
      words: seller.deliveryRate === null && seller.averageApprovalSeconds !== null,
    },
  ] as const;
  return (
    <dl className="grid shrink-0 grid-cols-2 gap-x-5 gap-y-4 lg:grid-cols-4">
      {measures.map(({ key, value, words }) => (
        <div
          key={key}
          className="flex min-w-0 flex-col gap-1 border-l border-line pl-4"
          data-testid={`measure-${key}`}
        >
          <dt className="text-[13px] text-fg-muted">{t(key)}</dt>
          <dd
            className={cn(
              "num font-semibold text-fg",
              words ? "text-sm" : "text-xl tracking-[-0.01em]",
            )}
          >
            {value}
          </dd>
        </div>
      ))}
    </dl>
  );
}

function Listings({
  data: { listings, isOwn },
  acceptsNewOrders,
  stale,
  sellerId,
}: {
  data: MarketSellerPage;
  acceptsNewOrders: boolean;
  stale: boolean;
  sellerId: string;
}) {
  const t = useTranslations("marketSeller");
  const locale = useLocale();
  const router = useRouter();
  const isAuthenticated = useAuthStore((s) => s.isAuthenticated);
  const [moving, startTransition] = useTransition();
  const pending = moving || stale;
  const address = (page: number) =>
    `/${locale}${MARKET_PATHS.seller(sellerId)}${listingsSearch(page)}`;

  function openPage(page: number) {
    startTransition(() => router.push(address(page), { scroll: false }));
    document.getElementById("listings")?.scrollIntoView?.();
  }
  /**
   * Kart o ilanla S28'i açar; kendi ilanı satıcı panelinde düzenlenir. Yeni sipariş
   * alınmıyorken S28 yerine ürün sayfasına gider, satın almaya çağırmaz (04 §7.11).
   */
  function cardLink({ listingId, itemSlug }: MarketListing) {
    if (isOwn) {
      return {
        href: `/${locale}${MARKET_PATHS.selling}`,
        track: "MARKET_LISTING_EDIT",
        action: t("edit"),
      };
    }
    if (!acceptsNewOrders) {
      return {
        href: `/${locale}${MARKET_PATHS.product(itemSlug)}`,
        track: "MARKET_PRODUCT_OPEN",
        action: null,
      };
    }
    const checkout = MARKET_PATHS.checkout(listingId);
    return {
      href: isAuthenticated ? `/${locale}${checkout}` : signInHref(locale, checkout),
      track: "MARKET_BUY_OPEN",
      action: t("buyNow"),
    };
  }

  return (
    <section
      id="listings"
      aria-labelledby="listings-title"
      aria-busy={pending}
      className="scroll-mt-16 pt-2 lg:scroll-mt-36"
    >
      <div className="mb-4 flex flex-wrap items-baseline gap-x-3">
        <h2 id="listings-title" className="text-lg font-semibold text-fg">
          {t("listings")}
        </h2>
        {listings.totalCount > 0 && (
          <span className="text-sm text-fg-muted">
            {t("listingCount", { count: listings.totalCount })}
          </span>
        )}
      </div>
      {pending ? (
        <CardSkeletons />
      ) : listings.items.length > 0 ? (
        <>
          <CardGrid>
            {listings.items.map((listing) => (
              <li key={listing.listingId} className="min-w-0">
                <ListingCard listing={listing} {...cardLink(listing)} />
              </li>
            ))}
          </CardGrid>
          <div className="mt-6 flex justify-center sm:justify-end" data-track="MARKET_PAGE_CHANGE">
            <Pagination
              currentPage={listings.page}
              totalPages={Math.ceil(listings.totalCount / listings.pageSize)}
              onPageChange={openPage}
            />
          </div>
        </>
      ) : listings.totalCount > 0 ? (
        <EmptyState
          title={t("pastEnd.title")}
          action={
            <Link href={address(1)} className={buttonClasses({ variant: "secondary" })}>
              {t("pastEnd.action")}
            </Link>
          }
        />
      ) : (
        <EmptyState title={t("empty")} />
      )}
    </section>
  );
}
