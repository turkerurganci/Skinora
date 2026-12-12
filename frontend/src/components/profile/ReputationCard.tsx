"use client";

import type { ReactNode } from "react";
import { useLocale, useTranslations } from "next-intl";
import { CircleCheck, CircleSlash, Info, Star, TrendingUp } from "lucide-react";
import { cn } from "@/lib/utils/cn";
import { formatNumber } from "@/lib/utils/format";
import { formatPercent, formatScore } from "./helpers";

/** Bu sayının altında oranlar istatistik olarak anlamsız; not gösterilir (Orta 9). */
const MIN_COMPLETED_FOR_RATES = 3;

export interface ReputationCardProps {
  variant: "own" | "public";
  reputationScore: number | null;
  completedTransactionCount: number;
  successfulTransactionRate: number | null;
  /** Only surfaced on the own profile — 04 §7.5 hides it on S09. */
  cancelRate?: number | null;
}

/**
 * 04 §7.4 (own — score, completed count, success rate, cancel rate) +
 * §7.5 (public — score, completed count, success rate; cancel rate
 * hidden by spec). T172i: ikonlu sayı kutuları; az veride oranlar "—" ve
 * açıklama (Orta 9 — "1 tamamlanan / %0 başarı" yan yana açıklamasızdı).
 */
export function ReputationCard({
  variant,
  reputationScore,
  completedTransactionCount,
  successfulTransactionRate,
  cancelRate,
}: ReputationCardProps) {
  const t = useTranslations("profile.reputation");
  const locale = useLocale();
  const fewData = completedTransactionCount < MIN_COMPLETED_FOR_RATES;
  const rate = (value: number | null | undefined) =>
    fewData ? "—" : formatPercent(value ?? null, locale);

  return (
    <section className="surface-card p-5 sm:p-6">
      <div className="mb-4 flex items-baseline justify-between gap-3">
        <h2 className="text-lg font-semibold text-fg">{t("title")}</h2>
        {variant === "public" && <p className="text-xs text-fg-subtle">{t("publicHint")}</p>}
      </div>
      {/* T172i doğrulama tur 3 S4-3 — herkese açık profilde üç kutu 390 px'de
          ~75 px'e düşüyor, "Tamamlanan" / "Transacciones" gibi tek kelime
          kutuya sığmayıp kenara değiyordu. Telefonda kutular satır olur
          (etiket solda, sayı sağda); sm'den itibaren üç sütun. */}
      <dl
        className={`grid gap-2 sm:gap-3 ${variant === "own" ? "grid-cols-2 lg:grid-cols-4" : "grid-cols-1 sm:grid-cols-3"}`}
      >
        <ReputationStat
          icon={<Star className="h-4 w-4" aria-hidden="true" />}
          label={t("score")}
          value={formatScore(reputationScore, locale)}
          inlineOnMobile={variant === "public"}
        />
        <ReputationStat
          icon={<CircleCheck className="h-4 w-4" aria-hidden="true" />}
          label={t("completedCount")}
          value={formatNumber(completedTransactionCount, locale)}
          inlineOnMobile={variant === "public"}
        />
        <ReputationStat
          icon={<TrendingUp className="h-4 w-4" aria-hidden="true" />}
          label={t("successRate")}
          value={rate(successfulTransactionRate)}
          inlineOnMobile={variant === "public"}
        />
        {variant === "own" && (
          <ReputationStat
            icon={<CircleSlash className="h-4 w-4" aria-hidden="true" />}
            label={t("cancelRate")}
            value={rate(cancelRate)}
          />
        )}
      </dl>
      {fewData && (
        <p
          className="mt-4 flex items-start gap-2 text-xs text-fg-subtle"
          data-testid="reputation-few-data"
        >
          <Info className="mt-px h-3.5 w-3.5 flex-none" aria-hidden="true" />
          {t("fewData", { count: MIN_COMPLETED_FOR_RATES })}
        </p>
      )}
    </section>
  );
}

function ReputationStat({
  icon,
  label,
  value,
  inlineOnMobile = false,
}: {
  icon: ReactNode;
  label: string;
  value: string;
  /** Telefonda tek satır (etiket solda, sayı sağda); sm'den itibaren kutu. */
  inlineOnMobile?: boolean;
}) {
  return (
    <div
      className={cn(
        "flex min-w-0 gap-2 rounded-[var(--radius-control)] border border-line bg-surface-2/60 p-3 sm:p-4",
        inlineOnMobile
          ? "flex-row items-center justify-between sm:flex-col sm:items-stretch sm:justify-start"
          : "flex-col",
      )}
    >
      <dt className="flex min-w-0 items-start gap-1.5 text-xs font-medium leading-snug text-fg-subtle">
        <span className="mt-px flex-none text-accent-text">{icon}</span>
        {label}
      </dt>
      <dd
        className={cn(
          "num font-semibold tracking-tight text-fg sm:text-2xl",
          inlineOnMobile ? "flex-none text-lg sm:mt-auto" : "mt-auto text-xl",
        )}
      >
        {value}
      </dd>
    </div>
  );
}
