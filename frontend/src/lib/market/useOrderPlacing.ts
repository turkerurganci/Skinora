"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import { placeOrder } from "@/lib/api/marketTrade";
import { provesNoOrder, type PlacedOrder } from "./checkout";
import { attemptFor, forgetAttempt, markAttempt, type PurchaseAttempt } from "./purchaseAttempt";
import type { OrderTerms, Refusal } from "./refusal";

/** Waits before the same request is repeated after an answer that did not come. */
export const REPEAT_DELAYS_MS = [2_000, 4_000];
/** "Still being worked on" is an answer; it may be heard this often. */
const MAX_IN_PROGRESS = 15;

export type PlacingStep =
  | { kind: "idle" }
  | { kind: "sending" }
  /** The first answer was lost; the same request is being repeated. */
  | { kind: "checking" }
  /** There is no order; `refusal` says why. */
  | { kind: "refused"; refusal: Refusal }
  /** Nobody could say whether there is an order. */
  | { kind: "unresolved"; attempt: PurchaseAttempt; until: number | null }
  | { kind: "placed"; orderId: string };

const pause = (ms: number) => new Promise((resolve) => window.setTimeout(resolve, ms));

/**
 * T210 (⚠ PARA) — sends MK19 and finds out what became of it (04 §7.13).
 *
 * One press is one attempt with one `clientRequestId`. Whatever happens to its
 * answer, only that request is repeated; "no order" is said only when the
 * backend said so after looking for it (`provesNoOrder`).
 */
export function useOrderPlacing(
  userId: string,
  listingId: string,
  on: {
    onPlaced: (order: PlacedOrder) => void;
    onRefused: (refusal: Refusal, attempt: PurchaseAttempt) => void;
  },
) {
  const [step, setStep] = useState<PlacingStep>({ kind: "idle" });
  const running = useRef(false);
  const mounted = useRef(true);
  const told = useRef(on);
  useEffect(() => {
    told.current = on;
  });
  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  const send = useCallback(async (known: PurchaseAttempt) => {
    // State is a render late; a double press arrives before it.
    if (running.current) return;
    running.current = true;
    // "busy" was answered: as far as anybody knows there is no order (04 §7.13).
    let uncertain = known.state === "sent";
    let lost = 0;
    let inProgress = 0;
    setStep({ kind: uncertain ? "checking" : "sending" });
    const attempt = markAttempt(known, "sent");
    const unresolved = (until: number | null = null) =>
      setStep({ kind: "unresolved", attempt, until });
    try {
      while (mounted.current) {
        const answer = await placeOrder({
          clientRequestId: attempt.id,
          listingId: attempt.listingId,
          network: attempt.network,
          expectedPrice: attempt.price,
          expectedTotal: attempt.total,
        });
        if (answer.kind === "ok") {
          markAttempt(attempt, "placed", answer.data.orderId);
          if (!mounted.current) return;
          setStep({ kind: "placed", orderId: answer.data.orderId });
          told.current.onPlaced(answer.data);
          return;
        }
        if (answer.kind === "refused") {
          const { refusal } = answer;
          if (refusal.code === "ORDER_REQUEST_IN_PROGRESS") {
            uncertain = true;
            if (++inProgress > MAX_IN_PROGRESS) return unresolved();
            setStep({ kind: "checking" });
            await pause(Math.max(1_000, (refusal.until ?? 0) - Date.now()));
            continue;
          }
          if (!provesNoOrder(refusal.code) && uncertain) return unresolved(refusal.until);
          if (refusal.code === "REQUEST_ID_REUSED") forgetAttempt(attempt.id);
          // MARKET_BUSY also covers a record whose answer was lost (07 §13.7).
          else markAttempt(attempt, refusal.code === "MARKET_BUSY" ? "busy" : "refused");
          setStep({ kind: "refused", refusal });
          if (mounted.current) told.current.onRefused(refusal, attempt);
          return;
        }
        uncertain = true;
        if (lost >= REPEAT_DELAYS_MS.length) return unresolved();
        setStep({ kind: "checking" });
        await pause(REPEAT_DELAYS_MS[lost++]);
      }
    } finally {
      running.current = false;
    }
  }, []);

  const place = useCallback(
    (network: string, terms: OrderTerms) =>
      void send(attemptFor(userId, listingId, network, terms)),
    [send, userId, listingId],
  );
  const check = useCallback((attempt: PurchaseAttempt) => void send(attempt), [send]);
  /** The reason of a refusal is out of date; an unanswered question never is. */
  const reset = useCallback(
    () => setStep((now) => (now.kind === "refused" ? { kind: "idle" } : now)),
    [],
  );
  return { step, place, check, reset };
}

export type OrderPlacing = ReturnType<typeof useOrderPlacing>;
