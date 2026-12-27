"use client";

import { useState } from "react";
import { useTranslations } from "next-intl";
import { Button } from "@/components/ui/Button";
import {
  PERIOD_PRESETS,
  lastDays,
  validateCustomRange,
  type PeriodSelection,
} from "@/lib/monitoring/period";
import { cn } from "@/lib/utils/cn";

/** Last 24 hours · 7 · 30 · 90 days · custom range. */
export function PeriodBar({
  period,
  onChange,
}: {
  period: PeriodSelection;
  onChange: (next: PeriodSelection) => void;
}) {
  const t = useTranslations("adminMonitoring.period");
  const [editing, setEditing] = useState(period.preset === "custom");
  const [draft, setDraft] = useState(() => {
    const start = period.preset === "custom" ? period : lastDays(7);
    return { from: start.from ?? "", to: start.to ?? "" };
  });
  const [submitted, setSubmitted] = useState(false);
  const error = validateCustomRange(draft.from, draft.to);

  return (
    <div className="min-w-0">
      <div role="group" aria-label={t("label")} className="flex flex-wrap gap-1.5">
        {PERIOD_PRESETS.map((preset) => {
          const selected = editing ? preset === "custom" : preset === period.preset;
          return (
            <button
              key={preset}
              type="button"
              aria-pressed={selected}
              onClick={() => {
                setSubmitted(false);
                setEditing(preset === "custom");
                if (preset !== "custom") onChange({ preset });
              }}
              className={cn(
                "h-9 rounded-full border px-3 text-[13px] font-medium transition-colors",
                selected
                  ? "border-accent bg-accent-soft text-accent-text"
                  : "border-line-strong text-fg-muted hover:border-accent hover:text-fg",
              )}
            >
              {t(`presets.${preset}`)}
            </button>
          );
        })}
      </div>
      {editing && (
        <form
          className="mt-3 flex flex-wrap items-end gap-3"
          onSubmit={(event) => {
            event.preventDefault();
            setSubmitted(true);
            if (!error) onChange({ preset: "custom", ...draft });
          }}
        >
          {(["from", "to"] as const).map((side) => (
            <label key={side} className="flex flex-col gap-1 text-xs text-fg-muted">
              {t(side)}
              <input
                type="date"
                value={draft[side]}
                aria-invalid={submitted && error !== null}
                onChange={(e) => setDraft((d) => ({ ...d, [side]: e.target.value }))}
                className="h-9 min-w-0 rounded-[var(--radius-control)] border border-line-strong bg-surface px-2 text-sm text-fg"
              />
            </label>
          ))}
          <Button type="submit" size="sm" variant="outline">
            {t("apply")}
          </Button>
          {submitted && error && (
            <p role="alert" className="w-full text-sm text-danger-text">
              {t(`errors.${error}`)}
            </p>
          )}
        </form>
      )}
    </div>
  );
}
