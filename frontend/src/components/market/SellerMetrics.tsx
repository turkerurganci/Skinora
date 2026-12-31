"use client";

import { useLocale, useTranslations } from "next-intl";
import type { SellerSummary } from "@/lib/market/types";
import { cn } from "@/lib/utils/cn";
import { formatNumber, formatPercent } from "@/lib/utils/format";

type Metrics = Pick<
  SellerSummary,
  "reputationScore" | "completedSaleCount" | "averageApprovalSeconds" | "deliveryRate"
>;

export type SellerMetric =
  | { kind: "score"; score: number }
  | { kind: "noScore" }
  | { kind: "sales"; count: number }
  | { kind: "approval"; minutes: number }
  | { kind: "delivery"; rate: number }
  | { kind: "newSeller" };

/** Yukarı yuvarlanır: 61 saniye "1 dk" görünüp satıcıyı olduğundan hızlı göstermesin. */
export function approvalMinutes(seconds: number): number {
  return Math.max(1, Math.ceil(seconds / 60));
}

/**
 * T208 kriter 8 — üç eşik (02 §24.3, 04 §7.8). Sunucu eşiğin altındaki ölçüyü
 * `null` verir: puan yoksa "Puanı henüz yok" (0 gösterilmez); onay süresi ya da
 * teslim oranı yoksa yerine "Yeni satıcı", ikisi de yoksa yine bir kez.
 */
export function sellerMetrics(seller: Metrics): SellerMetric[] {
  const { reputationScore, averageApprovalSeconds, deliveryRate } = seller;
  const result: SellerMetric[] = [
    reputationScore === null ? { kind: "noScore" } : { kind: "score", score: reputationScore },
    { kind: "sales", count: seller.completedSaleCount },
  ];
  if (averageApprovalSeconds !== null) {
    result.push({ kind: "approval", minutes: approvalMinutes(averageApprovalSeconds) });
  }
  if (deliveryRate !== null) result.push({ kind: "delivery", rate: deliveryRate });
  if (averageApprovalSeconds === null || deliveryRate === null) result.push({ kind: "newSeller" });
  return result;
}

/** Puan; oluşmamışsa sözle. 0 hiçbir hâlde yazılmaz. */
export function useScoreText(): (score: number | null) => string {
  const t = useTranslations("marketCommon.seller");
  const locale = useLocale();
  return (score) =>
    score === null
      ? t("noScore")
      : t("score", { score: formatNumber(score, locale, { maximumFractionDigits: 1 }) });
}

/**
 * T209 — onay süresi ve teslim oranı ayrı yerlerde yazılınca (S25 tablosu, S26
 * başlığı) aynı kural: eşiğin altındaki ölçünün yerine "Yeni satıcı", ikisi de
 * eşiğin altındaysa bir kez, ötekinin yerine çizgi.
 */
export function useMeasureTexts(): (seller: Metrics) => { approval: string; delivery: string } {
  const t = useTranslations("marketCommon.seller");
  const locale = useLocale();
  return ({ averageApprovalSeconds: seconds, deliveryRate: rate }) => ({
    approval:
      seconds === null ? t("newSeller") : t("minutes", { minutes: approvalMinutes(seconds) }),
    delivery:
      rate !== null ? formatPercent(rate * 100, locale) : seconds === null ? "–" : t("newSeller"),
  });
}

export function SellerMetrics({ seller, className }: { seller: Metrics; className?: string }) {
  const t = useTranslations("marketCommon.seller");
  const locale = useLocale();
  const scoreText = useScoreText();
  const text = (metric: SellerMetric): string => {
    switch (metric.kind) {
      case "score":
        return scoreText(metric.score);
      case "sales":
        return t("sales", { count: metric.count });
      case "approval":
        return t("approval", { minutes: metric.minutes });
      case "delivery":
        return t("delivery", { rate: formatPercent(metric.rate * 100, locale) });
      default:
        return t(metric.kind);
    }
  };
  return (
    <ul className={cn("flex flex-wrap gap-x-3 gap-y-1 text-xs text-fg-muted", className)}>
      {sellerMetrics(seller).map((metric) => (
        <li key={metric.kind} data-metric={metric.kind}>
          {text(metric)}
        </li>
      ))}
    </ul>
  );
}

/** Satıcının adı ve baş harfi. Steam avatarı hiçbir zaman gösterilmez (04 §7.8). */
export function SellerName({ seller }: { seller: Pick<SellerSummary, "displayName" | "initial"> }) {
  const t = useTranslations("marketCommon.seller");
  const name = seller.displayName ?? t("fallbackName");
  return (
    <span className="inline-flex min-w-0 items-center gap-2">
      <span
        aria-hidden="true"
        className="inline-flex h-8 w-8 shrink-0 items-center justify-center rounded-full bg-accent-soft text-sm font-semibold text-accent-text"
      >
        {seller.initial ?? name.charAt(0).toUpperCase()}
      </span>
      <span className="truncate text-sm font-medium text-fg">{name}</span>
    </span>
  );
}
