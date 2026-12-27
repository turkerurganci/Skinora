"use client";

import Link from "next/link";
import { useLocale, useTranslations } from "next-intl";
import { Hash, LayoutDashboard, Mail, ShieldAlert } from "lucide-react";
import { buttonClasses } from "@/components/ui/Button";
import { useAuthStore } from "@/lib/stores/auth-store";
import { SUPPORT_EMAIL, SUPPORT_HREF } from "@/lib/legal/operator";

/**
 * T172i — destek sayfasının üstündeki iletişim kartı (tur Orta 27: sayfa
 * yalnız e-posta duvarıydı). Form yok (arka uçta destek kaydı yok); bunun
 * yerine tek tıkla e-posta, işleme ait sorunda neyin yazılacağı ve işlem
 * ekranındaki itiraz yolunun hatırlatılması.
 */
export function SupportContactCard() {
  const t = useTranslations("supportCard");
  const locale = useLocale();
  const isAuthenticated = useAuthStore((s) => s.isAuthenticated);
  return (
    <div className="grid gap-4 md:grid-cols-3">
      <div className="surface-card p-5 md:col-span-2 sm:p-6">
        <span className="inline-flex h-10 w-10 items-center justify-center rounded-xl bg-accent-soft text-accent-text">
          <Mail className="h-5 w-5" aria-hidden="true" />
        </span>
        <h2 className="mt-4 text-lg font-semibold text-fg">{t("title")}</h2>
        <p className="mt-1.5 text-sm leading-relaxed text-fg-muted">{t("body")}</p>
        <ul className="mt-4 space-y-2 text-sm text-fg-muted">
          <li className="flex items-start gap-2">
            <Hash className="mt-0.5 h-4 w-4 shrink-0 text-accent-text" aria-hidden="true" />
            {t("includeId")}
          </li>
          <li className="flex items-start gap-2">
            <ShieldAlert className="mt-0.5 h-4 w-4 shrink-0 text-warning-text" aria-hidden="true" />
            {t("neverShare")}
          </li>
        </ul>
        <div className="mt-6 flex flex-wrap gap-3">
          <a href={SUPPORT_HREF} data-track="SUPPORT_CONTACT" className={buttonClasses()}>
            <Mail className="h-4 w-4" aria-hidden="true" />
            {SUPPORT_EMAIL}
          </a>
        </div>
      </div>
      <div className="surface-card flex flex-col p-5 sm:p-6">
        <span className="inline-flex h-10 w-10 items-center justify-center rounded-xl bg-surface-2 text-fg-muted">
          <LayoutDashboard className="h-5 w-5" aria-hidden="true" />
        </span>
        <h2 className="mt-4 text-base font-semibold text-fg">{t("disputeTitle")}</h2>
        <p className="mt-1.5 flex-1 text-sm leading-relaxed text-fg-muted">{t("disputeBody")}</p>
        <Link
          href={isAuthenticated ? `/${locale}/dashboard` : `/${locale}/auth/login`}
          className={buttonClasses({ variant: "secondary", className: "mt-5" })}
        >
          {isAuthenticated ? t("toDashboard") : t("signIn")}
        </Link>
      </div>
    </div>
  );
}
