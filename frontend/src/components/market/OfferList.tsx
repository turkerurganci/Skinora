"use client";

import type { ReactNode } from "react";
import Link from "next/link";
import { useLocale, useTranslations } from "next-intl";
import { Badge } from "@/components/ui/Badge";
import { buttonClasses } from "@/components/ui/Button";
import { MARKET_PATHS, asItemExterior, signInHref } from "@/lib/market/catalog";
import { formatMarketPrice, formatWear } from "@/lib/market/format";
import type { MarketOffer, SellerSummary } from "@/lib/market/types";
import { useAuthStore } from "@/lib/stores/auth-store";
import { cn } from "@/lib/utils/cn";
import { marketNetworkLabel } from "./NetworkChoice";
import { SellerMetrics, SellerName, useMeasureTexts, useScoreText } from "./SellerMetrics";
import { MarketTag, WearBar } from "./parts";

/**
 * "Satın al" S28'i açar; girişsizde önce giriş, dönüşte aynı teklif. Kişinin
 * kendi ilanında yerine "Düzenle" durur (04 §7.10).
 */
export function OfferAction({
  offer,
  className,
}: {
  offer: Pick<MarketOffer, "listingId" | "price" | "isOwn"> & {
    seller: Pick<SellerSummary, "displayName">;
  };
  className: string;
}) {
  const t = useTranslations("marketProduct");
  const tSeller = useTranslations("marketCommon.seller");
  const locale = useLocale();
  const isAuthenticated = useAuthStore((s) => s.isAuthenticated);
  const price = formatMarketPrice(offer.price);
  if (offer.isOwn) {
    return (
      <Link
        href={`/${locale}${MARKET_PATHS.selling}`}
        className={className}
        aria-label={t("editNamed", { price })}
        data-track="MARKET_LISTING_EDIT"
      >
        {t("edit")}
      </Link>
    );
  }
  const checkout = MARKET_PATHS.checkout(offer.listingId);
  return (
    <Link
      href={isAuthenticated ? `/${locale}${checkout}` : signInHref(locale, checkout)}
      className={className}
      aria-label={t("buyNamed", {
        seller: offer.seller.displayName ?? tSeller("fallbackName"),
        price,
      })}
      data-track="MARKET_BUY_OPEN"
    >
      {t("buy")}
    </Link>
  );
}

/** Satıcının adı pazar yerindeki profiline gider (S26); S09'a hiçbir yerden bağlantı yoktur. */
export function SellerLink({ seller }: { seller: SellerSummary }) {
  const locale = useLocale();
  return (
    <Link
      href={`/${locale}${MARKET_PATHS.seller(seller.sellerId)}`}
      className="inline-flex min-h-11 min-w-0 max-w-full items-center rounded-[var(--radius-control)] hover:underline lg:min-h-8"
      data-testid="seller-link"
      data-track="MARKET_SELLER_OPEN"
    >
      <SellerName seller={seller} />
    </Link>
  );
}

function Tags({ offer }: { offer: MarketOffer }) {
  const t = useTranslations("marketProduct");
  if (!offer.isCheapest && !offer.isOwn) return null;
  return (
    <span className="flex flex-wrap gap-1.5">
      {offer.isCheapest && <MarketTag kind="cheapest" />}
      {offer.isOwn && <Badge data-tag="own">{t("own")}</Badge>}
    </span>
  );
}

function Wear({ offer, exterior }: { offer: MarketOffer; exterior: string | null }) {
  const known = asItemExterior(exterior);
  return known ? (
    <WearBar wear={offer.wear} exterior={known} />
  ) : (
    <span className="num text-xs text-fg-muted" title={String(offer.wear)}>
      {formatWear(offer.wear)}
    </span>
  );
}

/** Desen numarası, varsa fazı; çıkartmaların adları üzerine gelince ya da dokununca. */
function Details({ offer }: { offer: MarketOffer }) {
  const t = useTranslations("marketProduct.offers");
  const names = offer.stickers.map((sticker) => sticker.name);
  return (
    <div className="text-sm text-fg-muted">
      <p>
        <span className="num">{t("pattern", { seed: offer.paintSeed })}</span>
        {offer.phase && ` · ${offer.phase}`}
      </p>
      {names.length === 0 ? (
        <p>{t("noStickers")}</p>
      ) : (
        <details title={names.join("\n")} data-testid="stickers">
          <summary className="flex min-h-11 w-fit cursor-pointer items-center rounded-[6px] underline decoration-dotted underline-offset-4 hover:text-fg lg:min-h-6">
            {t("stickers", { count: names.length })}
          </summary>
          <ul className="space-y-0.5 pb-1 text-xs text-fg">
            {names.map((name, index) => (
              <li key={index}>{name}</li>
            ))}
          </ul>
        </details>
      )}
    </div>
  );
}

const networksText = (offer: MarketOffer) =>
  offer.sellableNetworks.map(marketNetworkLabel).join(", ");

export interface OfferListProps {
  offers: MarketOffer[];
  exterior: string | null;
  /** Yoğunlukta satır durur, "Satın al" çizilmez: S28 siparişi zaten açmaz. */
  acceptsNewOrders: boolean;
}

/** Teklifler: 1024 px'ten itibaren tablo, altında kart (04 §7.10 "Dar ekran"). */
export function OfferList(props: OfferListProps) {
  return (
    <>
      <OfferTable {...props} />
      <OfferCards {...props} />
    </>
  );
}

function OfferTable({ offers, exterior, acceptsNewOrders }: OfferListProps) {
  const t = useTranslations("marketProduct.offers");
  const scoreText = useScoreText();
  const measures = useMeasureTexts();
  const tSeller = useTranslations("marketCommon.seller");
  return (
    <div className="surface-card overflow-hidden max-lg:hidden">
      <table className="w-full text-left text-sm" aria-labelledby="offers-title">
        <thead>
          <tr className="border-b border-line bg-surface-2 text-xs text-fg-muted">
            <Head>{t("seller")}</Head>
            <Head>{t("approval")}</Head>
            <Head>{t("delivery")}</Head>
            <Head>{t("wear")}</Head>
            <Head>{t("details")}</Head>
            <Head>{t("networks")}</Head>
            <Head className="text-right">{t("price")}</Head>
            <Head>
              <span className="sr-only">{t("action")}</span>
            </Head>
          </tr>
        </thead>
        <tbody>
          {offers.map((offer) => {
            const { approval, delivery } = measures(offer.seller);
            return (
              <tr
                key={offer.listingId}
                className="border-b border-line last:border-b-0"
                data-testid="offer-row"
              >
                <Cell className="max-w-52">
                  <SellerLink seller={offer.seller} />
                  <p className="mb-1 text-xs text-fg-muted">
                    {scoreText(offer.seller.reputationScore)} ·{" "}
                    {tSeller("sales", { count: offer.seller.completedSaleCount })}
                  </p>
                  <Tags offer={offer} />
                </Cell>
                <Cell className="num">{approval}</Cell>
                <Cell className="num">{delivery}</Cell>
                <Cell>
                  <Wear offer={offer} exterior={exterior} />
                </Cell>
                <Cell className="max-w-44">
                  <Details offer={offer} />
                </Cell>
                <Cell className="max-w-28 text-fg-muted">{networksText(offer)}</Cell>
                <Cell className="num whitespace-nowrap text-right font-semibold">
                  {formatMarketPrice(offer.price)}
                </Cell>
                <Cell className="text-right">
                  {(acceptsNewOrders || offer.isOwn) && (
                    <OfferAction offer={offer} className={buttonClasses({ variant: "outline" })} />
                  )}
                </Cell>
              </tr>
            );
          })}
        </tbody>
      </table>
    </div>
  );
}

function Head({ className, children }: { className?: string; children: ReactNode }) {
  return (
    <th scope="col" className={cn("px-3 py-2.5 font-medium first:pl-5 last:pr-5", className)}>
      {children}
    </th>
  );
}
function Cell({ className, children }: { className?: string; children: ReactNode }) {
  return (
    <td className={cn("px-3 py-3 align-middle text-fg first:pl-5 last:pr-5", className)}>
      {children}
    </td>
  );
}

function OfferCards({ offers, exterior, acceptsNewOrders }: OfferListProps) {
  return (
    <ul aria-labelledby="offers-title" className="grid gap-3 md:grid-cols-2 lg:hidden">
      {offers.map((offer) => (
        <li
          key={offer.listingId}
          className="surface-card flex min-w-0 flex-col gap-3 p-4"
          data-testid="offer-card"
        >
          <div className="flex min-w-0 items-center justify-between gap-3">
            <SellerLink seller={offer.seller} />
            <span className="num shrink-0 text-base font-semibold text-fg">
              {formatMarketPrice(offer.price)}
            </span>
          </div>
          <Tags offer={offer} />
          <Wear offer={offer} exterior={exterior} />
          <Details offer={offer} />
          <SellerMetrics seller={offer.seller} />
          <p className="text-xs text-fg-muted">{networksText(offer)}</p>
          {(acceptsNewOrders || offer.isOwn) && (
            <OfferAction
              offer={offer}
              className={buttonClasses({
                variant: "outline",
                className: "mt-auto h-11 w-full",
              })}
            />
          )}
        </li>
      ))}
    </ul>
  );
}
