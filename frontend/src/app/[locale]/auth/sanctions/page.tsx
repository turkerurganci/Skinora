"use client";

import { useTranslations } from "next-intl";
import { InfoScreen } from "@/components/auth";
import { Ban } from "lucide-react";
import { SUPPORT_HREF } from "@/lib/legal/operator";

export default function SanctionsPage() {
  const t = useTranslations("auth.sanctions");

  return (
    <InfoScreen
      tone="danger"
      icon={<Ban />}
      title={t("title")}
      description={t("description")}
      actions={
        <a
          href={SUPPORT_HREF}
          className="inline-flex flex-1 items-center justify-center rounded-[var(--radius-control)] border border-line bg-surface-2 px-4 h-10 text-sm font-medium text-fg transition-colors hover:border-line-strong hover:bg-raised disabled:cursor-not-allowed disabled:opacity-45"
        >
          {t("support")}
        </a>
      }
    >
      <p>{t("info")}</p>
    </InfoScreen>
  );
}
