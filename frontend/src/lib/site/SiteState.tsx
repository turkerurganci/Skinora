"use client";

import { createContext, useContext, type ReactNode } from "react";
import { DEFAULT_THEME, type Theme } from "@/lib/theme/theme";

export interface SiteState {
  /** The marketplace setting as the server saw it while drawing the page. */
  marketplaceOpen: boolean;
  /** Theme written on `<html>` in the first HTML. */
  initialTheme: Theme;
}

/** Without a provider the site is the one without a marketplace. */
const SiteStateContext = createContext<SiteState>({
  marketplaceOpen: false,
  initialTheme: DEFAULT_THEME,
});

/** T208 — what the root layout decided on the server, for client components. */
export function SiteStateProvider({
  marketplaceOpen,
  initialTheme,
  children,
}: SiteState & { children: ReactNode }) {
  return (
    <SiteStateContext.Provider value={{ marketplaceOpen, initialTheme }}>
      {children}
    </SiteStateContext.Provider>
  );
}

export function useSiteState(): SiteState {
  return useContext(SiteStateContext);
}
