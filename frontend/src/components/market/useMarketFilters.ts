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

interface Move {
  to: string;
  /** Never true unless the panel was open; closing it meanwhile takes that back. */
  panelOpen: boolean;
  focus: FindControl;
}

/**
 * The first change at `/` draws the same screen anew at `/market`. Two things
 * must survive that: the open panel, and the focus on the control that was used.
 *   - The leaving screen writes them here, with the address it is going to.
 *   - Only a screen drawn at exactly that address reads them.
 *   - The writer clears them when its change ends (moved or not) and when it
 *     leaves the page, wherever it went.
 * A value that was typed but not applied is not carried.
 */
let move: Move | null = null;
const takeBack = () => {
  move = null;
};

type FindControl = () => HTMLElement | undefined;
const OPENER = "#offers [aria-controls=market-filters]";
// Known by their place: both screens draw the same ones in the same order.
const PLACED = `#market-filters :is(button, select, input), ${OPENER}, #offers select`;
const PAGES = "#offers nav button";
const all = (selector: string) => [...document.querySelectorAll<HTMLElement>(selector)];
const nameOf = (page: HTMLElement) => page.getAttribute("aria-label") ?? page.textContent;

/** How to find the control that has the focus once it is drawn anew. */
function focusedControl(): FindControl {
  const used = document.activeElement as HTMLElement;
  const place = all(PLACED).indexOf(used);
  if (place >= 0) return () => all(PLACED)[place];
  if (!all(PAGES).includes(used)) return () => undefined;
  const name = nameOf(used);
  return () => all(PAGES).find((page) => nameOf(page) === name);
}

/** T209 — S24's filters live in the address; every change is a step back can undo. */
export function useMarketFilters(query: MarketHomeQuery): MarketFilters {
  const locale = useLocale();
  const router = useRouter();
  const [pending, startTransition] = useTransition();
  const [shown, setShown] = useOptimistic(query);
  const [arrived] = useState(() => (move?.to === marketHomePath(query) ? move : null));
  const [panelOpen, setOpen] = useState(arrived?.panelOpen ?? false);

  useEffect(() => (pending ? takeBack : undefined), [pending]);
  useEffect(() => {
    // Used up by the screen that read it, also when the change arrived at once.
    takeBack();
    arrived?.focus()?.focus({ preventScroll: true });
  }, [arrived]);

  function setPanelOpen(open: boolean) {
    setOpen(open);
    if (!open && move?.panelOpen) {
      move = { ...move, panelOpen: false, focus: () => all(OPENER)[0] };
    }
  }

  function go(next: MarketHomeQuery) {
    const path = marketHomePath(next);
    move = { to: path, panelOpen, focus: focusedControl() };
    startTransition(() => {
      setShown(next);
      router.push(`/${locale}${path}`, { scroll: false });
    });
  }

  return { query: shown, pending, go, panelOpen, setPanelOpen };
}
