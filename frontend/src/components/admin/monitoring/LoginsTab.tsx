"use client";

import { useLocale, useTranslations } from "next-intl";
import { FilterBar, Pagination, ResponsiveTable } from "@/components/common";
import { Badge } from "@/components/ui/Badge";
import type { LoginOutcome, LoginRow, LoginSummary } from "@/lib/api/monitoring";
import {
  LOGIN_REJECTION_REASONS,
  isBeforeRecording,
  type LoginRejectionReason,
} from "@/lib/monitoring/catalog";
import { resolvePeriod, type PeriodSelection } from "@/lib/monitoring/period";
import { useCanOpen, useMonitoringLogins, type RefreshInterval } from "@/lib/hooks/useMonitoring";
import { useNow } from "@/lib/hooks/useNow";
import { formatDateTimeSeconds } from "@/lib/utils/format";
import { cn } from "@/lib/utils/cn";
import { ExportButton } from "./ExportButton";
import { useMonitoringLabels } from "./labels";
import { BarList, Freshness, MaybeLink, NoData, Panel, QueryBlock, Stat } from "./primitives";
import { useMonitoringUrl } from "./useMonitoringUrl";

const PAGE_SIZE = 25;
const OUTCOMES = ["SUCCESS", "REJECTED"] as const satisfies readonly LoginOutcome[];

/** Sign-in rows; also used by the user detail page (without the user column). */
export function LoginTable({ rows, hideUser }: { rows: readonly LoginRow[]; hideUser?: boolean }) {
  const t = useTranslations("adminMonitoring");
  const locale = useLocale();
  const labels = useMonitoringLabels();
  const canOpen = useCanOpen();
  return (
    <ResponsiveTable
      ariaLabel={t("panels.loginTable")}
      data={rows}
      getRowKey={(row) => row.id}
      emptyMessage={t("logins.empty")}
      columns={[
        {
          key: "time",
          header: t("logins.columns.time"),
          cell: (row) => (
            <span className="num">{formatDateTimeSeconds(row.occurredAt, locale)}</span>
          ),
        },
        ...(hideUser
          ? []
          : [
              {
                key: "user",
                header: t("logins.columns.user"),
                cell: (row: LoginRow) => {
                  const steamId = row.user?.steamId ?? row.steamId;
                  if (!row.user) return steamId ?? t("logins.unknownPerson");
                  return (
                    <MaybeLink
                      href={`/${locale}/admin/users/${encodeURIComponent(steamId ?? "")}`}
                      allowed={steamId !== null && canOpen("/admin/users")}
                    >
                      {labels.userName(row.user, t("logins.unknownPerson"))}
                    </MaybeLink>
                  );
                },
              },
            ]),
        {
          key: "outcome",
          header: t("logins.columns.outcome"),
          cell: (row) =>
            row.outcome === "SUCCESS" ? (
              <Badge tone="success">{t("logins.outcome.SUCCESS")}</Badge>
            ) : (
              <span className="inline-block">
                <Badge tone="danger">{t("logins.outcome.REJECTED")}</Badge>
                <span className="mt-1 block text-xs text-fg-muted">
                  {[labels.reason(row.reason), labels.rejectionDetail(row.reason, row.detail)]
                    .filter(Boolean)
                    .join(" · ")}
                </span>
              </span>
            ),
        },
        {
          key: "place",
          header: t("logins.columns.place"),
          cell: (row) => (
            <span>
              {labels.country(row.countryCode)}
              {row.isVpn && (
                <span className="mt-0.5 block text-xs text-warning-text">{t("activity.vpn")}</span>
              )}
            </span>
          ),
        },
        {
          key: "device",
          header: t("logins.columns.device"),
          cell: (row) => (
            <span title={row.userAgent ?? undefined}>{labels.device(row.device)}</span>
          ),
        },
        {
          key: "ip",
          header: t("logins.columns.ip"),
          cell: (row) => (
            <span
              className={cn(
                "num",
                row.ipAddress?.includes(":") ? "break-all" : "whitespace-nowrap",
              )}
            >
              {row.ipAddress ?? t("unknown")}
            </span>
          ),
        },
      ]}
    />
  );
}

function Summary({ summary, recorded }: { summary: LoginSummary; recorded: boolean }) {
  const t = useTranslations("adminMonitoring");
  const labels = useMonitoringLabels();
  const now = useNow(30_000);
  const { setParams } = useMonitoringUrl();
  return (
    <>
      <div className="grid grid-cols-1 gap-3 min-[420px]:grid-cols-2 lg:grid-cols-5">
        <Stat
          label={t("logins.success")}
          help="loginSuccess"
          value={labels.number(summary.success)}
        />
        <Stat
          label={t("logins.rejected")}
          help="loginRejected"
          value={recorded ? labels.number(summary.rejected) : t("noData")}
        />
        <Stat
          label={t("logins.distinctUsers")}
          help="loginUsers"
          value={labels.number(summary.distinctUsers)}
        />
        <Stat
          label={t("logins.distinctIps")}
          help="loginIps"
          value={labels.number(summary.distinctIps)}
        />
        <Stat label={t("logins.vpn")} help="loginVpn" value={labels.number(summary.vpn)} />
      </div>
      <div className="grid gap-4 lg:grid-cols-3">
        <Panel title={t("panels.loginReasons")} help="loginReasons">
          <BarList
            label={t("panels.loginReasons")}
            items={summary.byReason.map((row) => ({
              key: row.reason,
              label: labels.reason(row.reason),
              value: row.count,
              text: labels.number(row.count),
            }))}
          />
        </Panel>
        <Panel title={t("panels.loginCountries")} help="loginCountries">
          <BarList
            label={t("panels.loginCountries")}
            items={summary.byCountry.map((row) => ({
              key: row.countryCode ?? "none",
              label: labels.country(row.countryCode),
              value: row.count,
              text: labels.number(row.count),
            }))}
          />
        </Panel>
        <Panel title={t("panels.loginTopIps")} help="loginTopIps">
          {summary.topRejectedIps.length === 0 ? (
            <NoData>{t("logins.noRejectedIps")}</NoData>
          ) : (
            <ul className="divide-y divide-line text-sm">
              {summary.topRejectedIps.map((row) => (
                <li key={row.ipAddress} className="py-2 first:pt-0 last:pb-0">
                  <div className="flex items-baseline justify-between gap-3">
                    <button
                      type="button"
                      onClick={() => setParams({ search: row.ipAddress, page: undefined })}
                      className="min-w-0 break-all text-left font-medium text-accent-text hover:underline num"
                    >
                      {row.ipAddress}
                    </button>
                    <span className="shrink-0 text-fg">
                      {t("logins.attempts", { count: row.count })}
                    </span>
                  </div>
                  <p className="text-xs text-fg-subtle">
                    {t("logins.lastAttempt", { time: labels.relative(row.lastAt, now) })}
                  </p>
                </li>
              ))}
            </ul>
          )}
        </Panel>
      </div>
    </>
  );
}

export function LoginsTab({
  period,
  refetchInterval,
}: {
  period: PeriodSelection;
  refetchInterval: RefreshInterval;
}) {
  const t = useTranslations("adminMonitoring");
  const { get, setParams, page } = useMonitoringUrl();
  const outcome = OUTCOMES.find((value) => value === get("outcome"));
  const reason = LOGIN_REJECTION_REASONS.find((value) => value === get("reason"));
  const search = get("search");
  const countryCode = /^[A-Z]{2}$/.test(get("countryCode") ?? "") ? get("countryCode") : undefined;
  const filters = { outcome, reason, search, countryCode };
  const query = useMonitoringLogins(period, filters, page, PAGE_SIZE, { refetchInterval });
  const recorded = !isBeforeRecording(resolvePeriod(period).to);
  const initial = Object.fromEntries(
    Object.entries(filters).filter((entry): entry is [string, string] => Boolean(entry[1])),
  );

  return (
    <div className="space-y-4">
      <FilterBar
        key={JSON.stringify(filters)}
        initialValues={initial}
        fields={[
          {
            key: "search",
            label: t("filters.search"),
            kind: "text",
            placeholder: t("filters.searchPlaceholder"),
          },
          {
            key: "outcome",
            label: t("filters.outcome"),
            kind: "select",
            options: OUTCOMES.map((value) => ({ value, label: t(`logins.outcome.${value}`) })),
          },
          {
            key: "reason",
            label: t("filters.reason"),
            kind: "select",
            options: LOGIN_REJECTION_REASONS.map((value: LoginRejectionReason) => ({
              value,
              label: t(`reasons.${value}`),
            })),
          },
          {
            key: "countryCode",
            label: t("filters.countryCode"),
            kind: "text",
            placeholder: t("filters.countryCodePlaceholder"),
          },
        ]}
        onApply={(values) =>
          setParams({
            search: values.search?.trim(),
            outcome: values.outcome,
            reason: values.reason,
            countryCode: values.countryCode?.trim().toUpperCase(),
            page: undefined,
          })
        }
        onClear={() =>
          setParams({
            search: undefined,
            outcome: undefined,
            reason: undefined,
            countryCode: undefined,
            page: undefined,
          })
        }
      />
      <ExportButton dataset="LOGINS" period={period} />
      <QueryBlock query={query}>
        {(data) => (
          <>
            <Freshness query={query} />
            <Summary summary={data.summary} recorded={recorded} />
            <Panel title={t("panels.loginTable")} help="loginTable">
              <LoginTable rows={data.items} />
              <Pagination
                currentPage={data.page}
                totalPages={Math.ceil(data.totalCount / data.pageSize)}
                onPageChange={(next) => setParams({ page: next > 1 ? String(next) : undefined })}
                className="mt-4 justify-center"
              />
            </Panel>
          </>
        )}
      </QueryBlock>
    </div>
  );
}
