"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import { findPublished, publishListings, type PublishRequest } from "@/lib/api/marketTrade";
import type { Refusal } from "./refusal";
import { UNEXPECTED_ERROR, type PublishRow } from "./sell";

/** The backend may still be writing when the connection breaks; it gets a moment. */
export const CHECK_DELAY_MS = 3_000;

export type PublishStep =
  | { kind: "idle" }
  | { kind: "sending" }
  | { kind: "checking" }
  /** Nothing was published; `refusal` says why. */
  | { kind: "refused"; refusal: Refusal }
  /** Nobody could say what was published. */
  | { kind: "unresolved"; request: PublishRequest }
  /** `lost`: the answer never came; `rows` are the listings found afterwards. */
  | { kind: "done"; rows: PublishRow[]; lost: boolean };

/**
 * T210 (⚠ PARA) — sends MK8 once and finds out what became of it (04 §7.12).
 *
 * The request is never repeated from here: when its answer is lost, the seller's
 * own listings are read instead, and publishing the rest is the seller's press.
 */
export function usePublishing(onDone: (rows: PublishRow[]) => void) {
  const [step, setStep] = useState<PublishStep>({ kind: "idle" });
  const running = useRef(false);
  const told = useRef(onDone);
  useEffect(() => {
    told.current = onDone;
  });

  const look = useCallback(async (request: PublishRequest) => {
    setStep({ kind: "checking" });
    await new Promise((resolve) => window.setTimeout(resolve, CHECK_DELAY_MS));
    const rows = await findPublished(request.items.map((item) => item.assetId));
    if (rows === null) return setStep({ kind: "unresolved", request });
    setStep({ kind: "done", rows, lost: true });
    told.current(rows);
  }, []);

  /** One at a time; state is a render late, a double press arrives before it. */
  const alone = useCallback(async (work: () => Promise<void>) => {
    if (running.current) return;
    running.current = true;
    try {
      await work();
    } finally {
      running.current = false;
    }
  }, []);

  const publish = useCallback(
    (request: PublishRequest) =>
      alone(async () => {
        setStep({ kind: "sending" });
        const answer = await publishListings(request);
        if (answer.kind === "refused") return setStep({ kind: "refused", refusal: answer.refusal });
        if (answer.kind === "unknown") return look(request);

        // A row that is missing or "unexpected" may still have a listing (07 MK8).
        const rows = request.items.map(
          ({ assetId }) =>
            answer.data.find((row) => row.assetId === assetId) ?? unexpected(assetId),
        );
        const open = rows.filter((row) => row.reason === UNEXPECTED_ERROR).map((r) => r.assetId);
        let found: PublishRow[] = [];
        if (open.length > 0) {
          setStep({ kind: "checking" });
          found = (await findPublished(open)) ?? [];
        }
        const final = rows.map((row) => found.find((f) => f.assetId === row.assetId) ?? row);
        setStep({ kind: "done", rows: final, lost: false });
        told.current(final);
      }),
    [alone, look],
  );
  const check = useCallback((request: PublishRequest) => alone(() => look(request)), [alone, look]);
  const reset = useCallback(() => setStep({ kind: "idle" }), []);
  return { step, publish, check, reset };
}

const unexpected = (assetId: string): PublishRow => ({
  assetId,
  outcome: "NOT_PUBLISHED",
  hiddenReasons: [],
  reviewReasons: [],
  reason: UNEXPECTED_ERROR,
});
