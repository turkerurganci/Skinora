"use client";

import { Fragment, useState, useTransition, type ReactNode } from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { useLocale, useTranslations } from "next-intl";
import { LockKeyhole } from "lucide-react";
import { EmptyState } from "@/components/common/EmptyState";
import { Skeleton } from "@/components/common/LoadingState";
import { Pagination } from "@/components/common/Pagination";
import { ItemImage } from "@/components/ui/ItemImage";
import { buttonClasses } from "@/components/ui/Button";
import { fetchMarketProduct } from "@/lib/api/market";
import { MARKET_PATHS, asMarketCategory } from "@/lib/market/catalog";
import { formatMarketAmount, formatMarketPrice, formatWear } from "@/lib/market/format";
import { EMPTY_HOME_QUERY, marketHomePath } from "@/lib/market/homeQuery";
import {
  OFFER_SORTS,
  offersSearch,
  type OfferSort,
  type OffersQuery,
} from "@/lib/market/pageQuery";
import type {
  MarketCheapestOffer,
  MarketPageAccess,
  MarketProduct as Product,
  MarketProductPage,
  MarketStatus,
} from "@/lib/market/types";
import { useKnownOwn, useOwnAnswer } from "@/lib/market/useOwnAnswer";
import { formatPercent } from "@/lib/utils/format";
import { MarketBlocked, MarketClosed, MarketFailed, MarketNotFound } from "./MarketAccessScreens";
import { MarketShell } from "./MarketShell";
import { marketNetworkLabel } from "./NetworkChoice";
import { OfferAction, OfferList, SellerLink } from "./OfferList";
import { ItemVariant, RarityMark } from "./ProductCard";
import { SellerMetrics } from "./SellerMetrics";
import { LoadingArea, SortSelect } from "./lists";
import { OfferBox } from "./parts";

export interface MarketProductProps {
  /** Adresteki ürün; böyle bir ürün adı olamıyorsa `null`. */
  itemSlug: string | null;
  access: MarketPageAccess<MarketProductPage>;
  query: OffersQuery;
}

/** S25 — ürün ve teklifleri (T209, 04 §7.10). */
export function MarketProduct({ itemSlug, access: server, query }: MarketProductProps) {
  // Sunucu kimin baktığını bilmez; kişinin kendi ilanı tarayıcının sorusuyla belli olur.
  const own = useOwnAnswer<MarketPageAccess<MarketProductPage>>({
    server,
    queryKey: ["product", itemSlug, query],
    ask: () => fetchMarketProduct(itemSlug, query, server.kind === "open" ? server.status : null),
    always: true,
  });
  const { access } = own;
  if (access?.kind === "blocked") return <MarketBlocked />;
  if (access?.kind === "notFound") return <MarketNotFound kind="product" />;
  return (
    <MarketShell>
      {access === null && <ProductSkeleton />}
      {access?.kind === "closed" && <MarketClosed />}
      {access?.kind === "failed" && <MarketFailed reason={access.reason} onRetry={own.retry} />}
      {access?.kind === "open" && (
        <OpenProduct page={access.data} status={access.status} query={query} stale={own.stale} />
      )}
    </MarketShell>
  );
}

function OpenProduct({
  page: { product, cheapestOffer, offers },
  status,
  query,
  stale,
}: {
  page: MarketProductPage;
  status: MarketStatus;
  query: OffersQuery;
  stale: boolean;
}) {
  const t = useTranslations("marketProduct");
  const locale = useLocale();
  const router = useRouter();
  const [moving, startTransition] = useTransition();
  const pending = moving || stale;
  const severalNetworks = useSeveralNetworks(cheapestOffer);
  const isOwn = useKnownOwn(
    [cheapestOffer, ...offers.items].flatMap((offer) => (offer?.isOwn ? offer.listingId : [])),
  );
  const marked = <T extends { listingId: string }>(offer: T) => ({
    ...offer,
    isOwn: isOwn(offer.listingId),
  });
  const address = (next: OffersQuery) =>
    `/${locale}${MARKET_PATHS.product(product.itemSlug)}${offersSearch(next)}`;
  const go = (next: OffersQuery) =>
    startTransition(() => router.push(address(next), { scroll: false }));

  function openPage(page: number) {
    go({ ...query, page });
    document.getElementById("offers")?.scrollIntoView?.();
  }

  return (
    <div className="space-y-6">
      <Breadcrumb product={product} />
      <div className="grid gap-5 md:grid-cols-2 lg:grid-cols-[minmax(0,1.3fr)_minmax(0,1fr)_minmax(0,0.95fr)] lg:gap-7">
        <ItemImage
          src={product.imageUrl}
          name={product.name}
          type={product.rarity ?? undefined}
          backdrop="stage"
          className="aspect-[4/2.9] w-full rounded-[var(--radius-card)] border border-line md:max-lg:col-span-2 md:max-lg:aspect-[2/1] lg:aspect-auto lg:min-h-80"
        />
        <ProductFacts product={product} />
        <CheapestOffer
          product={product}
          offer={cheapestOffer && marked(cheapestOffer)}
          status={status}
          severalNetworks={severalNetworks}
        />
      </div>
      {offers.totalCount > 0 && (
        <section
          id="offers"
          aria-labelledby="offers-title"
          aria-busy={pending}
          className="scroll-mt-16 lg:scroll-mt-36"
        >
          <div className="mb-3 flex flex-wrap items-center justify-between gap-3">
            <h2 id="offers-title" className="text-lg font-semibold text-fg">
              {t("offers.title")}
            </h2>
            <SortSelect
              label={t("sort.label")}
              value={query.sort}
              options={OFFER_SORTS.map((sort) => ({ value: sort, text: t(`sort.${sort}`) }))}
              onChange={(sort: OfferSort) => go({ sort, page: 1 })}
              track="MARKET_OFFERS_SORT"
            />
          </div>
          {pending ? (
            <LoadingArea>
              <div className="space-y-2.5">
                {Array.from({ length: Math.min(offers.items.length, 5) || 1 }, (_, index) => (
                  <Skeleton key={index} className="h-[72px] rounded-[var(--radius-card)]" />
                ))}
              </div>
            </LoadingArea>
          ) : offers.items.length > 0 ? (
            <OfferList
              offers={offers.items.map(marked)}
              exterior={product.exterior}
              acceptsNewOrders={status.acceptsNewOrders}
            />
          ) : (
            <EmptyState
              title={t("pastEnd.title")}
              action={
                <Link
                  href={address({ ...query, page: 1 })}
                  className={buttonClasses({ variant: "secondary" })}
                >
                  {t("pastEnd.action")}
                </Link>
              }
            />
          )}
          {!pending && offers.items.length > 0 && (
            <div
              className="mt-6 flex justify-center sm:justify-end"
              data-track="MARKET_PAGE_CHANGE"
            >
              <Pagination
                currentPage={offers.page}
                totalPages={Math.ceil(offers.totalCount / offers.pageSize)}
                onPageChange={openPage}
              />
            </div>
          )}
        </section>
      )}
    </div>
  );
}

/**
 * En ucuz teklif birden çok ağ kabul ediyor mu? Bunu yalnız teklifin kendi satırı
 * söyler; satırın olmadığı sayfada, önceki sayfada görülen hatırlanır. Teklifin
 * ağı ya da toplamı değiştiyse görülen eskimiştir, bırakılır. Bilinmiyorsa not
 * yazılmaz.
 */
function useSeveralNetworks(offer: MarketCheapestOffer | null): boolean {
  const [seen, setSeen] = useState(offer);
  if (!offer) return false;
  const same = (["listingId", "network", "totalAmount"] as const).every(
    (field) => seen?.[field] === offer[field],
  );
  if (offer !== seen && (offer.severalNetworks !== null || !same)) setSeen(offer);
  return (offer.severalNetworks ?? (same ? seen?.severalNetworks : null)) === true;
}

/** Aynı silahın listesi; silahı bilinmiyorsa kategorinin, o da yoksa bütün liste. */
function similarItemsPath({ category, weapon }: Product): string {
  return marketHomePath({
    ...EMPTY_HOME_QUERY,
    category: asMarketCategory(category),
    weapon,
  });
}

function Breadcrumb({ product }: { product: Product }) {
  const t = useTranslations("marketProduct");
  const tNav = useTranslations("marketCommon.nav");
  const locale = useLocale();
  const category = asMarketCategory(product.category);
  const links = [
    { text: tNav("all"), path: MARKET_PATHS.home as string },
    category && {
      text: tNav(category),
      path: marketHomePath({ ...EMPTY_HOME_QUERY, category }),
    },
    product.weapon && { text: product.weapon, path: similarItemsPath(product) },
  ].filter((link) => !!link);
  // "AK-47 | Redline": silah zaten önceki adımda.
  const bar = product.name.indexOf(" | ");
  const last = product.weapon && bar > 0 ? product.name.slice(bar + 3) : product.name;
  return (
    <nav aria-label={t("breadcrumb")}>
      <ol className="flex flex-wrap items-center gap-x-1.5 text-sm text-fg-muted">
        {links.map((link) => (
          <li key={link.path} className="flex items-center gap-x-1.5">
            <Link
              href={`/${locale}${link.path}`}
              className="inline-flex min-h-8 items-center rounded-[6px] hover:text-fg hover:underline max-lg:min-h-11"
            >
              {link.text}
            </Link>
            <span aria-hidden="true">/</span>
          </li>
        ))}
        <li aria-current="page" className="min-w-0 text-fg">
          {last}
        </li>
      </ol>
    </nav>
  );
}

function Fact({ name, children }: { name: string; children: ReactNode }) {
  return (
    <div className="flex items-baseline justify-between gap-4 border-b border-line py-3">
      <dt className="text-sm text-fg-muted">{name}</dt>
      <dd className="num text-right text-sm font-semibold text-fg">{children}</dd>
    </div>
  );
}

function ProductFacts({ product }: { product: Product }) {
  const t = useTranslations("marketProduct");
  const { wearMin, wearMax } = product;
  return (
    <div className="min-w-0">
      {product.rarity && (
        <p className="flex items-center gap-2 text-sm text-fg-muted">
          {/* Adı yanında yazıyor; işaretin gizli adı ikinci kez okunmasın. */}
          <span aria-hidden="true" className="inline-flex">
            <RarityMark name={product.name} rarity={product.rarity} />
          </span>
          {product.rarity}
        </p>
      )}
      <h1 className="mt-1 text-[28px] font-semibold leading-tight tracking-[-0.02em] text-fg [overflow-wrap:anywhere]">
        {product.name}
      </h1>
      <p className="mt-1.5 text-sm text-fg-muted">
        <ItemVariant item={product} />
      </p>
      <dl className="mt-4 border-t border-line">
        <Fact name={t("sellers")}>{product.sellerCount}</Fact>
        {wearMin !== null && wearMax !== null && (
          <Fact name={t("wearRange")}>
            {wearMin === wearMax
              ? formatWear(wearMin)
              : `${formatWear(wearMin)} – ${formatWear(wearMax)}`}
          </Fact>
        )}
      </dl>
    </div>
  );
}

/** "En ucuz teklif" kutusu: ağ ve toplam sunucunun seçtiği en düşük toplamdır. */
function CheapestOffer({
  product,
  offer,
  status,
  severalNetworks,
}: {
  product: Product;
  offer: MarketCheapestOffer | null;
  status: MarketStatus;
  severalNetworks: boolean;
}) {
  const t = useTranslations("marketProduct.box");
  const tHome = useTranslations("marketHome");
  const tNetwork = useTranslations("marketCommon.network");
  const locale = useLocale();

  if (!status.acceptsNewOrders || !offer) {
    return (
      <OfferBox className="self-start">
        <div data-testid="cheapest-offer">
          <h2 className="text-sm text-fg-muted">{t("title")}</h2>
          <p role="status" className="mt-2 text-base font-medium text-fg">
            {status.acceptsNewOrders ? t("none") : tHome("congested")}
          </p>
          {status.acceptsNewOrders && (
            <Link
              href={`/${locale}${similarItemsPath(product)}`}
              className={buttonClasses({ variant: "secondary", className: "mt-4" })}
              data-track="MARKET_SIMILAR_OPEN"
            >
              {t("similar")}
            </Link>
          )}
        </div>
      </OfferBox>
    );
  }

  const free = Number(offer.networkFeeAmount) === 0;
  const lines = [
    {
      name: t("commission", { rate: formatPercent(status.commissionRate * 100, locale, 2) }),
      value: formatMarketAmount(offer.commissionAmount),
    },
    {
      name: t("networkFee"),
      value: free ? t("noFee") : formatMarketAmount(offer.networkFeeAmount),
    },
  ];
  return (
    <OfferBox className="self-start">
      <div data-testid="cheapest-offer">
        <h2 className="text-sm text-fg-muted">{t("title")}</h2>
        <p className="num mt-1 text-[28px] font-semibold leading-tight tracking-[-0.02em] text-fg">
          {formatMarketAmount(offer.price)}{" "}
          <span className="text-sm font-normal tracking-normal text-fg-muted">USDT</span>
        </p>
        <div className="mt-3 space-y-1.5">
          <SellerLink seller={offer.seller} />
          <SellerMetrics seller={offer.seller} />
        </div>
        <dl className="mt-4 text-sm">
          <div className="flex items-baseline justify-between gap-4 py-1.5">
            <dt className="text-fg-muted">{tNetwork("label")}</dt>
            <dd className="text-right text-fg" data-testid="cheapest-network">
              {marketNetworkLabel(offer.network)}
            </dd>
          </div>
          {lines.map((line) => (
            <div key={line.name} className="flex items-baseline justify-between gap-4 py-1.5">
              <dt className="text-fg-muted">{line.name}</dt>
              <dd className="num font-medium text-fg">{line.value}</dd>
            </div>
          ))}
          <div className="mt-1.5 flex items-baseline justify-between gap-4 border-t border-line pt-3 text-base font-semibold text-fg">
            <dt>{t("total")}</dt>
            <dd className="num" data-testid="cheapest-total">
              {formatMarketPrice(offer.totalAmount)}
            </dd>
          </div>
        </dl>
        {severalNetworks && <p className="mt-2 text-xs text-fg-muted">{t("networkNote")}</p>}
        <OfferAction
          offer={offer}
          className={buttonClasses({
            variant: offer.isOwn ? "secondary" : "primary",
            size: "lg",
            className: "mt-4 w-full",
          })}
        />
        {!offer.isOwn && (
          <p className="mt-3 flex items-start gap-2 text-[13px] text-fg-muted">
            <LockKeyhole className="mt-0.5 h-4 w-4 shrink-0" aria-hidden="true" />
            {t("note")}
          </p>
        )}
      </div>
    </OfferBox>
  );
}

/** Görsel, kutu ve tablo iskeleti (04 §7.10). */
function ProductSkeleton() {
  return (
    <LoadingArea>
      <div className="grid gap-5 md:grid-cols-2 lg:grid-cols-3">
        <Skeleton className="h-64 rounded-[var(--radius-card)] md:max-lg:col-span-2 lg:h-80" />
        <Skeleton className="h-48 rounded-[var(--radius-card)] lg:h-80" />
        <Skeleton className="h-64 rounded-[var(--radius-card)] lg:h-80" />
      </div>
      <div className="mt-6 space-y-2.5">
        {[0, 1, 2].map((row) => (
          <Fragment key={row}>
            <Skeleton className="h-[72px] rounded-[var(--radius-card)]" />
          </Fragment>
        ))}
      </div>
    </LoadingArea>
  );
}
