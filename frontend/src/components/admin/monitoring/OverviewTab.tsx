"use client";

import { useLocale, useTranslations } from "next-intl";
import { ResponsiveTable } from "@/components/common";
import type { MonitoringOverview, OverviewPoint } from "@/lib/api/monitoring";
import { SMALL_SAMPLE, isBeforeRecording } from "@/lib/monitoring/catalog";
import {
  useMonitoringAttention,
  useMonitoringOverview,
  type RefreshInterval,
} from "@/lib/hooks/useMonitoring";
import type { PeriodSelection } from "@/lib/monitoring/period";
import { formatPercent } from "@/lib/utils/format";
import { AttentionPanel } from "./AttentionPanel";
import { ExportButton } from "./ExportButton";
import { KpiGrid } from "./KpiGrid";
import { useMonitoringLabels } from "./labels";
import { BarList, Freshness, NoData, Panel, QueryBlock } from "./primitives";
import { recordedValues } from "./recorded";
import { TimeSeriesChart, type ChartSeries } from "./TimeSeriesChart";

function Trends({ data }: { data: MonitoringOverview }) {
  const t = useTranslations("adminMonitoring");
  const labels = useMonitoringLabels();
  const starts = data.series.map((point) => point.bucketStart);
  const of = (key: Exclude<keyof OverviewPoint, "bucketStart">, recorded = false): ChartSeries => {
    const values = data.series.map((point) => Number(point[key]));
    return {
      key,
      label: t(`series.${key}`),
      values: recorded ? recordedValues(starts, values, data.bucket) : values,
    };
  };
  const charts: {
    help: "visitsTrend" | "loginsTrend" | "transactionsTrend" | "volumeTrend" | "newUsersTrend";
    series: ChartSeries[];
    kind?: "bar";
  }[] = [
    { help: "visitsTrend", series: [of("visits", true), of("visitors", true)] },
    { help: "loginsTrend", series: [of("logins"), of("rejectedLogins", true)] },
    {
      help: "transactionsTrend",
      series: [of("transactionsCreated"), of("transactionsCompleted"), of("transactionsCancelled")],
    },
    { help: "volumeTrend", series: [of("completedVolume")], kind: "bar" },
    { help: "newUsersTrend", series: [of("newUsers")], kind: "bar" },
  ];

  return (
    <div className="grid gap-4 lg:grid-cols-2">
      {charts.map(({ help, series, kind }) => (
        <Panel
          key={help}
          title={t(`panels.${help}`)}
          help={help}
          className="last:odd:lg:col-span-2"
        >
          <TimeSeriesChart
            title={t(`panels.${help}`)}
            starts={starts}
            bucket={data.bucket}
            series={series}
            kind={kind}
            unit={help === "volumeTrend" ? t("units.usdt") : t("units.count")}
            format={help === "volumeTrend" ? labels.amount : labels.number}
          />
        </Panel>
      ))}
    </div>
  );
}

function Funnel({ data }: { data: MonitoringOverview }) {
  const t = useTranslations("adminMonitoring");
  const locale = useLocale();
  const labels = useMonitoringLabels();
  const stages = data.transactionFunnel;
  const opened = stages[0]?.reached ?? 0;
  return (
    <Panel title={t("panels.funnel")} help="funnel" description={t("funnel.description")}>
      {opened === 0 ? (
        <NoData>{t("funnel.empty")}</NoData>
      ) : (
        <ol className="space-y-4" aria-label={t("panels.funnel")}>
          {stages.map((stage) => (
            <li key={stage.stage} data-testid={`funnel-${stage.stage}`}>
              <div className="flex items-baseline justify-between gap-3 text-sm">
                <span className="text-fg">{labels.stage(stage.stage)}</span>
                <span className="shrink-0 font-medium text-fg num">
                  {labels.number(stage.reached)}{" "}
                  <span className="text-fg-subtle">
                    ({formatPercent((stage.reached / opened) * 100, locale, 0)})
                  </span>
                </span>
              </div>
              <div className="mt-1.5 h-3 rounded-full bg-surface-2" aria-hidden="true">
                {stage.reached > 0 && (
                  <div
                    className="h-3 min-w-1 rounded-r-[4px] bg-chart-1"
                    style={{ width: `${(stage.reached / opened) * 100}%` }}
                  />
                )}
              </div>
              {(stage.lost > 0 || stage.inProgress > 0) && (
                <p className="mt-1 flex flex-wrap gap-x-3 text-xs">
                  {stage.lost > 0 && (
                    <span className="text-danger-text">
                      {t("funnel.lost", { count: stage.lost })}
                    </span>
                  )}
                  {stage.inProgress > 0 && (
                    <span className="text-fg-muted">
                      {t("funnel.inProgress", { count: stage.inProgress })}
                    </span>
                  )}
                </p>
              )}
            </li>
          ))}
        </ol>
      )}
    </Panel>
  );
}

function StageDurations({ data }: { data: MonitoringOverview }) {
  const t = useTranslations("adminMonitoring");
  const labels = useMonitoringLabels();
  const duration = (value: number | string | null) => (
    <span className="num">{value === null ? t("noData") : labels.minutes(Number(value))}</span>
  );
  return (
    <Panel title={t("panels.stageDurations")} help="stageDurations">
      <ResponsiveTable
        ariaLabel={t("panels.stageDurations")}
        data={data.stageDurations}
        getRowKey={(row) => `${row.from}-${row.to}`}
        emptyMessage={t("empty")}
        columns={[
          {
            key: "stage",
            header: t("durations.stage"),
            cell: (row) => `${labels.stage(row.from)} → ${labels.stage(row.to)}`,
          },
          {
            key: "median",
            header: t("durations.median"),
            cell: (row) => duration(row.medianMinutes),
          },
          { key: "p90", header: t("durations.p90"), cell: (row) => duration(row.p90Minutes) },
          {
            key: "sample",
            header: t("durations.sample"),
            cell: (row) =>
              row.sampleSize > 0 && row.sampleSize < SMALL_SAMPLE ? (
                <span className="text-warning-text">
                  {t("durations.smallSample", { count: row.sampleSize })}
                </span>
              ) : (
                labels.number(row.sampleSize)
              ),
          },
        ]}
      />
    </Panel>
  );
}

function Breakdowns({ data }: { data: MonitoringOverview }) {
  const t = useTranslations("adminMonitoring");
  const locale = useLocale();
  const labels = useMonitoringLabels();
  const recorded = !isBeforeRecording(data.period.to);
  const acquisition = (
    ["visitors", "logins", "usersLoggedIn", "newUsers", "usersCreatedTransaction"] as const
  ).filter((key) => recorded || key !== "visitors");
  const sum = (rows: readonly { count: number }[]) => rows.reduce((n, row) => n + row.count, 0);
  const share = (count: number, all: number) =>
    `${labels.number(count)} (${formatPercent((count / all) * 100, locale, 0)})`;
  const cancelled = sum(data.cancellations);
  const all = sum(data.statusDistribution);

  return (
    <>
      <Panel title={t("panels.acquisition")} help="acquisition">
        <BarList
          label={t("panels.acquisition")}
          items={acquisition.map((key) => ({
            key,
            label: t(`acquisition.${key}`),
            value: data.acquisition[key],
            text: labels.number(data.acquisition[key]),
          }))}
        />
      </Panel>
      <Panel title={t("panels.cancellations")} help="cancellations">
        <BarList
          label={t("panels.cancellations")}
          items={data.cancellations.map((row) => ({
            key: `${row.status}-${row.stage}`,
            label: labels.status(row.status),
            value: row.count,
            text: share(row.count, cancelled),
            hint: row.stage
              ? t("cancellations.stage", { stage: labels.status(row.stage) })
              : t("cancellations.unknownStage"),
          }))}
        />
      </Panel>
      <Panel title={t("panels.statusDistribution")} help="statusDistribution">
        <BarList
          label={t("panels.statusDistribution")}
          items={data.statusDistribution.map((row) => ({
            key: row.status,
            label: labels.status(row.status),
            value: row.count,
            text: share(row.count, all),
          }))}
        />
      </Panel>
      <Panel title={t("panels.networks")} help="networks">
        <BarList
          label={t("panels.networks")}
          items={data.networks.map((row) => ({
            key: row.network,
            label: labels.network(row.network),
            value: Number(row.completedVolume),
            text: labels.amount(row.completedVolume),
            hint: t("networks.count", { count: row.completedCount }),
          }))}
        />
      </Panel>
    </>
  );
}

export function OverviewTab({
  period,
  refetchInterval,
}: {
  period: PeriodSelection;
  refetchInterval: RefreshInterval;
}) {
  const attention = useMonitoringAttention(refetchInterval);
  const overview = useMonitoringOverview(period, refetchInterval);
  return (
    <div className="space-y-6">
      <QueryBlock query={attention} skeleton="h-12">
        {(data) => (
          <>
            {attention.isError && <Freshness query={attention} />}
            <AttentionPanel data={data} />
          </>
        )}
      </QueryBlock>
      <QueryBlock query={overview}>
        {(data) => (
          <>
            <Freshness query={overview} />
            <KpiGrid data={data} />
            <Trends data={data} />
            <div className="grid gap-4 lg:grid-cols-2">
              <Funnel data={data} />
              <StageDurations data={data} />
              <Breakdowns data={data} />
            </div>
            <ExportButton dataset="TRANSACTIONS" period={period} />
          </>
        )}
      </QueryBlock>
    </div>
  );
}
