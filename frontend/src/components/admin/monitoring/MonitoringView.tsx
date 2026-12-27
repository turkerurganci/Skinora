"use client";

import { useState } from "react";
import Link from "next/link";
import { useTranslations } from "next-intl";
import { MONITORING_TABS } from "@/lib/monitoring/catalog";
import { periodParams } from "@/lib/monitoring/period";
import { REFRESH_MS } from "@/lib/hooks/useMonitoring";
import { cn } from "@/lib/utils/cn";
import { ActivityTab } from "./ActivityTab";
import { LoginsTab } from "./LoginsTab";
import { OverviewTab } from "./OverviewTab";
import { PeriodBar } from "./PeriodBar";
import { SystemTab } from "./SystemTab";
import { useMonitoringUrl } from "./useMonitoringUrl";
import { VisitsTab } from "./VisitsTab";

/** S23 — monitoring (04 §8.12). Read-only. */
export function MonitoringView() {
  const t = useTranslations("adminMonitoring");
  const { tab, period, tabHref, setParams } = useMonitoringUrl();
  const [autoRefresh, setAutoRefresh] = useState(true);
  const refetchInterval = autoRefresh ? REFRESH_MS : false;
  const periodKey = `${period.preset}|${period.from}|${period.to}`;

  return (
    <div className="mx-auto w-full max-w-6xl px-4 py-6">
      <h1 className="text-2xl font-semibold text-fg">{t("title")}</h1>
      <p className="mt-1 text-sm text-fg-muted">{t("subtitle")}</p>

      <nav aria-label={t("tabsLabel")} className="mt-5 flex flex-wrap gap-x-1 border-b border-line">
        {MONITORING_TABS.map((key) => (
          <Link
            key={key}
            href={tabHref(key)}
            aria-current={tab === key ? "page" : undefined}
            className={cn(
              "-mb-px border-b-2 px-3 py-2.5 text-sm font-medium transition-colors",
              tab === key
                ? "border-accent text-accent-text"
                : "border-transparent text-fg-muted hover:text-fg",
            )}
          >
            {t(`tabs.${key}`)}
          </Link>
        ))}
      </nav>

      <div className="my-5 flex flex-wrap items-start justify-between gap-x-6 gap-y-3">
        {/* The system tab always shows the present; a period would mislead. */}
        {tab !== "system" && (
          <PeriodBar
            key={periodKey}
            period={period}
            onChange={(next) => setParams({ ...periodParams(next), page: undefined })}
          />
        )}
        <label className="flex h-9 cursor-pointer items-center gap-2 text-sm text-fg-muted">
          <input
            type="checkbox"
            role="switch"
            checked={autoRefresh}
            onChange={(event) => setAutoRefresh(event.target.checked)}
            className="h-4 w-4 accent-[var(--sk-accent)]"
          />
          {t("refresh.auto")}
        </label>
      </div>

      {tab === "overview" && <OverviewTab period={period} refetchInterval={refetchInterval} />}
      {tab === "activity" && <ActivityTab period={period} refetchInterval={refetchInterval} />}
      {tab === "logins" && <LoginsTab period={period} refetchInterval={refetchInterval} />}
      {tab === "visits" && <VisitsTab period={period} refetchInterval={refetchInterval} />}
      {tab === "system" && <SystemTab refetchInterval={refetchInterval} />}
    </div>
  );
}
