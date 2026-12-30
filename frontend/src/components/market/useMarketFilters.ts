"use client";

import { useOptimistic, useTransition } from "react";
import { usePathname, useRouter } from "next/navigation";
import { useLocale } from "next-intl";
import { MARKET_PATHS } from "@/lib/market/catalog";
import { marketHomePath, type MarketHomeQuery } from "@/lib/market/homeQuery";

export interface MarketFilters {
  /** The query as the visitor chose it; the list may still be on its way. */
  query: MarketHomeQuery;
  pending: boolean;
  go: (next: MarketHomeQuery) => void;
}

/**
 * True for the moment between a filter change at `/` and the same screen being
 * drawn at `/market`: the open panel must not close under the visitor's finger.
 */
let changingAddress = false;
export const isChangingAddress = () => changingAddress;
export const addressChanged = () => {
  changingAddress = false;
};

/** T209 — S24's filters live in the address; every change is a step back can undo. */
export function useMarketFilters(query: MarketHomeQuery): MarketFilters {
  const locale = useLocale();
  const router = useRouter();
  const pathname = usePathname();
  const [pending, startTransition] = useTransition();
  const [shown, setShown] = useOptimistic(query);

  function go(next: MarketHomeQuery) {
    const path = marketHomePath(next);
    changingAddress = pathname !== `/${locale}${MARKET_PATHS.home}`;
    startTransition(() => {
      setShown(next);
      router.push(`/${locale}${path}`, { scroll: false });
    });
  }

  return { query: shown, pending, go };
}
