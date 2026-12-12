"use client";

import Link from "next/link";
import { useLocale, useTranslations } from "next-intl";
import { ShieldCheck } from "lucide-react";
import { Logo } from "@/components/brand/Logo";
import { cn } from "@/lib/utils/cn";

export interface FooterProps {
  className?: string;
}

/** T172i — marka alt bilgisi: logo, kısa güven cümlesi, hukuk ve destek. */
export function Footer({ className }: FooterProps) {
  const t = useTranslations("footer");
  const locale = useLocale();

  const href = (path: string) => `/${locale}${path}`;
  const link = "text-fg-muted transition-colors hover:text-fg";

  return (
    <footer className={cn("border-t border-line bg-bg", className)}>
      <div className="mx-auto flex max-w-6xl flex-col gap-6 px-4 py-8 sm:flex-row sm:items-center sm:justify-between sm:px-6">
        <div className="space-y-2">
          <Logo markClassName="h-6 w-6" />
          <p className="flex items-center gap-1.5 text-sm text-fg-subtle">
            <ShieldCheck className="h-4 w-4 text-accent-text" aria-hidden="true" />
            {t("tagline")}
          </p>
        </div>
        <nav
          className="flex flex-wrap items-center gap-x-6 gap-y-2 text-sm"
          aria-label={t("ariaLabel")}
        >
          <Link href={href("/terms")} className={link}>
            {t("tos")}
          </Link>
          <Link href={href("/privacy")} className={link}>
            {t("privacy")}
          </Link>
          <Link href={href("/support")} className={link}>
            {t("support")}
          </Link>
          <span className="text-fg-subtle">© {new Date().getFullYear()} Skinora</span>
        </nav>
      </div>
    </footer>
  );
}
