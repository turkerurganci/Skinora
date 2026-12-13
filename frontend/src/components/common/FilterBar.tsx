"use client";

import { ReactNode, useState } from "react";
import { useTranslations } from "next-intl";
import { cn } from "@/lib/utils/cn";

export type FilterValue = string | number | null;

export interface FilterFieldOption {
  value: string;
  label: string;
}

export interface FilterField {
  key: string;
  label: string;
  kind: "select" | "text" | "date";
  options?: FilterFieldOption[];
  placeholder?: string;
  /** Wider minimum width for long option labels (e.g. a 4-language select). */
  wide?: boolean;
}

export interface ActiveFilter {
  key: string;
  label: string;
  value: string;
}

export interface FilterBarProps {
  fields: FilterField[];
  initialValues?: Record<string, string>;
  onApply: (values: Record<string, string>) => void;
  onClear?: () => void;
  className?: string;
  extra?: ReactNode;
}

export function FilterBar({
  fields,
  initialValues = {},
  onApply,
  onClear,
  className,
  extra,
}: FilterBarProps) {
  const t = useTranslations("filterBar");
  const [values, setValues] = useState<Record<string, string>>(initialValues);
  const [applied, setApplied] = useState<Record<string, string>>(initialValues);

  function handleApply() {
    onApply(values);
    setApplied(values);
  }

  function handleClear() {
    setValues({});
    setApplied({});
    onClear?.();
  }

  function handleRemoveChip(key: string) {
    const next = { ...values };
    delete next[key];
    setValues(next);
    setApplied(next);
    onApply(next);
  }

  const activeChips = Object.entries(applied)
    .filter(([, v]) => v && v.length > 0)
    .map(([key, value]) => {
      const field = fields.find((f) => f.key === key);
      const label = field?.options?.find((o) => o.value === value)?.label ?? value;
      return { key, fieldLabel: field?.label ?? key, value: label };
    });

  return (
    <div className={cn("flex flex-col gap-3 surface-card p-5 sm:p-6", className)}>
      <div className="flex flex-wrap items-end gap-3">
        {fields.map((field) => (
          <label
            key={field.key}
            className={cn(
              "flex flex-1 flex-col gap-1 text-xs",
              field.wide ? "min-w-[17rem]" : "min-w-[150px]",
            )}
          >
            <span className="font-medium text-fg">{field.label}</span>
            {field.kind === "select" ? (
              <select
                value={values[field.key] ?? ""}
                onChange={(e) => setValues((v) => ({ ...v, [field.key]: e.target.value }))}
                className="rounded-[var(--radius-control)] border border-line-strong bg-surface px-2 py-1.5 text-sm focus:outline-none focus:ring-2 focus:ring-accent/25"
              >
                <option value="">{field.placeholder ?? t("any")}</option>
                {field.options?.map((opt) => (
                  <option key={opt.value} value={opt.value}>
                    {opt.label}
                  </option>
                ))}
              </select>
            ) : (
              <input
                type={field.kind === "date" ? "date" : "text"}
                value={values[field.key] ?? ""}
                placeholder={field.placeholder}
                onChange={(e) => setValues((v) => ({ ...v, [field.key]: e.target.value }))}
                className="rounded-[var(--radius-control)] border border-line-strong bg-surface px-2 py-1.5 text-sm focus:outline-none focus:ring-2 focus:ring-accent/25"
              />
            )}
          </label>
        ))}
        <div className="flex items-end gap-2">
          <button
            type="button"
            onClick={handleApply}
            className="rounded-[var(--radius-control)] bg-accent px-4 h-10 text-sm font-medium text-accent-fg transition-colors hover:bg-accent-hover disabled:cursor-not-allowed disabled:opacity-45"
          >
            {t("apply")}
          </button>
          <button
            type="button"
            onClick={handleClear}
            className="rounded-[var(--radius-control)] px-3 py-2 text-sm text-fg-muted hover:text-fg underline"
          >
            {t("clear")}
          </button>
        </div>
        {extra}
      </div>
      {activeChips.length > 0 && (
        <div className="flex flex-wrap gap-2">
          {activeChips.map((chip) => (
            <span
              key={chip.key}
              className="inline-flex items-center gap-1 rounded-full bg-accent-soft px-2.5 py-0.5 text-xs text-accent-text"
            >
              <span className="font-medium">{chip.fieldLabel}:</span>
              <span>{chip.value}</span>
              <button
                type="button"
                onClick={() => handleRemoveChip(chip.key)}
                className="ml-1 text-accent-text hover:text-accent-text"
                aria-label={t("removeFilter", { label: chip.fieldLabel })}
              >
                ×
              </button>
            </span>
          ))}
        </div>
      )}
    </div>
  );
}
