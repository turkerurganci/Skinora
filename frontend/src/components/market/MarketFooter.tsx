"use client";

import Link from "next/link";
import { useLocale, useTranslations } from "next-intl";
import { ShieldCheck } from "lucide-react";
import { Logo } from "@/components/brand/Logo";
import { MARKET_PATHS, signInHref } from "@/lib/market/catalog";
import { useAuthStore } from "@/lib/stores/auth-store";

/** T208 (04 §7.17) — pazar yeri sayfalarının sütunlu alt bilgisi; P2P'ninki değişmez. */
export function MarketFooter() {
  const t = useTranslations("marketCommon");
  const locale = useLocale();
  const isAuthenticated = useAuthStore((s) => s.isAuthenticated);
  const href = (path: string) => `/${locale}${path}`;

  const columns = [
    {
      title: t("footer.market"),
      links: [
        { href: href(MARKET_PATHS.home), label: t("nav.all") },
        {
          href: isAuthenticated ? href(MARKET_PATHS.sell) : signInHref(locale, MARKET_PATHS.sell),
          label: t("nav.sell"),
        },
        {
          href: href(isAuthenticated ? "/dashboard" : MARKET_PATHS.privateSale),
          label: t("nav.privateSale"),
        },
      ],
    },
    {
      title: t("footer.help"),
      links: [
        { href: href("/support"), label: t("footer.support") },
        { href: href("/support#faq"), label: t("footer.faq") },
      ],
    },
    {
      title: t("footer.legal"),
      links: [
        { href: href("/terms"), label: t("footer.terms") },
        { href: href("/privacy"), label: t("footer.privacy") },
      ],
    },
  ];

  return (
    <footer className="border-t border-line bg-bg" data-testid="market-footer">
      <div className="mx-auto grid max-w-7xl gap-8 px-4 py-10 sm:px-6 lg:grid-cols-[1fr_2fr]">
        <div className="space-y-3">
          <Logo markClassName="h-6 w-6" />
          <p className="flex items-start gap-1.5 text-sm text-fg-subtle">
            <ShieldCheck className="mt-0.5 h-4 w-4 shrink-0 text-accent-text" aria-hidden="true" />
            {t("footer.tagline")}
          </p>
        </div>
        <nav aria-label={t("footer.ariaLabel")} className="grid grid-cols-2 gap-8 sm:grid-cols-3">
          {columns.map((column) => (
            <div key={column.title}>
              <h2 className="text-sm font-semibold text-fg">{column.title}</h2>
              <ul className="mt-2 text-sm">
                {column.links.map((link) => (
                  <li key={link.label}>
                    <Link
                      href={link.href}
                      className="inline-flex min-h-9 items-center text-fg-muted transition-colors hover:text-fg"
                    >
                      {link.label}
                    </Link>
                  </li>
                ))}
              </ul>
            </div>
          ))}
        </nav>
      </div>
      <div className="mx-auto flex max-w-7xl flex-wrap justify-between gap-2 border-t border-line px-4 py-5 text-sm text-fg-subtle sm:px-6">
        <span>© {new Date().getFullYear()} Skinora</span>
        <span>{t("footer.disclaimer")}</span>
      </div>
    </footer>
  );
}
