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
export function usePublishing(on: {
  onDone: (rows: PublishRow[]) => void;
  onRefused: (refusal: Refusal) => void;
}) {
  const [step, setStep] = useState<PublishStep>({ kind: "idle" });
  // Apart from the refusal: its text goes, the wait does not.
  const [waitUntil, setWaitUntil] = useState<number | null>(null);
  const noteWait = ({ until }: Refusal) => {
    if (until !== null) setWaitUntil((now) => Math.max(now ?? 0, until));
  };
  const running = useRef(false);
  const told = useRef(on);
  useEffect(() => {
    told.current = on;
  });

  const look = useCallback(async (request: PublishRequest) => {
    setStep({ kind: "checking" });
    await new Promise((resolve) => window.setTimeout(resolve, CHECK_DELAY_MS));
    const answer = await findPublished(request.items.map((item) => item.assetId));
    if (answer.kind === "refused") noteWait(answer.refusal);
    if (answer.kind !== "ok") return setStep({ kind: "unresolved", request });
    setStep({ kind: "done", rows: answer.data, lost: true });
    told.current.onDone(answer.data);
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
        if (answer.kind === "refused") {
          noteWait(answer.refusal);
          setStep({ kind: "refused", refusal: answer.refusal });
          return told.current.onRefused(answer.refusal);
        }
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
          const looked = await findPublished(open);
          if (looked.kind === "refused") noteWait(looked.refusal);
          if (looked.kind === "ok") found = looked.data;
        }
        const final = rows.map((row) => found.find((f) => f.assetId === row.assetId) ?? row);
        setStep({ kind: "done", rows: final, lost: false });
        told.current.onDone(final);
      }),
    [alone, look],
  );
  const check = useCallback((request: PublishRequest) => alone(() => look(request)), [alone, look]);
  const reset = useCallback(() => setStep({ kind: "idle" }), []);
  return { step, waitUntil, publish, check, reset };
}

const unexpected = (assetId: string): PublishRow => ({
  assetId,
  outcome: "NOT_PUBLISHED",
  hiddenReasons: [],
  reviewReasons: [],
  reason: UNEXPECTED_ERROR,
});
