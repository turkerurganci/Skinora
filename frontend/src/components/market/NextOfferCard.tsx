"use client";

import Link from "next/link";
import { useLocale, useTranslations } from "next-intl";
import { buttonClasses } from "@/components/ui/Button";
import { MARKET_PATHS } from "@/lib/market/catalog";
import { formatMarketAmount, formatMarketPrice, formatWear } from "@/lib/market/format";
import type { NextOffer } from "@/lib/market/refusal";
import { SellerMetrics, SellerName } from "./SellerMetrics";

/** "1.00" → "+1.00"; eksi gerçek eksi işaretiyle yazılır. */
function signed(amount: string): string {
  if (amount.startsWith("-")) return `−${formatMarketAmount(amount.slice(1))}`;
  return Number(amount) === 0 ? formatMarketAmount(amount) : `+${formatMarketAmount(amount)}`;
}

/**
 * S28 ve S29'un "sıradaki teklif" kartı (04 §7.13). Yalnız bir bağlantıdır: o
 * teklifin S28'ini açar, kendiliğinden sipariş vermez ve hiçbir istek göndermez.
 */
export function NextOfferCard({ offer }: { offer: NextOffer | null }) {
  const t = useTranslations("marketCheckout.nextOffer");
  const tItem = useTranslations("marketCommon.item");
  const locale = useLocale();
  if (!offer) {
    return (
      <div className="surface-card p-5" data-testid="no-next-offer">
        <p className="text-sm text-fg">{t("none")}</p>
        <Link
          href={`/${locale}${MARKET_PATHS.home}`}
          className={buttonClasses({ variant: "secondary", className: "mt-4 max-lg:h-11" })}
        >
          {t("backToMarket")}
        </Link>
      </div>
    );
  }
  const lines = [
    [t("price"), formatMarketPrice(offer.price)],
    [t("total"), formatMarketPrice(offer.totalAmount)],
    [t("difference"), `${signed(offer.priceDifference)} USDT`],
  ];
  return (
    <section
      aria-labelledby="next-offer-title"
      className="surface-card p-5"
      data-testid="next-offer"
    >
      <h2 id="next-offer-title" className="text-base font-semibold text-fg">
        {t("title")}
      </h2>
      <div className="mt-3 space-y-1.5">
        <SellerName seller={offer.seller} />
        <SellerMetrics seller={offer.seller} />
        <p className="num text-xs text-fg-muted">
          {tItem("wearValue", { wear: formatWear(offer.wear) })}
        </p>
      </div>
      <dl className="mt-3 text-sm">
        {lines.map(([name, value]) => (
          <div key={name} className="flex items-baseline justify-between gap-4 py-1">
            <dt className="text-fg-muted">{name}</dt>
            <dd className="num font-medium text-fg">{value}</dd>
          </div>
        ))}
      </dl>
      <Link
        href={`/${locale}${MARKET_PATHS.checkout(offer.listingId)}`}
        className={buttonClasses({ className: "mt-4 w-full max-lg:h-11" })}
        data-track="MARKET_NEXT_OFFER_OPEN"
      >
        {t("open")}
      </Link>
    </section>
  );
}
