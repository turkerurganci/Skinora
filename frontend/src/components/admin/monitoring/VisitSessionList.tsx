"use client";

import { Fragment } from "react";
import Link from "next/link";
import { useLocale, useTranslations } from "next-intl";
import type { VisitSessionRow } from "@/lib/api/monitoring";
import { formatDateTime } from "@/lib/utils/format";
import { cn } from "@/lib/utils/cn";
import { useMonitoringLabels } from "./labels";
import { NoData } from "./primitives";

/** "on the site now" with a green dot, "in the background", or how it ended. */
export function VisitPresence({
  visit,
}: {
  visit: Pick<VisitSessionRow, "presence" | "endReason">;
}) {
  const t = useTranslations("adminMonitoring.visits.presence");
  const labels = useMonitoringLabels();
  if (visit.presence === "ENDED") return <span>{labels.endReason(visit.endReason)}</span>;
  const active = visit.presence === "ACTIVE";
  return (
    <span
      className={cn(
        "inline-flex items-center gap-1.5",
        active ? "font-medium text-success-text" : "text-fg-muted",
      )}
    >
      <span
        className={cn("h-2 w-2 rounded-full", active ? "bg-success" : "bg-fg-subtle")}
        aria-hidden="true"
      />
      {active ? t("ACTIVE") : t("BACKGROUND")}
    </span>
  );
}

/** "12 min (8 min on screen)". */
export function VisitDuration({
  visit,
}: {
  visit: Pick<VisitSessionRow, "durationSeconds" | "activeSeconds">;
}) {
  const t = useTranslations("adminMonitoring.visits");
  const labels = useMonitoringLabels();
  return (
    <span className="num">
      {t("duration", {
        total: labels.seconds(visit.durationSeconds),
        active: labels.seconds(visit.activeSeconds),
      })}
    </span>
  );
}

/** One line per visit; the whole line opens the visit. */
export function VisitSessionList({
  rows,
  hrefOf,
  hideUser,
}: {
  rows: readonly VisitSessionRow[];
  hrefOf: (id: string) => string;
  hideUser?: boolean;
}) {
  const t = useTranslations("adminMonitoring.visits");
  const locale = useLocale();
  const labels = useMonitoringLabels();
  if (rows.length === 0) return <NoData>{t("empty")}</NoData>;
  return (
    <ul className="divide-y divide-line overflow-hidden rounded-[var(--radius-control)] border border-line">
      {rows.map((visit) => {
        const facts = [
          visit.visitNumber !== null && t("visitNumber", { number: visit.visitNumber }),
          <VisitDuration key="duration" visit={visit} />,
          t("pages", { count: visit.pageViews }),
          t("actions", { count: visit.actions }),
          visit.errors > 0 && (
            <span key="errors" className="font-medium text-danger-text">
              {t("errors", { count: visit.errors })}
            </span>
          ),
          <VisitPresence key="presence" visit={visit} />,
        ].filter(Boolean);
        return (
          <li key={visit.id}>
            <Link
              href={hrefOf(visit.id)}
              className="block px-3 py-3 text-sm transition-colors hover:bg-surface-2"
            >
              <span className="flex flex-wrap items-baseline justify-between gap-x-4">
                <span className="min-w-0 break-words font-medium text-accent-text">
                  {hideUser
                    ? formatDateTime(visit.startedAt, locale)
                    : labels.userName(visit.user, t("anonymous"))}
                </span>
                {!hideUser && (
                  <time dateTime={visit.startedAt} className="text-xs text-fg-subtle num">
                    {formatDateTime(visit.startedAt, locale)}
                  </time>
                )}
              </span>
              <span className="mt-0.5 block text-fg">
                {facts.map((fact, i) => (
                  <Fragment key={i}>
                    {i > 0 && " · "}
                    {fact}
                  </Fragment>
                ))}
              </span>
              <span className="mt-0.5 block text-xs text-fg-muted">
                {[
                  visit.referrerHost ? t("from", { host: visit.referrerHost }) : t("fromDirect"),
                  t("path", {
                    entry: labels.route(visit.entryRouteKey),
                    exit: labels.route(visit.exitRouteKey ?? visit.entryRouteKey),
                  }),
                  labels.country(visit.countryCode),
                  labels.device(visit.device),
                ].join(" · ")}
              </span>
            </Link>
          </li>
        );
      })}
    </ul>
  );
}
