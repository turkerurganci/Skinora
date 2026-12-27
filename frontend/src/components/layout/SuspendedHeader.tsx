"use client";

import Link from "next/link";
import { useLocale, useTranslations } from "next-intl";
import { signOut } from "@/lib/auth/signOut";
import { LanguageSelector } from "@/components/common";
import { SUPPORT_HREF } from "@/lib/legal/operator";
import { cn } from "@/lib/utils/cn";

export interface SuspendedHeaderProps {
  className?: string;
  supportUrl?: string;
}

export function SuspendedHeader({
  className,
  // Align with the S03d / sanctions / geo-block info screens (env-or-mailto)
  // instead of the previous "/support" default, which had no matching route (404).
  supportUrl = SUPPORT_HREF,
}: SuspendedHeaderProps) {
  const t = useTranslations("nav");
  const locale = useLocale();
  // F7a — mağazadaki logout yalnız yerel token'ı siler; signOut A8'i de
  // çağırıp refresh token'ı sunucuda iptal eder.

  const href = (path: string) => `/${locale}${path}`;
  const isExternalSupport = supportUrl.startsWith("http") || supportUrl.startsWith("mailto:");

  return (
    <header
      className={cn(
        "flex items-center justify-between border-b border-warning/30 bg-warning-soft px-4 py-3",
        className,
      )}
      data-suspended="true"
    >
      <Link
        href={href("/dashboard")}
        className="text-lg font-semibold text-fg"
        aria-label="Skinora"
      >
        Skinora
      </Link>

      <nav className="flex items-center gap-3" aria-label={t("suspendedNav")}>
        <LanguageSelector />

        <Link
          href={isExternalSupport ? supportUrl : href(supportUrl)}
          className="inline-flex items-center rounded-[var(--radius-control)] px-2 py-1 text-sm text-fg hover:bg-warning-soft"
          aria-label={t("support")}
        >
          {t("support")}
        </Link>

        <button
          type="button"
          data-track="SIGN_OUT"
          onClick={() => void signOut()}
          className="inline-flex items-center rounded-[var(--radius-control)] border border-line-strong bg-surface px-2 py-1 text-sm text-fg hover:bg-surface-2"
          aria-label={t("signOut")}
        >
          {t("signOut")}
        </button>
      </nav>
    </header>
  );
}
