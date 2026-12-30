"use client";

import { useEffect, useOptimistic, useState, useTransition } from "react";
import { useRouter } from "next/navigation";
import { useLocale } from "next-intl";
import { marketHomePath, type MarketHomeQuery } from "@/lib/market/homeQuery";

export interface MarketFilters {
  /** The query as the visitor chose it; the list may still be on its way. */
  query: MarketHomeQuery;
  pending: boolean;
  go: (next: MarketHomeQuery) => void;
  /** The narrow screen's panel. */
  panelOpen: boolean;
  setPanelOpen: (open: boolean) => void;
}

/**
 * The first change at `/` draws the same screen anew at `/market`, and the panel
 * must not close under the visitor's finger. The screen that is leaving writes
 * here where it is going, only while its panel is open; the screen that is drawn
 * at exactly that address starts with the panel open. The one that wrote it
 * takes it back when its panel closes, when the change ends without moving it,
 * and when it leaves the page, wherever it went.
 */
let panelOpenAt: string | null = null;
const takeBack = () => {
  panelOpenAt = null;
};

/** T209 — S24's filters live in the address; every change is a step back can undo. */
export function useMarketFilters(query: MarketHomeQuery): MarketFilters {
  const locale = useLocale();
  const router = useRouter();
  const [pending, startTransition] = useTransition();
  const [shown, setShown] = useOptimistic(query);
  const [panelOpen, setPanelOpen] = useState(() => panelOpenAt === marketHomePath(query));

  const carrying = panelOpen && pending;
  useEffect(() => (carrying ? takeBack : undefined), [carrying]);
  // Read once: neither a later visit nor another screen finds it.
  useEffect(() => {
    takeBack();
    return takeBack;
  }, []);

  function go(next: MarketHomeQuery) {
    const path = marketHomePath(next);
    panelOpenAt = panelOpen ? path : null;
    startTransition(() => {
      setShown(next);
      router.push(`/${locale}${path}`, { scroll: false });
    });
  }

  return { query: shown, pending, go, panelOpen, setPanelOpen };
}
