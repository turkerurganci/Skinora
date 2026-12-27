"use client";

import { Moon, Sun } from "lucide-react";
import { useTranslations } from "next-intl";
import { useTheme } from "@/lib/theme/useTheme";
import type { Theme } from "@/lib/theme/theme";
import { cn } from "@/lib/utils/cn";

const OPTIONS: readonly { value: Theme; icon: typeof Sun }[] = [
  { value: "dark", icon: Moon },
  { value: "light", icon: Sun },
];

/**
 * Ayarlar → Görünüm (T172i kabul (1): tema başlıktan ve Ayarlar'dan seçilir).
 * Tercih `sk_theme` çerezinde; sunucu ilk boyamada doğru temayla gelir.
 */
export function ThemePreferenceSection() {
  const t = useTranslations("theme");
  const { theme, setTheme } = useTheme();

  return (
    <section className="surface-card p-5 sm:p-6" aria-labelledby="theme-pref-title">
      <h2 id="theme-pref-title" className="text-lg font-semibold text-fg">
        {t("label")}
      </h2>
      <p className="mt-1 text-sm text-fg-muted">{t("description")}</p>
      <div
        role="radiogroup"
        aria-labelledby="theme-pref-title"
        className="mt-4 inline-flex rounded-[var(--radius-control)] border border-line bg-surface-2 p-1"
      >
        {OPTIONS.map(({ value, icon: Icon }) => {
          const selected = theme === value;
          return (
            <button
              key={value}
              type="button"
              role="radio"
              aria-checked={selected}
              data-testid={`theme-option-${value}`}
              data-track="THEME_CHANGE"
              data-track-detail={value}
              onClick={() => setTheme(value)}
              className={cn(
                "inline-flex h-9 items-center gap-2 rounded-[8px] px-4 text-sm font-medium transition-colors",
                selected ? "bg-raised text-fg shadow-sm" : "text-fg-muted hover:text-fg",
              )}
            >
              <Icon className="h-4 w-4" aria-hidden="true" />
              {t(value)}
            </button>
          );
        })}
      </div>
    </section>
  );
}
