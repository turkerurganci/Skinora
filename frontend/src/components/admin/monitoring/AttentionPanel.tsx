"use client";

import Link from "next/link";
import { useLocale, useTranslations } from "next-intl";
import { CircleAlert, CircleCheck, TriangleAlert } from "lucide-react";
import type { AttentionItem, AttentionList } from "@/lib/api/monitoring";
import { ATTENTION_TARGETS, type AttentionKey } from "@/lib/monitoring/catalog";
import { useCanOpen } from "@/lib/hooks/useMonitoring";
import { useNow } from "@/lib/hooks/useNow";
import { tDynamic } from "@/lib/i18n/dynamicKey";
import { formatDateTime } from "@/lib/utils/format";
import { cn } from "@/lib/utils/cn";
import { useMonitoringLabels } from "./labels";
import { MaybeLink, Panel } from "./primitives";
import { useMonitoringUrl } from "./useMonitoringUrl";

function AttentionRow({ item, now }: { item: AttentionItem; now: number }) {
  const t = useTranslations("adminMonitoring.attention");
  const locale = useLocale();
  const labels = useMonitoringLabels();
  const canOpen = useCanOpen();
  const { tabHref } = useMonitoringUrl();
  const critical = item.severity === "CRITICAL";
  const Icon = critical ? CircleAlert : TriangleAlert;
  const tone = critical ? "text-danger-text" : "text-warning-text";
  const target = ATTENTION_TARGETS[item.key as AttentionKey];
  const text = (part: "title" | "action", fallback: string) =>
    tDynamic(t, `items.${item.key}.${part}`, fallback, { count: item.count });

  let href: string | null = null;
  if (target && "tab" in target) {
    href = tabHref(target.tab, Object.fromEntries(new URLSearchParams(target.query)));
  } else if (target && canOpen(target.route)) {
    href = `/${locale}${target.route}${target.query ? `?${target.query}` : ""}`;
  }
  const samples = item.samples
    .map((sample) => ({ ...sample, text: labels.sample(sample.label) }))
    .filter((sample) => sample.text || sample.transactionId);

  return (
    <li
      className={cn(
        "rounded-[var(--radius-control)] border-l-4 bg-surface-2 p-4",
        critical ? "border-l-danger" : "border-l-warning",
      )}
    >
      <div className="flex items-start gap-3">
        <Icon className={cn("mt-0.5 h-5 w-5 shrink-0", tone)} aria-hidden="true" />
        <div className="min-w-0 flex-1">
          <p className="font-medium text-fg">
            <span className={cn("mr-1.5", tone)}>{critical ? t("critical") : t("warning")}</span>
            {text("title", t("other", { count: item.count }))}
          </p>
          <p className="mt-1 text-sm text-fg-muted">{text("action", t("otherAction"))}</p>
          {item.oldestAt && (
            <p
              className="mt-1 text-xs text-fg-subtle"
              title={formatDateTime(item.oldestAt, locale)}
            >
              {t("oldest", { time: labels.relative(item.oldestAt, now) })}
            </p>
          )}
          {samples.length > 0 && (
            <ul className="mt-2 flex flex-wrap gap-x-4 gap-y-1 text-xs text-fg-muted">
              {samples.map((sample, i) => (
                <li key={i} className="min-w-0 break-words">
                  {sample.transactionId ? (
                    <MaybeLink
                      href={`/${locale}/admin/transactions/${sample.transactionId}`}
                      allowed={canOpen("/admin/transactions")}
                    >
                      {sample.text || `#${sample.transactionId.slice(0, 8)}`}
                    </MaybeLink>
                  ) : (
                    sample.text
                  )}
                </li>
              ))}
            </ul>
          )}
          {href && (
            <Link
              href={href}
              className="mt-2 inline-block text-sm font-medium text-accent-text hover:underline"
            >
              {t("open")}
            </Link>
          )}
        </div>
      </div>
    </li>
  );
}

/** "What needs you right now" — the first answer of the page. */
export function AttentionPanel({ data }: { data: AttentionList }) {
  const t = useTranslations("adminMonitoring.attention");
  const now = useNow(30_000);
  return (
    <Panel title={t("title")} help="attention" description={t("description")}>
      {data.items.length === 0 ? (
        <p className="flex items-center gap-3 rounded-[var(--radius-control)] bg-success-soft px-4 py-3 font-medium text-success-text">
          <CircleCheck className="h-5 w-5 shrink-0" aria-hidden="true" />
          {t("allGood")}
        </p>
      ) : (
        <ul className="space-y-3">
          {data.items.map((item) => (
            <AttentionRow key={item.key} item={item} now={now} />
          ))}
        </ul>
      )}
    </Panel>
  );
}
