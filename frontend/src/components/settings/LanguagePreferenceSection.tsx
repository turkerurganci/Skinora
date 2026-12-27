"use client";

import { useState } from "react";
import { useSearchParams } from "next/navigation";
import { useTranslations } from "next-intl";
import { usePathname, useRouter, setLocaleCookie } from "@/i18n/navigation";
import { AccountSettings, SupportedLanguage, updateLanguage } from "@/lib/api/settings";
import { cn } from "@/lib/utils/cn";

const LANGUAGE_LABELS: Record<SupportedLanguage, { code: string; label: string }> = {
  en: { code: "EN", label: "English" },
  zh: { code: "中文", label: "中文" },
  es: { code: "ES", label: "Español" },
  tr: { code: "TR", label: "Türkçe" },
};

const SUPPORTED: readonly SupportedLanguage[] = ["en", "zh", "es", "tr"];

export interface LanguagePreferenceSectionProps {
  settings: AccountSettings;
}

/**
 * 04 §7.6 Dil Tercihi. Dropdown'dan seçim → U8 backend persist → locale
 * route'u değiştirip URL'i yeni dil prefix'i ile yenile (header'daki
 * LanguageSelector'ün davranışı ile birebir).
 *
 * Backend yalnızca `language` alanını saklar (07 §5.10); next-intl
 * routing layer URL prefix'ten dili okur — bu yüzden sadece persist
 * etmek yetmez, kullanıcıyı yeni locale path'ine yönlendirmemiz gerekir.
 */
export function LanguagePreferenceSection({ settings }: LanguagePreferenceSectionProps) {
  const t = useTranslations("settings.language");
  const router = useRouter();
  const pathname = usePathname();
  const searchParams = useSearchParams();
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const current = SUPPORTED.includes(settings.language as SupportedLanguage)
    ? (settings.language as SupportedLanguage)
    : "tr";

  async function handleChange(next: SupportedLanguage) {
    if (next === current) return;
    setSaving(true);
    setError(null);
    try {
      await updateLanguage(next);
      // WP13 — persist in the NEXT_LOCALE cookie + switch locale via next-intl
      // soft navigation (replaces the legacy localStorage + path-splice).
      setLocaleCookie(next);
      const qs = searchParams.toString();
      router.replace(qs ? `${pathname}?${qs}` : pathname, { locale: next });
    } catch {
      setError(t("error"));
    } finally {
      setSaving(false);
    }
  }

  return (
    <section className="surface-card p-5 sm:p-6">
      <h2 className="mb-2 text-lg font-semibold text-fg">{t("title")}</h2>
      <p className="mb-4 text-sm text-fg-muted">{t("description")}</p>

      <label className="block max-w-xs">
        <span className="sr-only">{t("title")}</span>
        <select
          data-track="LANGUAGE_CHANGE"
          value={current}
          onChange={(e) => void handleChange(e.target.value as SupportedLanguage)}
          disabled={saving}
          className={cn(
            "w-full rounded-[var(--radius-control)] border border-line-strong bg-surface px-3 py-2 text-sm",
            "focus:border-accent focus:outline-none focus:ring-1 focus:ring-accent/25",
            saving && "opacity-50",
          )}
        >
          {SUPPORTED.map((lang) => (
            <option key={lang} value={lang}>
              {LANGUAGE_LABELS[lang].label} ({LANGUAGE_LABELS[lang].code})
            </option>
          ))}
        </select>
      </label>

      {error && <p className="mt-2 text-xs text-danger-text">{error}</p>}
    </section>
  );
}
