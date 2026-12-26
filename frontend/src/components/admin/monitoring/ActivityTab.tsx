"use client";

import { useState } from "react";
import { useTranslations } from "next-intl";
import { FilterBar } from "@/components/common";
import { Button } from "@/components/ui/Button";
import { ACTIVITY_TYPES } from "@/lib/monitoring/catalog";
import { isGuid, isSteamId } from "@/lib/monitoring/filters";
import type { PeriodSelection } from "@/lib/monitoring/period";
import { useMonitoringActivity, type RefreshInterval } from "@/lib/hooks/useMonitoring";
import { cn } from "@/lib/utils/cn";
import { ActivitySentence, SeverityIcon } from "./ActivitySentence";
import { DayList } from "./DayList";
import { ExportButton } from "./ExportButton";
import { Freshness, NoData, Panel, QueryBlock } from "./primitives";
import { useMonitoringUrl } from "./useMonitoringUrl";

/** Everything that happened, newest first, as sentences. */
export function ActivityTab({
  period,
  refetchInterval,
}: {
  period: PeriodSelection;
  refetchInterval: RefreshInterval;
}) {
  const t = useTranslations("adminMonitoring");
  const { get, setParams } = useMonitoringUrl();
  const [error, setError] = useState<"steamId" | "transactionId" | null>(null);

  const requested = (get("types") ?? "").split(",");
  const types = ACTIVITY_TYPES.filter((type) => requested.includes(type));
  const steamId = isSteamId(get("steamId")) ? get("steamId") : undefined;
  const transactionId = isGuid(get("transactionId")) ? get("transactionId") : undefined;
  const query = useMonitoringActivity(period, { types, steamId, transactionId }, refetchInterval);
  const extended = (query.data?.pages.length ?? 0) > 1;

  function toggle(type: (typeof ACTIVITY_TYPES)[number]) {
    const next = ACTIVITY_TYPES.filter((x) =>
      x === type ? !types.includes(x) : types.includes(x),
    );
    setParams({ types: next.join(",") || undefined });
  }

  function apply(values: Record<string, string>) {
    const user = values.steamId?.trim() ?? "";
    const transaction = values.transactionId?.trim() ?? "";
    if (user && !isSteamId(user)) return setError("steamId");
    if (transaction && !isGuid(transaction)) return setError("transactionId");
    setError(null);
    setParams({ steamId: user, transactionId: transaction });
  }

  const initial: Record<string, string> = {};
  if (steamId) initial.steamId = steamId;
  if (transactionId) initial.transactionId = transactionId;

  return (
    <div className="space-y-4">
      <div role="group" aria-label={t("activity.typeFilter")} className="flex flex-wrap gap-1.5">
        <button
          type="button"
          aria-pressed={types.length === 0}
          onClick={() => setParams({ types: undefined })}
          className={chip(types.length === 0)}
        >
          {t("activity.allTypes")}
        </button>
        {ACTIVITY_TYPES.map((type) => (
          <button
            key={type}
            type="button"
            aria-pressed={types.includes(type)}
            onClick={() => toggle(type)}
            className={chip(types.includes(type))}
          >
            {t(`activityTypes.${type}`)}
          </button>
        ))}
      </div>
      <FilterBar
        key={`${steamId}|${transactionId}`}
        initialValues={initial}
        fields={[
          {
            key: "steamId",
            label: t("filters.steamId"),
            kind: "text",
            placeholder: t("filters.steamIdPlaceholder"),
          },
          {
            key: "transactionId",
            label: t("filters.transactionId"),
            kind: "text",
            placeholder: t("filters.transactionIdPlaceholder"),
          },
        ]}
        onApply={apply}
        onClear={() => {
          setError(null);
          setParams({ steamId: undefined, transactionId: undefined });
        }}
      />
      {error && (
        <p role="alert" className="text-sm text-danger-text">
          {t(`filters.errors.${error}`)}
        </p>
      )}
      <ExportButton dataset="ACTIVITY" period={period} />
      <QueryBlock query={query}>
        {(data) => {
          const items = data.pages.flatMap((page) => page.items);
          return (
            <>
              <Freshness query={query} />
              {extended && refetchInterval !== false && (
                <p className="rounded-[var(--radius-control)] bg-info-soft px-3 py-2 text-sm text-info-text">
                  {t("activity.paused")}
                </p>
              )}
              <Panel title={t("panels.activity")} help="activity">
                {items.length === 0 ? (
                  <NoData>{t("activity.empty")}</NoData>
                ) : (
                  <DayList
                    label={t("panels.activity")}
                    rows={items.map((item) => ({
                      key: item.id,
                      at: item.occurredAt,
                      icon: <SeverityIcon severity={item.severity} />,
                      content: <ActivitySentence item={item} />,
                    }))}
                  />
                )}
                {query.isFetchNextPageError && (
                  <p role="alert" className="mt-3 text-center text-sm text-danger-text">
                    {t("activity.moreFailed")}
                  </p>
                )}
                {query.hasNextPage && (
                  <div className="mt-4 text-center">
                    <Button
                      variant="outline"
                      disabled={query.isFetchingNextPage}
                      onClick={() => void query.fetchNextPage()}
                    >
                      {query.isFetchingNextPage ? t("activity.loadingMore") : t("activity.more")}
                    </Button>
                  </div>
                )}
              </Panel>
            </>
          );
        }}
      </QueryBlock>
    </div>
  );
}

function chip(selected: boolean): string {
  return cn(
    "h-8 rounded-full border px-3 text-[13px] transition-colors",
    selected
      ? "border-accent bg-accent-soft font-medium text-accent-text"
      : "border-line-strong text-fg-muted hover:border-accent hover:text-fg",
  );
}
