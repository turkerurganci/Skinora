import { useTranslations } from "next-intl";
import { TransactionStatus } from "@/types/enums";
import { Check, Pause, X } from "lucide-react";
import { cn } from "@/lib/utils/cn";

export interface TransactionTimelineProps {
  status: TransactionStatus;
  cancelled?: boolean;
  flagged?: boolean;
  /**
   * WP2c — the status the flow held when it stopped, for the off-timeline
   * terminal states. Comes from `cancelInfo.statusAtCancellation` (07 §7.5),
   * which the backend derives from the recorded transition.
   *
   * Without it a cancelled transaction has no on-timeline position at all and
   * the red X falls back to step 1, so every cancellation looked like it died
   * at creation — 04 §C05 asks for the X on the step the flow actually reached.
   * Optional: a record with no history row keeps the old fallback.
   */
  stoppedAtStatus?: TransactionStatus | null;
  className?: string;
}

/**
 * 04 §C05 (v3.0) — six steps, one per non-terminal status. "Item Emanet" is
 * gone (the platform never holds the item) and the two verification steps were
 * dropped: verification is the *condition* of the next transition, not a step
 * of its own.
 *
 * The list is also the index source — a status maps to its own position — so
 * there is no second lookup table that can drift away from it.
 */
export const TIMELINE_STEPS = [
  TransactionStatus.CREATED,
  TransactionStatus.ACCEPTED,
  TransactionStatus.SELLER_CONFIRMED,
  TransactionStatus.PAYMENT_RECEIVED,
  TransactionStatus.ITEM_DELIVERED,
  TransactionStatus.COMPLETED,
] as const;

/**
 * Statuses that end the flow off-timeline. REFUNDED (WP5 buyer-favor dispute
 * unwind, T129 settlement reversal) belongs here like the CANCELLED_* family —
 * without it the finished transaction rendered as a pulsing "step 1 in progress".
 */
const OFF_TIMELINE: ReadonlySet<TransactionStatus> = new Set([
  TransactionStatus.FLAGGED,
  TransactionStatus.CANCELLED_TIMEOUT,
  TransactionStatus.CANCELLED_SELLER,
  TransactionStatus.CANCELLED_BUYER,
  TransactionStatus.CANCELLED_ADMIN,
  TransactionStatus.REFUNDED,
]);

function indexForStatus(status: TransactionStatus): number {
  if (OFF_TIMELINE.has(status)) return -1;
  const index = (TIMELINE_STEPS as readonly TransactionStatus[]).indexOf(status);
  return index === -1 ? 0 : index;
}

/**
 * T172i — adım hâli bir öznitelikte (`data-state`), görünüş ondan türer;
 * testler sınıf adına değil buna bakar.
 */
export type TimelineStepState = "done" | "current" | "failed" | "held" | "pending";

/**
 * Adım hâllerini hesaplar. T172i Orta 20: iptal/iade işaretini akışın
 * ULAŞTIĞI adımın değil, GERÇEKLEŞMEYEN bir sonraki adımın üstüne koyar
 * (teslim zaman aşımında X "Ödeme alındı"da değil "Teslim edildi"de);
 * ulaşılan adım tamamlanmış görünür.
 */
export function timelineStates({
  status,
  cancelled,
  flagged,
  stoppedAtStatus,
}: Pick<
  TransactionTimelineProps,
  "status" | "cancelled" | "flagged" | "stoppedAtStatus"
>): TimelineStepState[] {
  const isCancelled =
    cancelled ||
    status === TransactionStatus.CANCELLED_TIMEOUT ||
    status === TransactionStatus.CANCELLED_SELLER ||
    status === TransactionStatus.CANCELLED_BUYER ||
    status === TransactionStatus.CANCELLED_ADMIN ||
    status === TransactionStatus.REFUNDED;
  const isFlagged = flagged || status === TransactionStatus.FLAGGED;
  const isFinished = !isCancelled && !isFlagged && status === TransactionStatus.COMPLETED;
  const last = TIMELINE_STEPS.length - 1;

  if (isFinished) return TIMELINE_STEPS.map(() => "done");

  if (isCancelled) {
    // stoppedAtStatus off-timeline (FLAGGED → CANCELLED_ADMIN) ya da yok: eski
    // davranış, X 1. adımda.
    const reached = stoppedAtStatus ? indexForStatus(stoppedAtStatus) : -1;
    const failedAt = reached >= 0 ? Math.min(reached + 1, last) : 0;
    return TIMELINE_STEPS.map((_, i) =>
      i < failedAt ? "done" : i === failedAt ? "failed" : "pending",
    );
  }

  const current = isFlagged
    ? Math.max(0, stoppedAtStatus ? indexForStatus(stoppedAtStatus) : indexForStatus(status))
    : Math.max(0, indexForStatus(status));
  return TIMELINE_STEPS.map((_, i) =>
    i < current ? "done" : i === current ? (isFlagged ? "held" : "current") : "pending",
  );
}

const MARKER: Record<TimelineStepState, string> = {
  done: "bg-success text-white",
  current: "bg-accent text-accent-fg ring-4 ring-accent/20",
  failed: "bg-danger text-white",
  held: "bg-warning text-black",
  pending: "border border-line-strong bg-surface text-fg-subtle",
};

export function TransactionTimeline({
  status,
  cancelled,
  flagged,
  stoppedAtStatus,
  className,
}: TransactionTimelineProps) {
  const t = useTranslations("timeline");
  const states = timelineStates({ status, cancelled, flagged, stoppedAtStatus });

  return (
    <ol
      className={cn("grid grid-cols-1 gap-0 md:grid-cols-6 md:gap-0", className)}
      aria-label={t("ariaLabel")}
    >
      {TIMELINE_STEPS.map((step, idx) => {
        const state = states[idx];
        const next = states[idx + 1];
        const isLast = idx === TIMELINE_STEPS.length - 1;
        const lineDone = state === "done" && next !== undefined && next !== "pending";
        return (
          <li
            key={step}
            data-state={state}
            className="relative flex items-center gap-3 pb-2 last:pb-0 md:flex-col md:gap-2 md:pb-0 md:text-center"
          >
            {!isLast && (
              <span
                aria-hidden="true"
                className={cn(
                  "absolute left-[13px] top-7 h-[calc(100%-1.75rem)] w-px md:left-[calc(50%+18px)] md:top-[13px] md:h-px md:w-[calc(100%-36px)]",
                  lineDone ? "bg-success" : "bg-line-strong",
                )}
              />
            )}
            <span
              data-step-marker
              className={cn(
                "relative z-10 flex h-7 w-7 flex-none items-center justify-center rounded-full text-xs font-semibold",
                MARKER[state],
              )}
              aria-current={state === "current" || state === "held" ? "step" : undefined}
            >
              {state === "done" && <Check className="h-4 w-4" aria-hidden="true" />}
              {state === "failed" && <X className="h-4 w-4" aria-hidden="true" />}
              {state === "held" && <Pause className="h-3.5 w-3.5" aria-hidden="true" />}
              {(state === "current" || state === "pending") && <span>{idx + 1}</span>}
            </span>
            <span
              className={cn(
                "text-sm md:text-xs md:leading-tight",
                state === "pending" ? "text-fg-subtle" : "font-medium text-fg",
                state === "failed" && "text-danger-text",
              )}
            >
              {t(`step.${step}`)}
            </span>
          </li>
        );
      })}
    </ol>
  );
}
