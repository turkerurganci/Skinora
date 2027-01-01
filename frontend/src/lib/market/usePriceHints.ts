"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import { fetchPriceHints } from "@/lib/api/marketTrade";
import { MAX_PUBLISH_ITEMS, type PriceHint } from "./sell";

/** 07 MK7: a price that is queued is asked for again after 3 seconds, at most 5 times. */
const ASK_AGAIN_MS = 3_000;
const MAX_REPEATS = 5;
/** Rows come into view one after the other; they are asked for together. */
const GATHER_MS = 150;
/**
 * Guide prices, the seller's own listings (the check of a lost answer) and every
 * other read share 60 requests a minute (`user-read`, 05 §12.4). Hints never take
 * more than half of them, however many rows are on the page.
 */
const GAP_MS = 2_100;

/** `failed`: not "nobody sells it", only "not learnt". */
export type KnownHint = PriceHint | "failed";
type Hints = Record<string, KnownHint>;

/**
 * T210 — guide prices of the rows that were seen. Not of the whole inventory:
 * each seller moves only 20 products per 5 minutes to the front (07 MK7).
 *
 * There is one queue with one timer: whatever is due goes out in one request, and
 * the next one waits for its answer and for `GAP_MS`. While `isPaused` nothing
 * goes out, so that publishing and its check have the limit to themselves.
 */
export function usePriceHints(isPaused = false) {
  const [hints, setHints] = useState<Hints>({});
  const known = useRef<Hints>({});
  /** Item → the earliest moment it may be asked for. */
  const queue = useRef(new Map<string, number>());
  const times = useRef(new Map<string, number>());
  const learners = useRef<{ open: Set<string>; done: (hints: Hints) => void }[]>([]);
  const timer = useRef<number | undefined>(undefined);
  const freeAt = useRef(0);
  /** A request is out, the page is gone, or the caller asked for quiet. */
  const isAsking = useRef(false);
  const isQuiet = useRef(true);

  const plan = useCallback(function plan() {
    window.clearTimeout(timer.current);
    if (isQuiet.current || isAsking.current || queue.current.size === 0) return;
    const due = Math.max(Math.min(...queue.current.values()), freeAt.current);
    timer.current = window.setTimeout(ask, Math.max(0, due - Date.now()));

    async function ask() {
      const now = Date.now();
      const ids = [...queue.current]
        .filter(([, at]) => at <= now + GATHER_MS)
        .map(([id]) => id)
        .slice(0, MAX_PUBLISH_ITEMS);
      ids.forEach((id) => queue.current.delete(id));
      isAsking.current = true;
      freeAt.current = now + GAP_MS;
      const answer = await fetchPriceHints(ids);
      isAsking.current = false;
      if (answer.kind === "refused")
        freeAt.current = Math.max(freeAt.current, answer.refusal.until ?? 0);

      const rows = answer.kind === "ok" ? answer.data : [];
      const learnt: Hints = {};
      for (const id of ids) {
        const hint = rows.find((row) => row.assetId === id);
        const asked = (times.current.get(id) ?? 0) + 1;
        times.current.set(id, asked);
        if (hint?.steamPriceStatus !== "PENDING") learnt[id] = hint ?? "failed";
        else if (asked > MAX_REPEATS) learnt[id] = { ...hint, steamPriceStatus: "UNANSWERED" };
        else {
          learnt[id] = hint;
          queue.current.set(id, Date.now() + ASK_AGAIN_MS);
        }
      }
      known.current = { ...known.current, ...learnt };
      setHints(known.current);
      for (const { open, done } of learners.current) {
        ids.forEach((id) => open.delete(id));
        if (open.size === 0) done(known.current);
      }
      learners.current = learners.current.filter(({ open }) => open.size > 0);
      plan();
    }
  }, []);

  useEffect(() => {
    isQuiet.current = isPaused;
    plan();
    return () => {
      isQuiet.current = true;
      window.clearTimeout(timer.current);
    };
  }, [isPaused, plan]);

  /** A row came into view. */
  const see = useCallback(
    (assetId: string) => {
      if (times.current.has(assetId)) return;
      times.current.set(assetId, 0);
      queue.current.set(assetId, Date.now() + GATHER_MS);
      plan();
    },
    [plan],
  );

  /** Every one of these, asking only for what is not known yet. */
  const learn = useCallback(
    (assetIds: string[]): Promise<Hints> => {
      const unknown = assetIds.filter((id) => (known.current[id] ?? "failed") === "failed");
      if (unknown.length === 0) return Promise.resolve(known.current);
      for (const id of unknown) {
        times.current.set(id, times.current.get(id) ?? 0);
        queue.current.set(id, Date.now());
      }
      return new Promise((done) => {
        learners.current.push({ open: new Set(unknown), done });
        plan();
      });
    },
    [plan],
  );

  return { hints, see, learn };
}
