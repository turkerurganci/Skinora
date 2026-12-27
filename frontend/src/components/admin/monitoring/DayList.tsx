"use client";

import type { ReactNode } from "react";
import { useLocale } from "next-intl";
import { formatDateTime } from "@/lib/utils/format";
import { toLocalDay } from "@/lib/monitoring/period";
import { cn } from "@/lib/utils/cn";

export interface DayListRow {
  key: string;
  at: string;
  icon: ReactNode;
  content: ReactNode;
  /** Draws attention to the row (an error in a visit). */
  highlighted?: boolean;
}

/** Rows with a clock time, under a heading for each day. */
export function DayList({ rows, label }: { rows: readonly DayListRow[]; label: string }) {
  const locale = useLocale();
  const day = new Intl.DateTimeFormat(locale, {
    weekday: "long",
    day: "numeric",
    month: "long",
    year: "numeric",
  });
  const time = new Intl.DateTimeFormat(locale, { timeStyle: "medium" });

  const days: { key: string; at: string; rows: DayListRow[] }[] = [];
  for (const row of rows) {
    const key = toLocalDay(new Date(row.at));
    const current = days[days.length - 1];
    if (current?.key === key) current.rows.push(row);
    else days.push({ key, at: row.at, rows: [row] });
  }

  return (
    <div className="space-y-5" aria-label={label} role="group">
      {days.map((group) => (
        <section key={group.key}>
          <h3 className="mb-2 text-xs font-semibold text-fg-subtle">
            {day.format(new Date(group.at))}
          </h3>
          <ul className="divide-y divide-line overflow-hidden rounded-[var(--radius-control)] border border-line">
            {group.rows.map((row) => (
              <li
                key={row.key}
                className={cn(
                  "flex items-start gap-3 px-3 py-2.5",
                  row.highlighted && "bg-danger-soft",
                )}
              >
                <time
                  dateTime={row.at}
                  title={formatDateTime(row.at, locale)}
                  className="w-[4.5rem] shrink-0 pt-px text-xs leading-5 text-fg-muted num"
                >
                  {time.format(new Date(row.at))}
                </time>
                <span className="mt-0.5 shrink-0">{row.icon}</span>
                <div className="min-w-0 flex-1">{row.content}</div>
              </li>
            ))}
          </ul>
        </section>
      ))}
    </div>
  );
}
