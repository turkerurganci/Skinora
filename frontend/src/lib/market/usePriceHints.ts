"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import { fetchPriceHints } from "@/lib/api/marketTrade";
import { MAX_PUBLISH_ITEMS, type PriceHint } from "./sell";

/** 07 MK7: a price that is queued is asked for again after 3 seconds, at most 5 times. */
const ASK_AGAIN_MS = 3_000;
const MAX_ASKS = 5;
/** Rows come into view one after the other; they are asked for together. */
const GATHER_MS = 150;

/** `failed`: not "nobody sells it", only "not learnt". */
export type KnownHint = PriceHint | "failed";

/**
 * T210 — guide prices of the rows that were seen. Not of the whole inventory:
 * each seller moves only 20 products per 5 minutes to the front (07 MK7).
 */
export function usePriceHints() {
  const [hints, setHints] = useState<Record<string, KnownHint>>({});
  const waiting = useRef(new Set<string>());
  const asked = useRef(new Map<string, number>());
  const timers = useRef(new Set<number>());

  useEffect(() => {
    const all = timers.current;
    return () => all.forEach((id) => window.clearTimeout(id));
  }, []);

  const ask = useCallback(async function ask(
    assetIds: string[],
  ): Promise<Record<string, KnownHint>> {
    const result: Record<string, KnownHint> = {};
    for (let at = 0; at < assetIds.length; at += MAX_PUBLISH_ITEMS) {
      const part = assetIds.slice(at, at + MAX_PUBLISH_ITEMS);
      const answer = await fetchPriceHints(part);
      const rows = answer.kind === "ok" ? answer.data : [];
      for (const id of part) result[id] = rows.find((row) => row.assetId === id) ?? "failed";
    }
    setHints((now) => ({ ...now, ...result }));
    const queued = assetIds.filter((id) => {
      const hint = result[id];
      if (hint === "failed" || hint.steamPriceStatus !== "PENDING") return false;
      const times = (asked.current.get(id) ?? 0) + 1;
      asked.current.set(id, times);
      return times <= MAX_ASKS;
    });
    if (queued.length > 0) {
      const timer = window.setTimeout(() => {
        timers.current.delete(timer);
        void ask(queued);
      }, ASK_AGAIN_MS);
      timers.current.add(timer);
    }
    return result;
  }, []);

  /** A row came into view. */
  const see = useCallback(
    (assetId: string) => {
      if (asked.current.has(assetId)) return;
      asked.current.set(assetId, 0);
      waiting.current.add(assetId);
      if (waiting.current.size > 1) return;
      const timer = window.setTimeout(() => {
        timers.current.delete(timer);
        const ids = [...waiting.current];
        waiting.current.clear();
        void ask(ids);
      }, GATHER_MS);
      timers.current.add(timer);
    },
    [ask],
  );

  /** Every one of these, asking only for what is not known yet. */
  const learn = useCallback(
    async (assetIds: string[]): Promise<Record<string, KnownHint>> => {
      const unknown = assetIds.filter((id) => (hints[id] ?? "failed") === "failed");
      unknown.forEach((id) => asked.current.set(id, asked.current.get(id) ?? 0));
      return { ...hints, ...(unknown.length > 0 ? await ask(unknown) : {}) };
    },
    [ask, hints],
  );

  return { hints, see, learn };
}
