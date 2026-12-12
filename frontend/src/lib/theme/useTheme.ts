"use client";

import { useCallback, useSyncExternalStore } from "react";
import { applyTheme, DEFAULT_THEME, readDocumentTheme, type Theme } from "./theme";

function subscribe(onChange: () => void): () => void {
  window.addEventListener("sk-theme-change", onChange);
  return () => window.removeEventListener("sk-theme-change", onChange);
}

/** Etkin temayı okur ve değiştirir (başlıktaki düğme ve Ayarlar aynı kaynağı kullanır). */
export function useTheme(): { theme: Theme; setTheme: (theme: Theme) => void } {
  const theme = useSyncExternalStore(subscribe, readDocumentTheme, () => DEFAULT_THEME);
  const setTheme = useCallback((next: Theme) => applyTheme(next), []);
  return { theme, setTheme };
}
