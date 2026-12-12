import { describe, it, expect } from "vitest";
import { render, screen } from "@testing-library/react";
import { NextIntlClientProvider } from "next-intl";
import { TransactionTimeline, TIMELINE_STEPS } from "@/components/common/TransactionTimeline";
import { TransactionStatus } from "@/types/enums";

// Mirrors the shape of the real `timeline` namespace (labels shortened to the
// step key so assertions read clearly).
const messages = {
  timeline: {
    ariaLabel: "Transaction flow",
    step: {
      CREATED: "Created",
      ACCEPTED: "Accepted",
      SELLER_CONFIRMED: "Seller ready",
      PAYMENT_RECEIVED: "Payment received",
      ITEM_DELIVERED: "Delivered",
      COMPLETED: "Completed",
    },
  },
};

function renderTimeline(props: React.ComponentProps<typeof TransactionTimeline>) {
  return render(
    <NextIntlClientProvider locale="en" messages={messages}>
      <TransactionTimeline {...props} />
    </NextIntlClientProvider>,
  );
}

// 04 §C05 (v3.0) — six steps: "Item Emanet" and the two verification steps are
// gone. The count is asserted so a step silently reappearing fails here.
const STEP_COUNT = 6;
/** Per-step state from `data-state` (T172i — no longer read from colour classes). */
function states(container: HTMLElement): string[] {
  return Array.from(container.querySelectorAll<HTMLElement>("li[data-state]")).map(
    (li) => li.dataset.state ?? "",
  );
}

const count = (s: string[], v: string) => s.filter((x) => x === v).length;

describe("TransactionTimeline", () => {
  it("renders exactly the six v3.0 steps (04 §C05)", () => {
    const { container } = renderTimeline({ status: TransactionStatus.CREATED });
    expect(states(container)).toHaveLength(STEP_COUNT);
    for (const label of Object.values(messages.timeline.step)) {
      expect(screen.getByText(label)).toBeInTheDocument();
    }
  });

  it("marks every step done — including the last — when the transaction is COMPLETED", () => {
    const { container } = renderTimeline({ status: TransactionStatus.COMPLETED });
    expect(states(container)).toEqual(Array(STEP_COUNT).fill("done"));
    expect(container.querySelector('[aria-current="step"]')).toBeNull();
  });

  it("highlights exactly one current step mid-flow and leaves later steps pending", () => {
    const { container } = renderTimeline({ status: TransactionStatus.PAYMENT_RECEIVED });
    const s = states(container);
    expect(count(s, "current")).toBe(1);
    expect(count(s, "done")).toBe(3);
    expect(count(s, "pending")).toBe(2);
  });

  it("puts SELLER_CONFIRMED on the timeline as step 3 (v3.0 — replaces ITEM_ESCROWED)", () => {
    const { container } = renderTimeline({ status: TransactionStatus.SELLER_CONFIRMED });
    expect(states(container).indexOf("current")).toBe(2);
  });

  it("renders a cancelled transaction with one failed marker, never a current step", () => {
    const { container } = renderTimeline({ status: TransactionStatus.CANCELLED_TIMEOUT });
    const s = states(container);
    expect(count(s, "failed")).toBe(1);
    expect(count(s, "current")).toBe(0);
  });

  it("treats REFUNDED as terminal (WP5 dispute unwind), not as step 1 in progress", () => {
    const { container } = renderTimeline({ status: TransactionStatus.REFUNDED });
    expect(count(states(container), "failed")).toBe(1);
    expect(count(states(container), "current")).toBe(0);
  });

  it("renders the flagged transaction as held", () => {
    const { container } = renderTimeline({ status: TransactionStatus.FLAGGED });
    expect(count(states(container), "held")).toBe(1);
    expect(count(states(container), "current")).toBe(0);
  });

  // ---------- T172i Orta 20: the X lands on the step that did NOT happen ----------

  it("delivery timeout: the reached step is done, the X is on delivery", () => {
    const { container } = renderTimeline({
      status: TransactionStatus.CANCELLED_TIMEOUT,
      stoppedAtStatus: TransactionStatus.PAYMENT_RECEIVED,
    });
    const s = states(container);
    expect(s.indexOf("failed")).toBe(TIMELINE_STEPS.indexOf(TransactionStatus.ITEM_DELIVERED));
    expect(s[TIMELINE_STEPS.indexOf(TransactionStatus.PAYMENT_RECEIVED)]).toBe("done");
    expect(count(s, "done")).toBe(TIMELINE_STEPS.indexOf(TransactionStatus.ITEM_DELIVERED));
  });

  it("falls back to step 1 when no stop status is known", () => {
    const { container } = renderTimeline({ status: TransactionStatus.CANCELLED_BUYER });
    expect(states(container).indexOf("failed")).toBe(0);
  });

  it("falls back to step 1 when the stop status is itself off-timeline", () => {
    const { container } = renderTimeline({
      status: TransactionStatus.CANCELLED_ADMIN,
      stoppedAtStatus: TransactionStatus.FLAGGED,
    });
    expect(states(container).indexOf("failed")).toBe(0);
  });

  it("REFUNDED after delivery: the X is on completion", () => {
    const { container } = renderTimeline({
      status: TransactionStatus.REFUNDED,
      stoppedAtStatus: TransactionStatus.ITEM_DELIVERED,
    });
    expect(states(container).indexOf("failed")).toBe(
      TIMELINE_STEPS.indexOf(TransactionStatus.COMPLETED),
    );
  });

  it("ignores the stop status for a live transaction", () => {
    const { container } = renderTimeline({
      status: TransactionStatus.ACCEPTED,
      stoppedAtStatus: TransactionStatus.ITEM_DELIVERED,
    });
    expect(states(container).indexOf("current")).toBe(
      TIMELINE_STEPS.indexOf(TransactionStatus.ACCEPTED),
    );
  });
});
