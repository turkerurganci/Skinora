"use client";

import { useTranslations } from "next-intl";
import { CircleCheck, ExternalLink, TriangleAlert } from "lucide-react";
import type { TransactionDetailItem } from "@/lib/api/transactions";
import { ItemImage } from "@/components/ui/ItemImage";
import { buttonClasses } from "@/components/ui/Button";
import { cn } from "@/lib/utils/cn";

export interface SellerTradeCtaProps {
  /**
   * `detail.steamTradeOfferUrl` (07 §7.5) — in PAYMENT_RECEIVED this is the
   * BUYER's own trade URL, not an offer the platform built. Null defensively:
   * the backend only omits it if the buyer's URL was never stored, in which
   * case there is no link to open and the seller is told what to do instead.
   */
  tradeUrl: string | null | undefined;
  item: TransactionDetailItem;
}

/**
 * 04 §7.3 PAYMENT_RECEIVED × satıcı — **[Steam'de Trade Offer Gönder]**.
 *
 * The most critical cell of the v3.0 matrix: the awaited action is not on the
 * platform, it is on the seller, and the platform's only lever is this link.
 * It opens the buyer's trade URL in a new tab; the item is deliberately NOT
 * preselected (the platform is not a party to the trade and cannot build the
 * offer — 02 §2.2 step 6), which is why the item is repeated underneath as a
 * reminder and why the warning about sending the wrong item is not optional
 * decoration: a different item never raises the buyer's expected class count,
 * so delivery is never verified and the case ends up in a dispute (03 §6.3).
 *
 * T172i doğrulama S4-6 — ödeme gelmesi satıcı için olumlu bir olay: kart artık
 * uyarı sarısı değil, başarı/vurgu tonunda; yalnız yanlış eşya cümlesi uyarı
 * renginde. Eşya görseli `ItemImage` ile (görsel yoksa silah silueti).
 */
export function SellerTradeCta({ tradeUrl, item }: SellerTradeCtaProps) {
  const t = useTranslations("transactionDetail.actions.paymentReceived.seller");

  return (
    <div className="space-y-4 rounded-[var(--radius-card)] border border-success/30 bg-success-soft p-4 sm:p-5">
      <p className="flex items-start gap-2 text-sm font-semibold text-success-text">
        <CircleCheck className="mt-px h-4 w-4 flex-none" aria-hidden="true" />
        {t("title")}
      </p>

      <div className="flex items-center gap-3 rounded-[var(--radius-control)] border border-line bg-surface p-2.5">
        <ItemImage src={item.imageUrl} name={item.name} type={item.type} size="sm" />
        <div className="min-w-0">
          <p className="text-xs text-fg-subtle">{t("itemReminderLabel")}</p>
          <p className="truncate text-sm font-semibold text-fg" title={item.name}>
            {item.name}
          </p>
        </div>
      </div>

      {tradeUrl ? (
        <a
          href={tradeUrl}
          target="_blank"
          rel="noopener noreferrer"
          data-track="TRADE_OFFER_OPEN"
          data-testid="seller-trade-cta"
          className={cn(buttonClasses({ variant: "primary" }), "w-full sm:w-auto")}
        >
          {t("cta")}
          <ExternalLink className="h-4 w-4" aria-hidden="true" />
        </a>
      ) : (
        <p
          className="rounded-[var(--radius-control)] border border-danger/30 bg-danger-soft p-2 text-sm text-danger-text"
          role="alert"
          data-testid="seller-trade-cta-missing"
        >
          {t("missingLink")}
        </p>
      )}

      <p className="flex items-start gap-2 text-xs leading-relaxed text-fg-muted">
        <TriangleAlert
          className="mt-px h-3.5 w-3.5 flex-none text-warning-text"
          aria-hidden="true"
        />
        {t("warning")}
      </p>
    </div>
  );
}
