"use client";

import type { ReactNode } from "react";
import Link from "next/link";
import { useLocale, useTranslations } from "next-intl";
import { RefreshCw, TriangleAlert } from "lucide-react";
import { ErrorState, Skeleton, errorKindOf } from "@/components/common";
import { Button } from "@/components/ui/Button";
import type { HelpKey } from "@/lib/monitoring/catalog";
import { cn } from "@/lib/utils/cn";
import { HelpTip } from "./HelpTip";

/** Titled block with its explanation. */
export function Panel({
  title,
  help,
  description,
  action,
  children,
  className,
}: {
  title: string;
  help: HelpKey;
  description?: ReactNode;
  action?: ReactNode;
  children: ReactNode;
  className?: string;
}) {
  return (
    <section className={cn("surface-card min-w-0 p-4 sm:p-5", className)} aria-label={title}>
      <div className="mb-4 flex flex-wrap items-start justify-between gap-x-4 gap-y-2">
        <div className="min-w-0">
          <h2 className="flex items-center gap-2 text-base font-semibold text-fg">
            {title}
            <HelpTip topic={help} label={title} />
          </h2>
          {description && <p className="mt-1 text-sm text-fg-muted">{description}</p>}
        </div>
        {action}
      </div>
      {children}
    </section>
  );
}

/** One number with its explanation. */
export function Stat({
  label,
  help,
  value,
  children,
}: {
  label: string;
  help: HelpKey;
  value: string;
  children?: ReactNode;
}) {
  return (
    <div className="surface-card min-w-0 p-4" data-testid={`stat-${help}`}>
      <div className="flex items-start justify-between gap-2">
        <span className="min-w-0 text-[13px] leading-5 text-fg-muted">{label}</span>
        <HelpTip topic={help} label={label} className="shrink-0" />
      </div>
      <p className="mt-1.5 break-words text-xl font-semibold tracking-[-0.01em] text-fg num">
        {value}
      </p>
      {children}
    </div>
  );
}

export function NoData({ children }: { children?: ReactNode }) {
  const t = useTranslations("adminMonitoring");
  return (
    <p className="rounded-[var(--radius-control)] bg-surface-2 px-4 py-6 text-center text-sm text-fg-subtle">
      {children ?? t("empty")}
    </p>
  );
}

export interface BarItem {
  key: string;
  label: ReactNode;
  value: number;
  /** A host name: shown as it is, without a capital first letter. */
  verbatim?: boolean;
  /** Text at the end of the row; defaults to the plain number. */
  text: string;
  hint?: ReactNode;
}

/** Horizontal bars; the value is written out, the bar only helps to compare. */
export function BarList({ items, label }: { items: readonly BarItem[]; label: string }) {
  if (items.length === 0) return <NoData />;
  const max = Math.max(...items.map((item) => item.value), 1);
  return (
    <ul aria-label={label} className="space-y-3">
      {items.map((item) => (
        <li key={item.key}>
          <div className="flex items-baseline justify-between gap-3 text-sm">
            <span
              className={cn(
                "min-w-0 break-words text-fg",
                !item.verbatim && "first-letter:uppercase",
              )}
            >
              {item.label}
            </span>
            <span className="shrink-0 font-medium text-fg num">{item.text}</span>
          </div>
          <div className="mt-1.5 h-2 rounded-full bg-surface-2" aria-hidden="true">
            {item.value > 0 && (
              <div
                className="h-2 min-w-1 rounded-r-[4px] bg-chart-1"
                style={{ width: `${(item.value / max) * 100}%` }}
              />
            )}
          </div>
          {item.hint && <p className="mt-1 text-xs text-fg-subtle">{item.hint}</p>}
        </li>
      ))}
    </ul>
  );
}

interface QueryLike {
  isPending: boolean;
  isError: boolean;
  isFetching: boolean;
  isPlaceholderData?: boolean;
  dataUpdatedAt: number;
  error: unknown;
  refetch: () => unknown;
}

/** "Last update 14:02:31", refresh now, and the warning when a refresh failed. */
export function Freshness({ query }: { query: QueryLike }) {
  const t = useTranslations("adminMonitoring.refresh");
  const locale = useLocale();
  if (!query.dataUpdatedAt) return null;
  const time = new Intl.DateTimeFormat(locale, { timeStyle: "medium" }).format(query.dataUpdatedAt);
  return (
    <div className="flex flex-wrap items-center justify-between gap-2 text-xs text-fg-subtle">
      <span data-testid="last-updated" className="num">
        {t("updated", { time })}
      </span>
      <Button
        variant="ghost"
        size="sm"
        disabled={query.isFetching}
        onClick={() => void query.refetch()}
      >
        <RefreshCw
          className={cn("h-3.5 w-3.5", query.isFetching && "animate-spin")}
          aria-hidden="true"
        />
        {t("now")}
      </Button>
      {query.isError && (
        <p
          role="alert"
          className="flex w-full items-start gap-2 rounded-[var(--radius-control)] bg-warning-soft px-3 py-2 text-sm text-warning-text"
        >
          <TriangleAlert className="mt-0.5 h-4 w-4 shrink-0" aria-hidden="true" />
          {t("failed", { time })}
        </p>
      )}
    </div>
  );
}

/**
 * Loading / failed / ready. Data that is already on the screen stays there when
 * a refresh fails; {@link Freshness} says so.
 */
export function QueryBlock<T>({
  query,
  skeleton = "h-40",
  children,
}: {
  query: QueryLike & { data: T | undefined };
  skeleton?: string;
  children: (data: T) => ReactNode;
}) {
  const t = useTranslations("adminMonitoring");
  if (query.data !== undefined) {
    return (
      <div
        className={cn("min-w-0 space-y-4", query.isPlaceholderData && "opacity-60")}
        aria-busy={query.isPlaceholderData || undefined}
      >
        {children(query.data)}
      </div>
    );
  }
  if (query.isError) {
    const kind = errorKindOf(query.error);
    return (
      <ErrorState
        error={query.error}
        message={kind === "forbidden" ? t("forbidden") : t("loadError")}
        onRetry={kind === "forbidden" ? undefined : () => void query.refetch()}
        hideNavigation
      />
    );
  }
  return (
    <div className="space-y-3" data-testid="monitoring-loading" aria-busy="true">
      {[0, 1, 2].map((i) => (
        <Skeleton key={i} className={skeleton} />
      ))}
    </div>
  );
}

/** A link when this admin may open the target, plain text otherwise. */
export function MaybeLink({
  href,
  allowed,
  children,
}: {
  href: string;
  allowed: boolean;
  children: ReactNode;
}) {
  if (!allowed) return <span className="font-medium text-fg">{children}</span>;
  return (
    <Link href={href} className="font-medium text-accent-text hover:underline">
      {children}
    </Link>
  );
}
