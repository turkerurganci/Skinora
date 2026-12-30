"use client";

import { useLocale, useTranslations } from "next-intl";
import { Globe2 } from "lucide-react";
import { SUPPORT_HREF } from "@/lib/legal/operator";
import { InfoScreen } from "./InfoScreen";

/** S03a — `/auth/geo-block` sayfası ve yasaklı ülkede pazar yeri sayfaları (T208). */
export function GeoBlockScreen() {
  const t = useTranslations("auth.geoBlock");
  const locale = useLocale();

  return (
    <InfoScreen
      tone="danger"
      icon={<Globe2 />}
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
      <p data-locale={locale}>{t("info")}</p>
    </InfoScreen>
  );
}
