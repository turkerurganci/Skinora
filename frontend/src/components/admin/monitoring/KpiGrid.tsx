"use client";

import { useLocale, useTranslations } from "next-intl";
import { ArrowDown, ArrowUp, Minus } from "lucide-react";
import type { MonitoringKpi, MonitoringOverview } from "@/lib/api/monitoring";
import {
  KPI_GROUPS,
  KPI_POLARITY,
  RECORDED_SINCE_RELEASE,
  RECORDING_STARTED_AT,
  isBeforeRecording,
  type KpiKey,
} from "@/lib/monitoring/catalog";
import { formatDate, formatNumber, formatPercent } from "@/lib/utils/format";
import { cn } from "@/lib/utils/cn";
import { useMonitoringLabels } from "./labels";
import { Stat } from "./primitives";

export type KpiChange =
  | { kind: "none" }
  | { kind: "notRecorded" }
  | { kind: "same" }
  | {
      kind: "up" | "down";
      /** Relative change in percent, or the difference in points for a share. */
      amount: number;
      points: boolean;
      meaning: "good" | "bad" | "neutral";
    };

/**
 * Change against the previous period. Direction and meaning are separate: more
 * cancellations is "up" AND "bad". A previous value of 0 gives no percentage —
 * there is nothing to compare with.
 */
export function kpiChange(kpi: MonitoringKpi, previousFrom: string): KpiChange {
  if (
    RECORDED_SINCE_RELEASE.has(kpi.key) &&
    Date.parse(previousFrom) < Date.parse(RECORDING_STARTED_AT)
  ) {
    return { kind: "notRecorded" };
  }
  if (kpi.value === null || kpi.previousValue === null) return { kind: "none" };
  const value = Number(kpi.value);
  const previous = Number(kpi.previousValue);
  if (value === previous) return { kind: "same" };
  const points = kpi.unit === "PERCENT";
  if (previous === 0 && !points) return { kind: "none" };
  const difference = Math.abs(value - previous);
  const up = value > previous;
  const polarity = KPI_POLARITY[kpi.key as KpiKey] ?? "neutral";
  return {
    kind: up ? "up" : "down",
    amount: points ? difference : (difference / Math.abs(previous)) * 100,
    points,
    meaning: polarity === "neutral" ? "neutral" : up === (polarity === "good") ? "good" : "bad",
  };
}

function Change({ change }: { change: KpiChange }) {
  const t = useTranslations("adminMonitoring.change");
  const locale = useLocale();
  if (change.kind === "none" || change.kind === "notRecorded") {
    return (
      <p className="mt-1 text-xs text-fg-subtle">
        {change.kind === "none"
          ? t("none")
          : t("notRecorded", { date: formatDate(RECORDING_STARTED_AT, locale) })}
      </p>
    );
  }
  if (change.kind === "same") {
    return (
      <p className="mt-1 flex items-center gap-1 text-xs text-fg-subtle">
        <Minus className="h-3.5 w-3.5" aria-hidden="true" />
        {t("same")}
      </p>
    );
  }
  const Icon = change.kind === "up" ? ArrowUp : ArrowDown;
  const amount = change.points
    ? t("points", {
        value: formatNumber(change.amount, locale, { maximumFractionDigits: 1 }),
      })
    : formatPercent(change.amount, locale, change.amount < 10 ? 1 : 0);
  return (
    <p
      className={cn(
        "mt-1 flex flex-wrap items-center gap-x-1 text-xs font-medium",
        change.meaning === "good" && "text-success-text",
        change.meaning === "bad" && "text-danger-text",
        change.meaning === "neutral" && "text-fg-muted",
      )}
    >
      <Icon className="h-3.5 w-3.5" aria-hidden="true" />
      <span>{t(change.kind, { amount })}</span>
      {change.meaning !== "neutral" && <span>· {t(change.meaning)}</span>}
    </p>
  );
}

export function KpiGrid({ data }: { data: MonitoringOverview }) {
  const t = useTranslations("adminMonitoring");
  const labels = useMonitoringLabels();
  const byKey = new Map(data.kpis.map((kpi) => [kpi.key as string, kpi]));
  const before = isBeforeRecording(data.period.to);

  return (
    <div className="space-y-6">
      {KPI_GROUPS.map((group) => (
        <section key={group.key} aria-label={t(`kpiGroups.${group.key}`)}>
          <h2 className="mb-3 text-base font-semibold text-fg">{t(`kpiGroups.${group.key}`)}</h2>
          <div className="grid grid-cols-1 gap-3 min-[420px]:grid-cols-2 lg:grid-cols-3 xl:grid-cols-5">
            {(group.kpis as readonly KpiKey[]).map((key) => {
              const kpi = byKey.get(key);
              const known =
                kpi && kpi.value !== null && !(before && RECORDED_SINCE_RELEASE.has(key));
              return (
                <Stat
                  key={key}
                  help={key}
                  label={t(`kpis.${key}`)}
                  value={known ? labels.unit(kpi.value!, kpi.unit) : t("noData")}
                >
                  {known && <Change change={kpiChange(kpi, data.previousPeriod.from)} />}
                </Stat>
              );
            })}
          </div>
        </section>
      ))}
    </div>
  );
}
