"use client";

import { useState, useRef, useEffect } from "react";
import { useLocale, useTranslations } from "next-intl";
import { useSearchParams } from "next/navigation";
import { routing } from "@/i18n/routing";
import { usePathname, useRouter, setLocaleCookie } from "@/i18n/navigation";
import { Globe } from "lucide-react";
import { cn } from "@/lib/utils/cn";
import type { Locale } from "next-intl";

const LOCALE_LABELS: Record<string, { code: string; label: string }> = {
  en: { code: "EN", label: "English" },
  zh: { code: "中文", label: "中文" },
  es: { code: "ES", label: "Español" },
  tr: { code: "TR", label: "Türkçe" },
};

export interface LanguageSelectorProps {
  className?: string;
  onSelect?: (locale: Locale) => void;
}

export function LanguageSelector({ className, onSelect }: LanguageSelectorProps) {
  const t = useTranslations("languageSelector");
  const currentLocale = useLocale();
  const router = useRouter();
  const pathname = usePathname();
  const searchParams = useSearchParams();
  const [open, setOpen] = useState(false);
  const containerRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (!open) return;
    const handler = (e: MouseEvent) => {
      if (containerRef.current && !containerRef.current.contains(e.target as Node)) {
        setOpen(false);
      }
    };
    document.addEventListener("mousedown", handler);
    return () => document.removeEventListener("mousedown", handler);
  }, [open]);

  function handleSelect(locale: Locale) {
    setOpen(false);
    if (locale === currentLocale) return;
    if (onSelect) {
      onSelect(locale);
      return;
    }
    // WP13 — persist the choice in the NEXT_LOCALE cookie and switch locale with
    // a next-intl soft navigation (preserving the current path + query) instead
    // of the legacy localStorage + manual path-splice + full reload.
    setLocaleCookie(locale);
    const qs = searchParams.toString();
    router.replace(qs ? `${pathname}?${qs}` : pathname, { locale });
  }

  const current = LOCALE_LABELS[currentLocale] ?? LOCALE_LABELS.en;

  return (
    // T172i doğrulama tur 3 S4-3 — dar başlıkta "中文" iki satıra kırılıp logoya
    // yapışıyordu: düğme küçülmez ve metni kırmaz (shrink-0 + nowrap).
    <div ref={containerRef} className={cn("relative inline-block shrink-0", className)}>
      <button
        type="button"
        onClick={() => setOpen((o) => !o)}
        aria-haspopup="listbox"
        aria-expanded={open}
        aria-label={t("ariaLabel")}
        className="inline-flex h-10 shrink-0 items-center gap-1.5 whitespace-nowrap rounded-[var(--radius-control)] px-2 text-sm font-medium text-fg-muted transition-colors hover:bg-surface-2 hover:text-fg sm:px-2.5"
      >
        <Globe className="h-4 w-4 flex-none" aria-hidden="true" />
        <span>{current.code}</span>
        <svg
          className={cn("hidden h-4 w-4 transition-transform sm:block", open && "rotate-180")}
          viewBox="0 0 20 20"
          fill="currentColor"
          aria-hidden="true"
        >
          <path
            fillRule="evenodd"
            d="M5.293 7.293a1 1 0 011.414 0L10 10.586l3.293-3.293a1 1 0 111.414 1.414l-4 4a1 1 0 01-1.414 0l-4-4a1 1 0 010-1.414z"
            clipRule="evenodd"
          />
        </svg>
      </button>
      {open && (
        <ul
          role="listbox"
          className="animate-rise absolute right-0 z-50 mt-2 min-w-[160px] rounded-xl border border-line bg-raised p-1 shadow-raised"
        >
          {routing.locales.map((locale) => {
            const info = LOCALE_LABELS[locale];
            const selected = locale === currentLocale;
            return (
              <li key={locale} role="option" aria-selected={selected}>
                <button
                  type="button"
                  data-track="LANGUAGE_CHANGE"
                  data-track-detail={locale}
                  onClick={() => handleSelect(locale)}
                  className={cn(
                    "flex min-h-10 w-full items-center justify-between rounded-[var(--radius-control)] px-3 text-sm hover:bg-surface-2",
                    selected ? "font-semibold text-accent-text" : "text-fg-muted",
                  )}
                >
                  <span>{info.label}</span>
                  <span className="text-xs text-fg-subtle">{info.code}</span>
                </button>
              </li>
            );
          })}
        </ul>
      )}
    </div>
  );
}
