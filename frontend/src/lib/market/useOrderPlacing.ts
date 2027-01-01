"use client";

import { useCallback, useEffect, useMemo, useRef, useState, useSyncExternalStore } from "react";
import { placeOrder } from "@/lib/api/marketTrade";
import { provesNoOrder, type PlacedOrder } from "./checkout";
import {
  attemptFor,
  forgetAttempt,
  mayHaveAnOrder,
  openAttempt,
  settleAttempt,
  startAttempt,
  subscribeToAttempts,
  type PurchaseAttempt,
} from "./purchaseAttempt";
import type { OrderTerms, Refusal } from "./refusal";

/** Waits before the same request is repeated after an answer that did not come. */
export const REPEAT_DELAYS_MS = [2_000, 4_000];
/** "Still being worked on" is an answer; it may be heard this often. */
const MAX_IN_PROGRESS = 15;

export type PlacingStep =
  | { kind: "idle" }
  | { kind: "sending"; attempt: PurchaseAttempt }
  /** An answer was lost; the same request is being repeated. */
  | { kind: "checking"; attempt: PurchaseAttempt }
  /** `refusal` says why. There is no order, unless the attempt is still open (MARKET_BUSY). */
  | { kind: "refused"; refusal: Refusal }
  /** Nobody could say whether there is an order. */
  | { kind: "unresolved"; attempt: PurchaseAttempt }
  | { kind: "placed"; orderId: string };

/** The open attempt on this listing, whichever tab sent it. */
export function useOpenAttempt(userId: string, listingId: string): PurchaseAttempt | null {
  const open = useSyncExternalStore(
    subscribeToAttempts,
    () => JSON.stringify(openAttempt(userId, listingId)),
    () => "null",
  );
  return useMemo(() => JSON.parse(open) as PurchaseAttempt | null, [open]);
}

const pause = (ms: number) => new Promise((resolve) => window.setTimeout(resolve, ms));

/**
 * T210 (⚠ PARA) — sends MK19 and finds out what became of it (04 §7.13).
 *
 * One press is one attempt with one `clientRequestId`. Whatever happens to its
 * answer, only that request is repeated; "no order" is said only when the
 * backend said so after looking for it (`provesNoOrder`). Until then the attempt
 * stays open, and no other one may be sent for this listing.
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
  // Apart from the refusal: its text goes when something else is chosen, the wait does not.
  const [waitUntil, setWaitUntil] = useState<number | null>(null);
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
    const { attempt, before } = startAttempt(known);
    let uncertain = mayHaveAnOrder(before) || before.state === "placed";
    let lost = 0;
    let inProgress = 0;
    setStep({ kind: uncertain ? "checking" : "sending", attempt });
    const unresolved = () => {
      // Another tab may have written "no order" before this request arrived.
      settleAttempt(attempt, "sent");
      setStep({ kind: "unresolved", attempt });
    };
    try {
      while (mounted.current) {
        const answer = await placeOrder({
          clientRequestId: attempt.id,
          listingId: attempt.listingId,
          network: attempt.network,
          expectedPrice: attempt.terms.price,
          expectedTotal: attempt.terms.totalAmount,
        });
        if (answer.kind === "ok") {
          settleAttempt(attempt, "placed", answer.data.orderId);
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
            setStep({ kind: "checking", attempt });
            await pause(Math.max(1_000, (refusal.until ?? 0) - Date.now()));
            continue;
          }
          // The cooldown of an address belongs to its network; the other waits to the buyer.
          if (refusal.until !== null && refusal.code !== "WALLET_CHANGE_COOLDOWN_ACTIVE")
            setWaitUntil((until) => Math.max(until ?? 0, refusal.until!));
          const isProven = provesNoOrder(refusal.code);
          if (!isProven && uncertain) return unresolved();
          if (refusal.code === "REQUEST_ID_REUSED") forgetAttempt(attempt.id);
          // MARKET_BUSY also covers a record whose answer was lost (07 §13.7).
          else if (refusal.code === "MARKET_BUSY") settleAttempt(attempt, "busy");
          else settleAttempt(attempt, "refused");
          setStep({ kind: "refused", refusal });
          if (mounted.current) told.current.onRefused(refusal, attempt);
          return;
        }
        uncertain = true;
        if (lost >= REPEAT_DELAYS_MS.length) return unresolved();
        setStep({ kind: "checking", attempt });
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
  /** The reason of a refusal is out of date; an unanswered question and a wait never are. */
  const reset = useCallback(
    () => setStep((now) => (now.kind === "refused" ? { kind: "idle" } : now)),
    [],
  );
  return { step, waitUntil, place, check, reset };
}

export type OrderPlacing = ReturnType<typeof useOrderPlacing>;
