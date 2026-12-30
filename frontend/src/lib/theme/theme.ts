/**
 * T172i — tema tercihi. Varsayılan koyu; pazar yeri açıkken bütün sitede açık
 * (T208, 04 §11.9). Kayıtlı tercih her zaman varsayılandan önce gelir.
 *
 * Tercih `sk_theme` çerezinde durur; kök düzen (server component) çerezi okuyup
 * `<html data-theme>`'yı ilk HTML'e yazar. Böylece sayfa ilk boyamada doğru
 * temayla gelir ve satır içi betik gerekmez (CSP etkilenmez).
 */
export type Theme = "dark" | "light";

export const THEME_COOKIE = "sk_theme";
export const DEFAULT_THEME: Theme = "dark";

export function parseTheme(
  value: string | undefined | null,
  fallback: Theme = DEFAULT_THEME,
): Theme {
  return value === "light" || value === "dark" ? value : fallback;
}

/** Tercihi olmayan ziyaretçinin teması. */
export function defaultTheme(marketplaceOpen: boolean): Theme {
  return marketplaceOpen ? "light" : DEFAULT_THEME;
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
