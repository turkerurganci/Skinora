"use client";

import type { ReactNode } from "react";
import Link from "next/link";
import { useLocale, useTranslations } from "next-intl";
import { ItemImage, rarityColorOf } from "@/components/ui/ItemImage";
import { MARKET_PATHS, asItemExterior } from "@/lib/market/catalog";
import { formatMarketPrice, formatWear } from "@/lib/market/format";
import type { MarketListing, MarketProductSummary } from "@/lib/market/types";

/** 8 px nadirlik karesi. Renk tek başına anlam taşımaz: adı ekran okuyucuya söylenir. */
export function RarityMark({ name, rarity }: { name: string; rarity: string | null }) {
  const t = useTranslations("marketCommon.item");
  const color = rarityColorOf(name, rarity ?? undefined);
  if (!color) return null;
  return (
    <span
      className="inline-block h-2 w-2 shrink-0 rounded-[2px]"
      style={{ background: color }}
      title={rarity ?? undefined}
      data-testid="rarity-mark"
    >
      {rarity && <span className="sr-only">{t("rarity", { rarity })}</span>}
    </span>
  );
}

/** "StatTrak™ · Görevde kullanılmış" — StatTrak ve Souvenir Steam'in özel adlarıdır. */
export function ItemVariant({
  item,
}: {
  item: Pick<MarketProductSummary, "exterior" | "isStatTrak" | "isSouvenir">;
}) {
  const t = useTranslations("marketCommon.exterior");
  const exterior = asItemExterior(item.exterior);
  const parts = [
    item.isStatTrak && "StatTrak™",
    item.isSouvenir && "Souvenir",
    exterior && t(exterior),
  ].filter(Boolean);
  return <>{parts.join(" · ")}</>;
}

export interface ProductProps {
  product: MarketProductSummary;
}

/** Kart çerçevesi (04 §11.9): görsel, ad, bir satır bilgi; çizginin altında fiyat ve not. */
function CardFrame({
  href,
  track,
  testId,
  item,
  detail,
  price,
  note,
}: {
  href: string;
  track: string;
  testId: string;
  item: Pick<MarketProductSummary, "name" | "rarity" | "imageUrl">;
  detail: ReactNode;
  price: ReactNode;
  note: ReactNode;
}) {
  return (
    <Link
      href={href}
      className="group flex h-full min-w-0 flex-col overflow-hidden rounded-[var(--radius-card)] border border-line bg-surface transition-colors duration-200 hover:border-line-strong"
      data-testid={testId}
      data-track={track}
    >
      <ItemImage
        src={item.imageUrl}
        name={item.name}
        type={item.rarity ?? undefined}
        backdrop="stage"
        className="aspect-[4/2.9] w-full [&>img]:transition-transform [&>img]:duration-200 motion-safe:group-hover:[&>img]:scale-105"
      />
      <span className="flex min-w-0 flex-1 flex-col p-3 sm:p-3.5">
        <span className="truncate text-sm font-medium text-fg" title={item.name}>
          {item.name}
        </span>
        <span className="mb-2.5 mt-1 flex min-h-5 items-center gap-1.5 text-xs text-fg-muted">
          <RarityMark name={item.name} rarity={item.rarity} />
          <span className="truncate">{detail}</span>
        </span>
        <span className="mt-auto flex flex-wrap items-baseline justify-between gap-x-2 border-t border-line pt-2.5">
          <span className="num text-[15px] font-semibold text-fg">{price}</span>
          <span className="text-xs text-fg-subtle">{note}</span>
        </span>
      </span>
    </Link>
  );
}

/** Ürün kartı (04 §11.9). Kartın tamamı ürüne gider. */
export function ProductCard({ product }: ProductProps) {
  const t = useTranslations("marketCommon.item");
  const locale = useLocale();
  return (
    <CardFrame
      href={`/${locale}${MARKET_PATHS.product(product.itemSlug)}`}
      track="MARKET_PRODUCT_OPEN"
      testId="product-card"
      item={product}
      detail={<ItemVariant item={product} />}
      price={
        <>
          <span className="sr-only">{t("lowestPrice")} </span>
          {formatMarketPrice(product.lowestPrice)}
        </>
      }
      note={t("sellerCount", { count: product.sellerCount })}
    />
  );
}

/**
 * S26'nın kartı (T209, 04 §7.11): satıcının tek ilanı. MK4 nadirliği ve StatTrak
 * bilgisini ayrı alanla vermez; StatTrak adın içindedir.
 */
export function ListingCard({
  listing,
  href,
  track,
  action,
}: {
  listing: MarketListing;
  href: string;
  track: string;
  /** Yoksa kart yalnız eşyayı ve fiyatı gösterir. */
  action: string | null;
}) {
  const t = useTranslations("marketCommon");
  const exterior = asItemExterior(listing.exterior);
  return (
    <CardFrame
      href={href}
      track={track}
      testId="listing-card"
      item={{ ...listing, rarity: null }}
      detail={[exterior && t(`exterior.${exterior}`), formatWear(listing.wear)]
        .filter(Boolean)
        .join(" · ")}
      price={formatMarketPrice(listing.price)}
      note={action && <span className="font-medium text-accent-text">{action}</span>}
    />
  );
}

/** Satır görünümü: aynı bilgi tek satırda; telefonda fiyat adın altına iner. */
export function ProductRow({ product }: ProductProps) {
  const t = useTranslations("marketCommon.item");
  const locale = useLocale();
  return (
    <Link
      href={`/${locale}${MARKET_PATHS.product(product.itemSlug)}`}
      className="flex min-w-0 items-center gap-3 rounded-[var(--radius-card)] border border-line bg-surface p-2.5 transition-colors duration-200 hover:border-line-strong sm:gap-4"
      data-testid="product-row"
      data-track="MARKET_PRODUCT_OPEN"
    >
      <ItemImage
        src={product.imageUrl}
        name={product.name}
        type={product.rarity ?? undefined}
        backdrop="stage"
        className="h-12 w-16 rounded-[var(--radius-control)] sm:h-16 sm:w-24"
      />
      <span className="flex min-w-0 flex-1 flex-col gap-x-4 sm:flex-row sm:items-center">
        <span className="min-w-0 flex-1">
          <span className="block truncate text-sm font-medium text-fg" title={product.name}>
            {product.name}
          </span>
          <span className="mt-0.5 flex items-center gap-1.5 text-xs text-fg-muted">
            <RarityMark name={product.name} rarity={product.rarity} />
            <span className="truncate">
              <ItemVariant item={product} />
            </span>
          </span>
        </span>
        <span className="mt-1 flex items-baseline gap-2 sm:mt-0 sm:flex-col sm:items-end sm:gap-0">
          <span className="num text-[15px] font-semibold text-fg">
            <span className="sr-only">{t("lowestPrice")} </span>
            {formatMarketPrice(product.lowestPrice)}
          </span>
          <span className="text-xs text-fg-subtle">
            {t("sellerCount", { count: product.sellerCount })}
          </span>
        </span>
      </span>
    </Link>
  );
}
