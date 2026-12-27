"use client";

import type { ReactNode } from "react";
import Link from "next/link";
import { useLocale, useTranslations } from "next-intl";
import {
  ArrowLeft,
  CircleAlert,
  DoorOpen,
  EyeOff,
  FileText,
  LogOut,
  MousePointerClick,
  Undo2,
} from "lucide-react";
import { EmptyState, errorKindOf } from "@/components/common";
import type { VisitSessionDetail, VisitTimelineEntry } from "@/lib/api/monitoring";
import { useCanOpen, useVisitSession, type RefreshInterval } from "@/lib/hooks/useMonitoring";
import { cn } from "@/lib/utils/cn";
import { formatDateTime } from "@/lib/utils/format";
import { ActivitySentence, SeverityIcon } from "./ActivitySentence";
import { DayList, type DayListRow } from "./DayList";
import { useMonitoringLabels } from "./labels";
import { Freshness, MaybeLink, NoData, Panel, QueryBlock } from "./primitives";
import { useMonitoringUrl } from "./useMonitoringUrl";
import { VisitDuration, VisitPresence } from "./VisitSessionList";

const ICON = "h-4 w-4";
const ICONS: Record<string, ReactNode> = {
  PAGE_VIEW: <FileText className={`${ICON} text-fg-subtle`} aria-hidden="true" />,
  ACTION: <MousePointerClick className={`${ICON} text-accent-text`} aria-hidden="true" />,
  ERROR: <CircleAlert className={`${ICON} text-danger-text`} aria-hidden="true" />,
  HIDDEN: <EyeOff className={`${ICON} text-fg-subtle`} aria-hidden="true" />,
  VISIBLE: <Undo2 className={`${ICON} text-fg-subtle`} aria-hidden="true" />,
  RETURNED: <Undo2 className={`${ICON} text-fg-subtle`} aria-hidden="true" />,
  LEFT: <LogOut className={`${ICON} text-fg-subtle`} aria-hidden="true" />,
};
const OTHER_ICON = <DoorOpen className={`${ICON} text-fg-subtle`} aria-hidden="true" />;

/** One step of the visit as a plain sentence. */
function Step({
  entry,
  arrival,
  cameBack,
}: {
  entry: VisitTimelineEntry;
  /** Set on the first page: where the visitor came from. */
  arrival: { host: string | null } | null;
  /** The site closed but the visit went on: a reload or a quick return. */
  cameBack: boolean;
}) {
  const t = useTranslations("adminMonitoring.timeline");
  const locale = useLocale();
  const labels = useMonitoringLabels();
  const canOpen = useCanOpen();
  const page = labels.route(entry.routeKey);

  let sentence: string;
  switch (entry.kind) {
    case "PAGE_VIEW":
      if (!arrival) sentence = t("PAGE_VIEW", { page });
      else if (arrival.host) sentence = t("arrivedFrom", { host: arrival.host, page });
      else sentence = t("arrived", { page });
      break;
    case "ACTION": {
      const detail = labels.actionDetail(entry.detail);
      sentence = detail
        ? t("actionWithDetail", { action: labels.action(entry.actionKey), detail })
        : labels.action(entry.actionKey);
      break;
    }
    case "ERROR":
      sentence = t("ERROR", { error: labels.error(entry.detail) });
      break;
    case "LEFT":
      if (entry.detail === "STEAM") sentence = t("leftToSteam");
      else if (cameBack) sentence = t("leftAndCameBack");
      else sentence = labels.endReason(entry.detail ?? "CLOSED");
      break;
    case "HIDDEN":
    case "VISIBLE":
    case "RETURNED":
      sentence = t(entry.kind as "HIDDEN" | "VISIBLE" | "RETURNED");
      break;
    default:
      sentence = t("other");
  }

  const extra: ReactNode[] = [];
  if (entry.transactionId) {
    extra.push(
      entry.transactionItemName ? (
        <MaybeLink
          key="tx"
          href={`/${locale}/admin/transactions/${entry.transactionId}`}
          allowed={canOpen("/admin/transactions")}
        >
          {entry.transactionItemName}
        </MaybeLink>
      ) : (
        <span key="tx">{t("unknownTransaction", { id: entry.transactionId.slice(0, 8) })}</span>
      ),
    );
  }
  if (entry.kind === "ACTION" || entry.kind === "ERROR") {
    extra.push(<span key="page">{t("onPage", { page })}</span>);
  }
  if (entry.kind === "ERROR" && entry.detail && !labels.isKnownError(entry.detail)) {
    extra.push(<span key="code">{t("errorCode", { code: entry.detail })}</span>);
  }
  if (entry.kind === "PAGE_VIEW" && entry.durationSeconds !== null) {
    extra.push(
      <span key="time">{t("stayed", { time: labels.seconds(entry.durationSeconds) })}</span>,
    );
  }

  return (
    <div className="min-w-0 text-sm">
      <p
        className={cn(
          entry.kind !== "PAGE_VIEW" && "first-letter:uppercase",
          entry.kind === "ERROR" ? "font-medium text-danger-text" : "text-fg",
        )}
      >
        {sentence}
      </p>
      {extra.length > 0 && (
        <p className="mt-0.5 flex flex-wrap gap-x-3 text-xs text-fg-muted">{extra}</p>
      )}
    </div>
  );
}

/** Timeline rows, plus the ending when the browser never reported one. */
export function timelineRows(visit: VisitSessionDetail): (DayListRow & { ending?: true })[] {
  const firstPage = visit.timeline.findIndex((entry) => entry.kind === "PAGE_VIEW");
  // System rows may follow the last step of the visitor by a moment.
  const lastStep = visit.timeline.filter((entry) => entry.source === "SITE").at(-1);
  const rows: (DayListRow & { ending?: true })[] = visit.timeline.map((entry, i) => ({
    key: `${i}-${entry.occurredAt}`,
    at: entry.occurredAt,
    icon: entry.activity ? (
      <SeverityIcon severity={entry.activity.severity} />
    ) : (
      (ICONS[entry.kind ?? ""] ?? OTHER_ICON)
    ),
    highlighted: entry.kind === "ERROR",
    content: entry.activity ? (
      <ActivitySentence item={entry.activity} />
    ) : (
      <Step
        entry={entry}
        arrival={i === firstPage ? { host: visit.referrerHost } : null}
        cameBack={entry.detail === "CLOSED" && entry !== lastStep}
      />
    ),
  }));
  if (visit.presence === "ENDED" && visit.endedAt && lastStep?.kind !== "LEFT") {
    rows.push({
      key: "ending",
      ending: true,
      at: visit.endedAt,
      icon: ICONS.LEFT,
      content: <Ending reason={visit.endReason} />,
    });
  }
  return rows;
}

function Ending({ reason }: { reason: string | null }) {
  const labels = useMonitoringLabels();
  return <p className="text-sm text-fg first-letter:uppercase">{labels.endReason(reason)}</p>;
}

function Fact({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="min-w-0">
      <dt className="text-xs text-fg-subtle">{label}</dt>
      <dd className="mt-0.5 break-words text-sm text-fg">{children}</dd>
    </div>
  );
}

function Facts({ visit }: { visit: VisitSessionDetail }) {
  const t = useTranslations("adminMonitoring.visits");
  const locale = useLocale();
  const labels = useMonitoringLabels();
  const canOpen = useCanOpen();
  const { tabHref } = useMonitoringUrl();
  const steamId = visit.user?.steamId;
  return (
    <>
      <h2 className="text-lg font-semibold text-fg">
        {steamId ? (
          <MaybeLink
            href={`/${locale}/admin/users/${encodeURIComponent(steamId)}`}
            allowed={canOpen("/admin/users")}
          >
            {labels.userName(visit.user, t("anonymous"))}
          </MaybeLink>
        ) : (
          t("anonymous")
        )}
        {visit.visitNumber !== null && (
          <span className="ml-2 text-sm font-normal text-fg-muted">
            {t("visitNumber", { number: visit.visitNumber })}
          </span>
        )}
      </h2>
      <dl className="mt-4 grid grid-cols-2 gap-4 sm:grid-cols-3 lg:grid-cols-4">
        <Fact label={t("facts.started")}>{formatDateTime(visit.startedAt, locale)}</Fact>
        <Fact label={t("facts.state")}>
          <VisitPresence visit={visit} />
        </Fact>
        <Fact label={t("facts.duration")}>
          <VisitDuration visit={visit} />
        </Fact>
        <Fact label={t("facts.counts")}>
          {[
            t("pages", { count: visit.pageViews }),
            t("actions", { count: visit.actions }),
            t("errors", { count: visit.errors }),
          ].join(" · ")}
        </Fact>
        <Fact label={t("facts.source")}>{visit.referrerHost ?? t("direct")}</Fact>
        <Fact label={t("facts.country")}>{labels.country(visit.countryCode)}</Fact>
        <Fact label={t("facts.device")}>
          {labels.device(visit.device)} ({labels.deviceType(visit.deviceType)})
        </Fact>
        <Fact label={t("facts.language")}>{labels.language(visit.locale ?? "")}</Fact>
      </dl>
      {steamId && (
        <Link
          href={tabHref("visits", { steamId })}
          className="mt-4 inline-block text-sm font-medium text-accent-text hover:underline"
        >
          {t("allOfUser")}
        </Link>
      )}
    </>
  );
}

/** One visit, step by step (`?tab=visits&visit=<id>`). */
export function VisitDetail({
  id,
  backHref,
  refetchInterval,
}: {
  id: string;
  backHref: string;
  refetchInterval: RefreshInterval;
}) {
  const t = useTranslations("adminMonitoring");
  const query = useVisitSession(id, refetchInterval);
  const missing = query.isError && !query.data && errorKindOf(query.error) === "notFound";
  return (
    <div className="space-y-4">
      <Link
        href={backHref}
        className="inline-flex items-center gap-1.5 text-sm font-medium text-accent-text hover:underline"
      >
        <ArrowLeft className="h-4 w-4" aria-hidden="true" />
        {t("visits.back")}
      </Link>
      {missing ? (
        <EmptyState title={t("visits.notFound")} description={t("visits.notFoundHint")} />
      ) : (
        <QueryBlock query={query}>
          {(visit) => (
            <>
              <Freshness query={query} />
              <div className="surface-card p-4 sm:p-5">
                <Facts visit={visit} />
              </div>
              <Panel title={t("panels.timeline")} help="timeline">
                {visit.timeline.length === 0 ? (
                  <NoData />
                ) : (
                  <DayList label={t("panels.timeline")} rows={timelineRows(visit)} />
                )}
              </Panel>
            </>
          )}
        </QueryBlock>
      )}
    </div>
  );
}
