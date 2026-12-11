"use client";

import { useLocale, useTranslations } from "next-intl";
import { Skeleton } from "@/components/common";
import { cn } from "@/lib/utils/cn";
import { formatNumber, formatPercent } from "@/lib/utils/format";
import type { UserStats } from "@/lib/api/users";

export interface StatsCardsProps {
  stats: UserStats | undefined;
  isLoading: boolean;
  isError: boolean;
  className?: string;
}

/**
 * Kullanıcı özeti (T172i): tek kart, üç satır. Az veride oran yerine "henüz
 * yeterli veri yok" (tur Orta 9 — "1 tamamlanan / %0 başarı" açıklamasız
 * yan yana duruyordu). Oran API'de kesir (0–1), burada ×100.
 */
const MIN_COMPLETED_FOR_RATE = 3;

export function StatsCards({ stats, isLoading, isError, className }: StatsCardsProps) {
  const t = useTranslations("dashboard.stats");
  const locale = useLocale();

  if (isLoading) {
    return (
      <div className={cn("surface-card space-y-3 p-5", className)} aria-busy="true">
        {[0, 1, 2].map((i) => (
          <Skeleton key={i} className="h-10" />
        ))}
      </div>
    );
  }

  const rows: Array<{ label: string; value: string; hint?: string }> =
    isError || !stats
      ? [
          { label: t("completed"), value: "—" },
          { label: t("successRate"), value: "—" },
          { label: t("score"), value: "—" },
        ]
      : [
          { label: t("completed"), value: formatNumber(stats.completedTransactionCount, locale) },
          stats.completedTransactionCount < MIN_COMPLETED_FOR_RATE
            ? { label: t("successRate"), value: "—", hint: t("notEnoughData") }
            : {
                label: t("successRate"),
                value: formatPercent(stats.successfulTransactionRate * 100, locale, 0),
              },
          {
            label: t("score"),
            value:
              stats.reputationScore === null
                ? "—"
                : formatNumber(stats.reputationScore, locale, {
                    minimumFractionDigits: 1,
                    maximumFractionDigits: 1,
                  }),
            hint: stats.reputationScore === null ? t("newUser") : undefined,
          },
        ];

  return (
    <div className={cn("surface-card p-5", className)}>
      <p className="text-xs font-semibold uppercase tracking-[0.14em] text-fg-subtle">
        {t("title")}
      </p>
      <dl className="mt-3 divide-y divide-line">
        {rows.map((r) => (
          <div key={r.label} className="flex items-baseline justify-between gap-3 py-2.5">
            <dt className="text-sm text-fg-muted">{r.label}</dt>
            <dd className="text-right">
              <span className="num text-lg font-semibold text-fg">{r.value}</span>
              {r.hint && <span className="block text-xs text-fg-subtle">{r.hint}</span>}
            </dd>
          </div>
        ))}
      </dl>
    </div>
  );
}
