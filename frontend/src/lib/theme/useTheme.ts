"use client";

import { useCallback, useSyncExternalStore } from "react";
import { useSiteState } from "@/lib/site/SiteState";
import { applyTheme, readDocumentTheme, type Theme } from "./theme";

function subscribe(onChange: () => void): () => void {
  window.addEventListener("sk-theme-change", onChange);
  return () => window.removeEventListener("sk-theme-change", onChange);
}

/** Etkin temayı okur ve değiştirir (başlıktaki düğme ve Ayarlar aynı kaynağı kullanır). */
export function useTheme(): { theme: Theme; setTheme: (theme: Theme) => void } {
  // T208 — ilk HTML'deki tema: düğmenin simgesi hidrasyondan sonra değişmesin.
  const { initialTheme } = useSiteState();
  const theme = useSyncExternalStore(subscribe, readDocumentTheme, () => initialTheme);
  const setTheme = useCallback((next: Theme) => applyTheme(next), []);
  return { theme, setTheme };
}
