"use client";

import { useEffect, useRef } from "react";
import Link from "next/link";
import { useLocale, useTranslations } from "next-intl";
import { Badge, type BadgeTone } from "@/components/ui/Badge";
import { Button, buttonClasses } from "@/components/ui/Button";
import { tDynamic } from "@/lib/i18n/dynamicKey";
import { MARKET_PATHS } from "@/lib/market/catalog";
import { readRefusal } from "@/lib/market/refusal";
import {
  isSellRefusal,
  ROW_REASONS,
  UNEXPECTED_ERROR,
  type PublishOutcome,
  type PublishRow,
} from "@/lib/market/sell";
import { RefusalText } from "./RefusalText";

const TONE: Record<PublishOutcome, BadgeTone> = {
  PUBLISHED: "success",
  PUBLISHED_HIDDEN: "warning",
  IN_REVIEW: "warning",
  NOT_PUBLISHED: "danger",
};

/** S27'nin sonucu, eşya eşya (04 §7.12 "Sonuç"). */
export function SellResults({
  rows,
  lost,
  names,
  remaining,
  onFix,
}: {
  rows: PublishRow[];
  /** Cevap gelmedi; liste satıcının ilanlarından okundu. */
  lost: boolean;
  names: Record<string, string>;
  remaining: number;
  onFix: () => void;
}) {
  const t = useTranslations("marketSell.result");
  const locale = useLocale();
  const title = useRef<HTMLHeadingElement>(null);
  // Form gitti; odak sonuca geçer, başlık ve sayılar okunur.
  useEffect(() => title.current?.focus(), []);
  const published = rows.filter((row) => row.outcome !== "NOT_PUBLISHED").length;

  return (
    <section aria-labelledby="sell-result-title" className="max-w-3xl space-y-4">
      <h1
        id="sell-result-title"
        ref={title}
        tabIndex={-1}
        className="text-2xl font-semibold tracking-[-0.02em] text-fg"
      >
        {t("title")}
      </h1>
      <p role="status" className="text-sm text-fg-muted" data-testid="result-summary">
        {lost
          ? t(published > 0 ? "foundSome" : "foundNone", { count: published })
          : t("summary", { published, total: rows.length })}
      </p>
      {rows.length > 0 && (
        <ul className="surface-card divide-y divide-line">
          {rows.map((row) => (
            <li
              key={row.assetId}
              className="flex flex-wrap items-start justify-between gap-x-4 gap-y-2 p-4"
              data-outcome={row.outcome}
            >
              <div className="min-w-0 flex-1 basis-56">
                <p className="text-sm font-medium text-fg [overflow-wrap:anywhere]">
                  {names[row.assetId] ?? t("item")}
                </p>
                <Reasons row={row} />
              </div>
              {row.reason === UNEXPECTED_ERROR ? (
                // Arandı, bulunamadı: "yayınlanmadı" demek bilmediğimizi söylemek olur.
                <Badge tone="warning">{t("unclear")}</Badge>
              ) : (
                <Badge tone={TONE[row.outcome]}>{t(`outcome.${row.outcome}`)}</Badge>
              )}
            </li>
          ))}
        </ul>
      )}
      <div className="flex flex-wrap gap-2">
        <Link
          href={`/${locale}${MARKET_PATHS.selling}`}
          className={buttonClasses({
            variant: remaining > 0 ? "secondary" : "primary",
            className: "max-lg:h-11",
          })}
          data-track="MARKET_SELLING_OPEN"
        >
          {t("sellerPanel")}
        </Link>
        <Button
          variant={remaining > 0 ? "primary" : "secondary"}
          onClick={onFix}
          className="max-lg:h-11"
          data-track="MARKET_SELL_FIX_REST"
        >
          {remaining > 0 ? t("fixRest", { count: remaining }) : t("sellMore")}
        </Button>
      </div>
    </section>
  );
}

function Reasons({ row }: { row: PublishRow }) {
  const tHidden = useTranslations("marketSell.hidden");
  const tReview = useTranslations("marketSell.review");
  const tRow = useTranslations("marketSell.notPublished");
  const tRefusal = useTranslations("marketSell.refusal");
  const className = "text-sm text-fg-muted";
  if (row.outcome === "NOT_PUBLISHED") {
    const reason = row.reason ?? "other";
    // Yarıda duran istekte satır, isteği durduran engelin kodunu taşır (07 MK8).
    const isRowReason = (ROW_REASONS as readonly string[]).includes(reason);
    return (
      <p className={className}>
        {!isRowReason && isSellRefusal(reason) ? (
          <RefusalText t={tRefusal} refusal={{ ...readRefusal(reason, null), until: null }} />
        ) : (
          tDynamic(tRow, reason, tRow("other"))
        )}
      </p>
    );
  }
  const texts = [
    ...row.hiddenReasons.map((reason) => tDynamic(tHidden, reason, tHidden("other"))),
    ...row.reviewReasons.map((reason) => tDynamic(tReview, reason, tReview("GENERAL"))),
  ];
  return [...new Set(texts)].map((text) => (
    <p key={text} className={className}>
      {text}
    </p>
  ));
}
