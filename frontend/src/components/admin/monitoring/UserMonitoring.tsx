"use client";

import { useState, type ReactNode } from "react";
import Link from "next/link";
import { useLocale, useTranslations } from "next-intl";
import { useCanOpen, useMonitoringLogins, useVisitSessions } from "@/lib/hooks/useMonitoring";
import { lastDays } from "@/lib/monitoring/period";
import { LoginTable } from "./LoginsTab";
import { QueryBlock } from "./primitives";
import { monitoringHref } from "./useMonitoringUrl";
import { VisitSessionList } from "./VisitSessionList";

const LOGIN_ROWS = 20;
const VISIT_ROWS = 10;
const LINK = "text-sm font-medium text-accent-text hover:underline";

/** Sign-ins are kept a year and visits 180 days; this covers both. */
const EVERYTHING_DAYS = 365;

function Section({
  title,
  action,
  children,
}: {
  title: string;
  action: ReactNode;
  children: ReactNode;
}) {
  return (
    <section className="surface-card p-5" aria-label={title}>
      <div className="mb-3 flex flex-wrap items-center justify-between gap-2">
        <h2 className="text-sm font-semibold text-fg">{title}</h2>
        {action}
      </div>
      {children}
    </section>
  );
}

/**
 * T172s — S20 additions: sign-in history, visits and a link to everything this
 * user did. Rendered only for admins who may open the monitoring page; the
 * requests are not even sent for the others.
 */
export function UserMonitoring({ steamId }: { steamId: string }) {
  const t = useTranslations("adminMonitoring.userDetail");
  const locale = useLocale();
  const allowed = useCanOpen()("/admin/monitoring");
  const [period] = useState(() => lastDays(EVERYTHING_DAYS));
  const logins = useMonitoringLogins(period, { search: steamId }, 1, LOGIN_ROWS, {
    enabled: allowed,
  });
  const visits = useVisitSessions(period, { steamId }, 1, VISIT_ROWS, { enabled: allowed });
  if (!allowed) return null;

  return (
    <>
      <Section
        title={t("logins")}
        action={
          <Link
            href={monitoringHref(locale, "logins", period, { search: steamId })}
            className={LINK}
          >
            {t("all")}
          </Link>
        }
      >
        <QueryBlock query={logins} skeleton="h-10">
          {(data) => <LoginTable rows={data.items} hideUser />}
        </QueryBlock>
      </Section>
      <Section
        title={t("visits")}
        action={
          <Link href={monitoringHref(locale, "visits", period, { steamId })} className={LINK}>
            {t("all")}
          </Link>
        }
      >
        <QueryBlock query={visits} skeleton="h-10">
          {(data) => (
            <VisitSessionList
              rows={data.items}
              hideUser
              hrefOf={(visit) => monitoringHref(locale, "visits", period, { steamId, visit })}
            />
          )}
        </QueryBlock>
      </Section>
      <p>
        <Link href={monitoringHref(locale, "activity", period, { steamId })} className={LINK}>
          {t("activity")}
        </Link>
      </p>
    </>
  );
}

/** S16 — link to the visits in which this transaction was opened. */
export function TransactionVisitsLink({ transactionId }: { transactionId: string }) {
  const t = useTranslations("adminMonitoring.transactionDetail");
  const locale = useLocale();
  const allowed = useCanOpen()("/admin/monitoring");
  if (!allowed) return null;
  return (
    <Link
      href={monitoringHref(locale, "visits", lastDays(EVERYTHING_DAYS), { transactionId })}
      className={LINK}
    >
      {t("visits")}
    </Link>
  );
}
