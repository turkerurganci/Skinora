"use client";

import { Moon, Sun } from "lucide-react";
import { useTranslations } from "next-intl";
import { useTheme } from "@/lib/theme/useTheme";
import { cn } from "@/lib/utils/cn";

/** Başlıktaki tema düğmesi: koyu ↔ açık. Tercih çerezde saklanır. */
export function ThemeToggle({ className }: { className?: string }) {
  const t = useTranslations("theme");
  const { theme, setTheme } = useTheme();
  const next = theme === "dark" ? "light" : "dark";
  return (
    <button
      type="button"
      data-track="THEME_CHANGE"
      data-track-detail={next}
      onClick={() => setTheme(next)}
      aria-label={next === "light" ? t("switchToLight") : t("switchToDark")}
      title={next === "light" ? t("switchToLight") : t("switchToDark")}
      data-testid="theme-toggle"
      data-theme-current={theme}
      className={cn(
        "inline-flex h-10 w-10 items-center justify-center rounded-[var(--radius-control)] text-fg-muted transition-colors hover:bg-surface-2 hover:text-fg",
        className,
      )}
    >
      {theme === "dark" ? (
        <Sun className="h-[18px] w-[18px]" />
      ) : (
        <Moon className="h-[18px] w-[18px]" />
      )}
    </button>
  );
}
