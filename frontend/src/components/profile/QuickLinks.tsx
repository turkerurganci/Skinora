"use client";

import Link from "next/link";
import type { ReactNode } from "react";
import { useLocale, useTranslations } from "next-intl";
import { ChevronRight, LifeBuoy, ListChecks, Settings } from "lucide-react";

/**
 * 04 §7.4 hızlı linkler (T172i): ikonlu, tam satır dokunma hedefli kutular —
 * ayarlar, işlemler, destek.
 */
export function QuickLinks() {
  const t = useTranslations("profile.quickLinks");
  const locale = useLocale();
  const href = (path: string) => `/${locale}${path}`;

  return (
    <nav aria-label={t("title")} className="grid gap-3 sm:grid-cols-3">
      <QuickLink
        href={href("/settings")}
        icon={<Settings className="h-4 w-4" />}
        label={t("settings")}
        hint={t("settingsHint")}
      />
      <QuickLink
        href={href("/dashboard")}
        icon={<ListChecks className="h-4 w-4" />}
        label={t("transactions")}
        hint={t("transactionsHint")}
      />
      <QuickLink
        href={href("/support")}
        icon={<LifeBuoy className="h-4 w-4" />}
        label={t("support")}
        hint={t("supportHint")}
      />
    </nav>
  );
}

function QuickLink({
  href,
  icon,
  label,
  hint,
}: {
  href: string;
  icon: ReactNode;
  label: string;
  hint: string;
}) {
  return (
    <Link
      href={href}
      className="surface-card group flex items-center gap-3 p-4 transition-colors hover:border-line-strong hover:bg-raised"
    >
      <span
        aria-hidden="true"
        className="flex h-9 w-9 flex-none items-center justify-center rounded-[var(--radius-control)] bg-accent-soft text-accent-text"
      >
        {icon}
      </span>
      <span className="min-w-0 flex-1">
        <span className="block text-sm font-semibold text-fg">{label}</span>
        <span className="block truncate text-xs text-fg-subtle">{hint}</span>
      </span>
      <ChevronRight
        aria-hidden="true"
        className="h-4 w-4 flex-none text-fg-subtle transition-transform group-hover:translate-x-0.5"
      />
    </Link>
  );
}
