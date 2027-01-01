"use client";

import Link from "next/link";
import { useLocale, useTranslations } from "next-intl";
import { UserX } from "lucide-react";
import { SUPPORT_HREF } from "@/lib/legal/operator";
import { InfoScreen } from "./InfoScreen";

/** S03d. `/auth/suspended`'da ve T210'dan beri kısıtlı oturumun S27 ile S28'inde. */
export function SuspendedScreen() {
  const t = useTranslations("auth.suspended");
  const locale = useLocale();

  return (
    <InfoScreen
      tone="warning"
      icon={<UserX />}
      title={t("title")}
      description={t("description")}
      actions={
        <>
          <Link
            href={`/${locale}/dashboard`}
            className="inline-flex flex-1 items-center justify-center rounded-[var(--radius-control)] bg-accent px-4 h-10 text-sm font-medium text-accent-fg transition-colors hover:bg-accent-hover disabled:cursor-not-allowed disabled:opacity-45"
          >
            {t("goToDashboard")}
          </Link>
          <a
            href={SUPPORT_HREF}
            className="inline-flex flex-1 items-center justify-center rounded-[var(--radius-control)] border border-line bg-surface-2 px-4 h-10 text-sm font-medium text-fg transition-colors hover:border-line-strong hover:bg-raised disabled:cursor-not-allowed disabled:opacity-45"
          >
            {t("support")}
          </a>
        </>
      }
    >
      <p className="rounded-[var(--radius-control)] bg-warning-soft p-3 text-xs text-warning-text">
        {t("activeTransactionsNote")}
      </p>
    </InfoScreen>
  );
}
