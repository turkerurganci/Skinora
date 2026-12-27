"use client";

import { useState } from "react";
import { useTranslations } from "next-intl";
import { FilterBar, Pagination } from "@/components/common";
import { VISIT_IDENTITIES, type VisitStats } from "@/lib/api/monitoring";
import { isBeforeRecording } from "@/lib/monitoring/catalog";
import { isGuid, isSteamId } from "@/lib/monitoring/filters";
import { resolvePeriod, type PeriodSelection } from "@/lib/monitoring/period";
import {
  useMonitoringVisits,
  useVisitSessions,
  type RefreshInterval,
} from "@/lib/hooks/useMonitoring";
import { ExportButton } from "./ExportButton";
import { useMonitoringLabels } from "./labels";
import { recordedValues } from "./recorded";
import { BarList, Freshness, NoData, Panel, QueryBlock, Stat, type BarItem } from "./primitives";
import { TimeSeriesChart } from "./TimeSeriesChart";
import { useMonitoringUrl } from "./useMonitoringUrl";
import { VisitDetail } from "./VisitDetail";
import { VisitSessionList } from "./VisitSessionList";

const PAGE_SIZE = 20;
const HOUR_MS = 3_600_000;

function Summary({ data }: { data: VisitStats }) {
  const t = useTranslations("adminMonitoring");
  const labels = useMonitoringLabels();
  const starts = data.series.map((point) => point.bucketStart);
  // The visits answer has no `bucket` field; the spacing says it.
  const bucket =
    starts.length > 1 && Date.parse(starts[1]) - Date.parse(starts[0]) > HOUR_MS ? "DAY" : "HOUR";
  const seconds = (value: number | null) => (value === null ? t("noData") : labels.seconds(value));
  const count = (key: string, label: string, value: number): BarItem => ({
    key,
    label,
    value,
    text: labels.number(value),
  });
  const lists: {
    help:
      | "topPages"
      | "exitPages"
      | "topActions"
      | "topErrors"
      | "referrers"
      | "devices"
      | "countries"
      | "locales";
    items: BarItem[];
  }[] = [
    {
      help: "topPages",
      items: data.topPages.map((row) => ({
        ...count(row.routeKey, labels.route(row.routeKey), row.views),
        hint: t("visits.pageVisitors", { count: row.visitors }),
      })),
    },
    {
      help: "exitPages",
      items: data.exitPages.map((row) =>
        count(row.routeKey, labels.route(row.routeKey), row.visits),
      ),
    },
    {
      help: "topActions",
      items: data.topActions.map((row) =>
        count(row.actionKey, labels.action(row.actionKey), row.count),
      ),
    },
    {
      help: "topErrors",
      items: data.topErrors.map((row) =>
        count(row.detail ?? "none", labels.error(row.detail), row.count),
      ),
    },
    {
      help: "referrers",
      items: data.referrers.map((row) => ({
        ...count(row.host ?? "none", row.host ?? t("visits.direct"), row.views),
        verbatim: row.host !== null,
      })),
    },
    {
      help: "devices",
      items: data.devices.map((row) =>
        count(row.deviceType, labels.deviceType(row.deviceType), row.views),
      ),
    },
    {
      help: "countries",
      items: data.countries.map((row) =>
        count(row.countryCode ?? "none", labels.country(row.countryCode), row.views),
      ),
    },
    {
      help: "locales",
      items: data.locales.map((row) => count(row.locale, labels.language(row.locale), row.views)),
    },
  ];

  return (
    <>
      <div className="grid grid-cols-1 gap-3 min-[420px]:grid-cols-2 lg:grid-cols-3 xl:grid-cols-6">
        <Stat
          label={t("visits.totalVisits")}
          help="visitSessions"
          value={labels.number(data.totalVisits)}
        />
        <Stat
          label={t("visits.visitors")}
          help="visitVisitors"
          value={labels.number(data.dailyVisitors)}
        />
        <Stat
          label={t("visits.knownVisits")}
          help="visitKnown"
          value={labels.number(data.knownVisits)}
        />
        <Stat
          label={t("visits.averageDuration")}
          help="visitDuration"
          value={seconds(data.averageDurationSeconds)}
        >
          {data.averageActiveSeconds !== null && (
            <p className="mt-1 text-xs text-fg-muted">
              {t("visits.averageActive", { time: labels.seconds(data.averageActiveSeconds) })}
            </p>
          )}
        </Stat>
        <Stat
          label={t("visits.totalViews")}
          help="visitTotal"
          value={labels.number(data.totalViews)}
        />
        <Stat
          label={t("visits.authenticatedViews")}
          help="visitAuthenticated"
          value={labels.number(data.authenticatedViews)}
        />
      </div>
      <Panel title={t("panels.viewsTrend")} help="viewsTrend">
        <TimeSeriesChart
          title={t("panels.viewsTrend")}
          starts={starts}
          bucket={bucket}
          unit={t("units.count")}
          format={labels.number}
          series={[
            {
              key: "views",
              label: t("visits.totalViews"),
              values: recordedValues(
                starts,
                data.series.map((point) => point.views),
                bucket,
              ),
            },
            {
              key: "visitors",
              label: t("series.visitors"),
              values: recordedValues(
                starts,
                data.series.map((point) => point.visitors),
                bucket,
              ),
            },
          ]}
        />
      </Panel>
      <div className="grid gap-4 lg:grid-cols-2">
        {lists.map(({ help, items }) => (
          <Panel key={help} title={t(`panels.${help}`)} help={help}>
            <BarList items={items} label={t(`panels.${help}`)} />
          </Panel>
        ))}
      </div>
    </>
  );
}

function Sessions({
  period,
  refetchInterval,
}: {
  period: PeriodSelection;
  refetchInterval: RefreshInterval;
}) {
  const t = useTranslations("adminMonitoring");
  const { get, setParams, tabHref, page } = useMonitoringUrl();
  const [error, setError] = useState<"steamId" | "transactionId" | null>(null);
  const steamId = isSteamId(get("steamId")) ? get("steamId") : undefined;
  const transactionId = isGuid(get("transactionId")) ? get("transactionId") : undefined;
  const identity = VISIT_IDENTITIES.find((value) => value !== "ALL" && value === get("identity"));
  const hasErrors = get("hasErrors") === "true" || undefined;
  const query = useVisitSessions(
    period,
    { steamId, transactionId, identity, hasErrors },
    page,
    PAGE_SIZE,
    { refetchInterval },
  );
  const active = {
    steamId,
    transactionId,
    identity,
    hasErrors: hasErrors ? "true" : undefined,
  };
  const initial = Object.fromEntries(
    Object.entries(active).filter((entry): entry is [string, string] => Boolean(entry[1])),
  );
  const none = {
    steamId: undefined,
    transactionId: undefined,
    identity: undefined,
    hasErrors: undefined,
    page: undefined,
  };

  return (
    <div className="space-y-4">
      <FilterBar
        key={JSON.stringify(initial)}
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
          {
            key: "identity",
            label: t("filters.identity"),
            kind: "select",
            options: [
              { value: "KNOWN", label: t("visits.identity.KNOWN") },
              { value: "ANONYMOUS", label: t("visits.identity.ANONYMOUS") },
            ],
          },
          {
            key: "hasErrors",
            label: t("filters.hasErrors"),
            kind: "select",
            options: [{ value: "true", label: t("visits.withErrors") }],
          },
        ]}
        onApply={(values) => {
          const user = values.steamId?.trim() ?? "";
          const transaction = values.transactionId?.trim() ?? "";
          if (user && !isSteamId(user)) return setError("steamId");
          if (transaction && !isGuid(transaction)) return setError("transactionId");
          setError(null);
          setParams({ ...none, ...values, steamId: user, transactionId: transaction });
        }}
        onClear={() => {
          setError(null);
          setParams(none);
        }}
      />
      {error && (
        <p role="alert" className="text-sm text-danger-text">
          {t(`filters.errors.${error}`)}
        </p>
      )}
      <QueryBlock query={query} skeleton="h-16">
        {(data) => (
          <Panel
            title={t("panels.sessionList")}
            help="sessionList"
            description={t("visits.count", { count: data.totalCount })}
          >
            {query.isError && <Freshness query={query} />}
            <VisitSessionList
              rows={data.items}
              hrefOf={(id) => tabHref("visits", { ...active, visit: id })}
            />
            <Pagination
              currentPage={data.page}
              totalPages={Math.ceil(data.totalCount / data.pageSize)}
              onPageChange={(next) => setParams({ page: next > 1 ? String(next) : undefined })}
              className="mt-4 justify-center"
            />
          </Panel>
        )}
      </QueryBlock>
    </div>
  );
}

function VisitsOverview({
  period,
  refetchInterval,
}: {
  period: PeriodSelection;
  refetchInterval: RefreshInterval;
}) {
  const t = useTranslations("adminMonitoring");
  const query = useMonitoringVisits(period, refetchInterval);
  if (isBeforeRecording(resolvePeriod(period).to)) {
    return <NoData>{t("visits.beforeRecording")}</NoData>;
  }
  return (
    <div className="space-y-6">
      <ExportButton dataset="VISITS" period={period} />
      <Sessions period={period} refetchInterval={refetchInterval} />
      <QueryBlock query={query}>
        {(data) => (
          <>
            <Freshness query={query} />
            <Summary data={data} />
          </>
        )}
      </QueryBlock>
    </div>
  );
}

/** The visit list and its summary, or one visit when `visit=<id>` is set. */
export function VisitsTab(props: { period: PeriodSelection; refetchInterval: RefreshInterval }) {
  const { get, tabHref } = useMonitoringUrl();
  const visit = get("visit");
  if (!isGuid(visit)) return <VisitsOverview {...props} />;
  const back = tabHref("visits", {
    steamId: get("steamId"),
    transactionId: get("transactionId"),
    identity: get("identity"),
    hasErrors: get("hasErrors"),
  });
  return <VisitDetail id={visit} backHref={back} refetchInterval={props.refetchInterval} />;
}
