"use client";

import { useTranslations } from "next-intl";
import { cn } from "@/lib/utils/cn";
import type { TransactionListTab } from "@/lib/api/transactions";

const TABS: TransactionListTab[] = ["active", "completed", "cancelled"];

export interface TransactionTabsProps {
  active: TransactionListTab;
  onChange: (tab: TransactionListTab) => void;
  className?: string;
}

export function TransactionTabs({ active, onChange, className }: TransactionTabsProps) {
  const t = useTranslations("dashboard.tabs");

  return (
    <div
      role="tablist"
      aria-label={t("ariaLabel")}
      className={cn("inline-flex gap-1 rounded-xl border border-line bg-surface-2 p-1", className)}
    >
      {TABS.map((tab) => {
        const isActive = tab === active;
        return (
          <button
            key={tab}
            type="button"
            role="tab"
            aria-selected={isActive}
            aria-controls="transaction-list-panel"
            onClick={() => onChange(tab)}
            className={cn(
              "h-9 rounded-[var(--radius-card)] px-4 text-sm font-medium transition-colors",
              isActive ? "bg-surface text-fg shadow-card" : "text-fg-muted hover:text-fg",
            )}
          >
            {t(tab)}
          </button>
        );
      })}
    </div>
  );
}
