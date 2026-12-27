"use client";

import { useLocale, useTranslations } from "next-intl";
import { ResponsiveTable } from "@/components/common";
import { Badge, type BadgeTone } from "@/components/ui/Badge";
import type { SystemStatus } from "@/lib/api/monitoring";
import { useMonitoringSystem, type RefreshInterval } from "@/lib/hooks/useMonitoring";
import { useNow } from "@/lib/hooks/useNow";
import { formatDateTime, formatNumber, formatPercent } from "@/lib/utils/format";
import { cn } from "@/lib/utils/cn";
import { useMonitoringLabels } from "./labels";
import { Freshness, NoData, Panel, QueryBlock } from "./primitives";

const STATUS_TONE: Record<string, BadgeTone> = { UP: "success", DOWN: "danger" };
/** The background worker signs in every 30 seconds; five minutes is a stop. */
const HEARTBEAT_LATE_MS = 5 * 60_000;
const DATABASE_WARNING_PERCENT = 80;

function gigabytes(bytes: number, locale: string): string {
  const mb = bytes / 1024 ** 2;
  return mb < 1024
    ? `${formatNumber(mb, locale, { maximumFractionDigits: 0 })} MB`
    : `${formatNumber(mb / 1024, locale, { maximumFractionDigits: 1 })} GB`;
}

/** "3 minutes ago", exact time on hover; a sentence when there is none. */
function When({ at, now, none }: { at: string | null; now: number; none: string }) {
  const locale = useLocale();
  const labels = useMonitoringLabels();
  if (!at) return <span className="text-fg-subtle">{none}</span>;
  return (
    <time dateTime={at} title={formatDateTime(at, locale)}>
      {labels.relative(at, now)}
    </time>
  );
}

function Problem({ count }: { count: number }) {
  const labels = useMonitoringLabels();
  return (
    <span className={cn("num", count > 0 && "font-semibold text-danger-text")}>
      {labels.number(count)}
    </span>
  );
}

function Status({ data }: { data: SystemStatus }) {
  const t = useTranslations("adminMonitoring");
  const locale = useLocale();
  const labels = useMonitoringLabels();
  const now = useNow(15_000);
  const { database, heartbeat } = data;
  const usedShare =
    database?.usedBytes != null && database.limitBytes
      ? (database.usedBytes / database.limitBytes) * 100
      : null;
  const late = !heartbeat?.lastAt || now - Date.parse(heartbeat.lastAt) > HEARTBEAT_LATE_MS;

  return (
    <>
      <Panel title={t("panels.components")} help="components">
        <ul className="grid gap-3 sm:grid-cols-2 lg:grid-cols-3">
          {data.components.map((component) => {
            const status = component.status in STATUS_TONE ? component.status : "UNKNOWN";
            return (
              <li
                key={component.key}
                className="rounded-[var(--radius-control)] border border-line p-3"
              >
                <div className="flex items-start justify-between gap-3">
                  <span className="min-w-0 font-medium text-fg">
                    {labels.component(component.key)}
                  </span>
                  <Badge tone={STATUS_TONE[status] ?? "neutral"} dot>
                    {t(`system.status.${status as "UP" | "DOWN" | "UNKNOWN"}`)}
                  </Badge>
                </div>
                {component.note && (
                  <p className="mt-2 text-sm text-danger-text">
                    {component.note === "OUTAGE"
                      ? t("system.notes.OUTAGE")
                      : t("system.notes.PROBE_FAILED")}
                  </p>
                )}
                <p className="mt-2 text-xs text-fg-subtle">
                  {t("system.lastChecked")}{" "}
                  <When at={component.lastCheckedAt} now={now} none={t("system.neverChecked")} />
                </p>
              </li>
            );
          })}
        </ul>
      </Panel>
      <div className="grid gap-4 lg:grid-cols-2">
        <Panel title={t("panels.outbound")} help="outbound">
          <ResponsiveTable
            ariaLabel={t("panels.outbound")}
            data={data.outbound}
            getRowKey={(row) => row.network}
            emptyMessage={t("noData")}
            columns={[
              {
                key: "network",
                header: t("system.columns.network"),
                cell: (row) => labels.network(row.network),
              },
              {
                key: "approval",
                header: t("system.columns.awaitingApproval"),
                cell: (row) => (
                  <span
                    className={cn(
                      "num",
                      row.awaitingApproval > 0 && "font-semibold text-warning-text",
                    )}
                  >
                    {labels.number(row.awaitingApproval)}
                  </span>
                ),
              },
              {
                key: "pending",
                header: t("system.columns.pending"),
                cell: (row) => <span className="num">{labels.number(row.pending)}</span>,
              },
              {
                key: "failed",
                header: t("system.columns.failed"),
                cell: (row) => <Problem count={row.failed} />,
              },
              {
                key: "oldest",
                header: t("system.columns.oldest"),
                cell: (row) => (
                  <When at={row.oldestPendingAt} now={now} none={t("system.nothingWaiting")} />
                ),
              },
            ]}
          />
        </Panel>
        <Panel title={t("panels.notifications")} help="notifications">
          <ResponsiveTable
            ariaLabel={t("panels.notifications")}
            data={data.notifications}
            getRowKey={(row) => row.channel}
            emptyMessage={t("noData")}
            columns={[
              {
                key: "channel",
                header: t("system.columns.channel"),
                cell: (row) => labels.channel(row.channel),
              },
              {
                key: "sent",
                header: t("system.columns.sent"),
                cell: (row) => <span className="num">{labels.number(row.sent)}</span>,
              },
              {
                key: "failed",
                header: t("system.columns.failed"),
                cell: (row) => <Problem count={row.failed} />,
              },
              {
                key: "pending",
                header: t("system.columns.pending"),
                cell: (row) => <span className="num">{labels.number(row.pending)}</span>,
              },
            ]}
          />
        </Panel>
        <Panel title={t("panels.reconciliation")} help="reconciliation">
          {data.reconciliation.length === 0 ? (
            <NoData>{t("noData")}</NoData>
          ) : (
            <ul className="space-y-3 text-sm">
              {data.reconciliation.map((row) => (
                <li key={row.network} className="flex flex-wrap items-center gap-x-3 gap-y-1">
                  <span className="font-medium text-fg">{labels.network(row.network)}</span>
                  {row.lastRunOk === null ? (
                    <Badge>{t("system.reconciliation.unknown")}</Badge>
                  ) : row.mismatchCount ? (
                    <Badge tone="danger">
                      {t("system.reconciliation.mismatch", { count: row.mismatchCount })}
                    </Badge>
                  ) : !row.lastRunOk || row.mismatchCount === null ? (
                    <Badge tone="warning">{t("system.reconciliation.failed")}</Badge>
                  ) : (
                    <Badge tone="success">{t("system.reconciliation.ok")}</Badge>
                  )}
                  <span className="text-xs text-fg-subtle">
                    <When at={row.lastRunAt} now={now} none={t("system.neverRun")} />
                  </span>
                </li>
              ))}
            </ul>
          )}
        </Panel>
        <Panel title={t("panels.heartbeat")} help="heartbeat">
          <p className="flex flex-wrap items-center gap-3 text-sm text-fg">
            <Badge tone={late ? "danger" : "success"} dot>
              {late ? t("system.heartbeat.late") : t("system.heartbeat.ok")}
            </Badge>
            <span className="text-fg-muted">
              {t("system.heartbeat.last")}{" "}
              <When at={heartbeat?.lastAt ?? null} now={now} none={t("noData")} />
            </span>
          </p>
        </Panel>
        <Panel title={t("panels.database")} help="database" className="lg:col-span-2">
          {!database ? (
            <NoData>{t("system.database.unknown")}</NoData>
          ) : (
            <div className="space-y-3 text-sm text-fg">
              <p>
                {database.usedBytes === null
                  ? t("noData")
                  : database.limitBytes
                    ? t("system.database.usage", {
                        used: gigabytes(database.usedBytes, locale),
                        limit: gigabytes(database.limitBytes, locale),
                        share: formatPercent(usedShare ?? 0, locale, 0),
                      })
                    : t("system.database.usageNoLimit", {
                        used: gigabytes(database.usedBytes, locale),
                      })}
              </p>
              {usedShare !== null && (
                <div className="h-2.5 rounded-full bg-surface-2" aria-hidden="true">
                  <div
                    className={cn(
                      "h-2.5 min-w-1 rounded-full",
                      usedShare >= DATABASE_WARNING_PERCENT ? "bg-warning" : "bg-chart-1",
                    )}
                    style={{ width: `${Math.min(100, usedShare)}%` }}
                  />
                </div>
              )}
              {usedShare !== null && usedShare >= DATABASE_WARNING_PERCENT && (
                <p className="text-warning-text">{t("system.database.nearlyFull")}</p>
              )}
              <p className="text-fg-muted">
                {t("system.database.backup")}{" "}
                <When
                  at={database.lastFullBackupAt}
                  now={now}
                  none={t("system.database.noBackup")}
                />
              </p>
            </div>
          )}
        </Panel>
      </div>
    </>
  );
}

/** Is everything the site depends on working? Always "now", not the period. */
export function SystemTab({ refetchInterval }: { refetchInterval: RefreshInterval }) {
  const t = useTranslations("adminMonitoring.system");
  const query = useMonitoringSystem(refetchInterval);
  return (
    <QueryBlock query={query}>
      {(data) => (
        <>
          <p className="text-sm text-fg-muted">{t("description")}</p>
          <Freshness query={query} />
          <Status data={data} />
        </>
      )}
    </QueryBlock>
  );
}
