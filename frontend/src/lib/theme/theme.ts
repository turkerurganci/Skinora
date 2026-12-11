/**
 * T172i — tema tercihi. Koyu varsayılan, açık seçilebilir.
 *
 * Tercih `sk_theme` çerezinde durur; kök düzen (server component) çerezi okuyup
 * `<html data-theme>`'yı ilk HTML'e yazar. Böylece sayfa ilk boyamada doğru
 * temayla gelir ve satır içi betik gerekmez (CSP etkilenmez).
 */
export type Theme = "dark" | "light";

export const THEME_COOKIE = "sk_theme";
export const DEFAULT_THEME: Theme = "dark";

export function parseTheme(value: string | undefined | null): Theme {
  return value === "light" ? "light" : DEFAULT_THEME;
}

export function readDocumentTheme(): Theme {
  if (typeof document === "undefined") return DEFAULT_THEME;
  return parseTheme(document.documentElement.dataset.theme);
}

/** Temayı belgeye uygular ve 1 yıllık çereze yazar. */
export function applyTheme(theme: Theme): void {
  if (typeof document === "undefined") return;
  document.documentElement.dataset.theme = theme;
  document.cookie = `${THEME_COOKIE}=${theme}; path=/; max-age=31536000; samesite=lax`;
  window.dispatchEvent(new CustomEvent<Theme>("sk-theme-change", { detail: theme }));
}
