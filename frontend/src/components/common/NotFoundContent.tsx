"use client";

import Link from "next/link";
import { useLocale, useTranslations } from "next-intl";
import { Compass } from "lucide-react";
import { useAuthStore } from "@/lib/stores/auth-store";
import { buttonClasses } from "@/components/ui/Button";

/** T172i — 404: marka düzeninde, kullanıcının dilinde, iki çıkışlı. */
export function NotFoundContent() {
  const t = useTranslations("notFoundPage");
  const locale = useLocale();
  const isAuthenticated = useAuthStore((s) => s.isAuthenticated);
  return (
    <section className="relative overflow-hidden">
      <div aria-hidden="true" className="hero-glow pointer-events-none absolute inset-0" />
      <div className="relative mx-auto flex max-w-xl flex-col items-center px-4 py-24 text-center sm:py-32">
        <span className="inline-flex h-14 w-14 items-center justify-center rounded-2xl bg-accent-soft text-accent-text">
          <Compass className="h-7 w-7" aria-hidden="true" />
        </span>
        <p className="num mt-6 text-sm font-semibold tracking-[0.2em] text-accent-text">404</p>
        <h1 className="mt-2 text-3xl font-semibold tracking-[-0.02em] text-fg sm:text-4xl">
          {t("title")}
        </h1>
        <p className="mt-3 text-base text-fg-muted">{t("message")}</p>
        <div className="mt-8 flex flex-wrap justify-center gap-3">
          <Link
            href={isAuthenticated ? `/${locale}/dashboard` : `/${locale}`}
            className={buttonClasses({ size: "lg" })}
          >
            {isAuthenticated ? t("toDashboard") : t("toHome")}
          </Link>
          <Link
            href={`/${locale}/support`}
            className={buttonClasses({ variant: "secondary", size: "lg" })}
          >
            {t("toSupport")}
          </Link>
        </div>
      </div>
    </section>
  );
}
