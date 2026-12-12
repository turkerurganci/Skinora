import { describe, it, expect, afterEach } from "vitest";
import { cleanup, render, screen } from "@testing-library/react";
import { NextIntlClientProvider } from "next-intl";
import en from "@/i18n/messages/en.json";
import tr from "@/i18n/messages/tr.json";
import es from "@/i18n/messages/es.json";
import zh from "@/i18n/messages/zh.json";
import { BlockchainNetwork } from "@/types/enums";
import type { TransactionDetailPaymentEvent } from "@/lib/api/transactions";
import { PaymentEventBanners, type PaymentEventBannersProps } from "./PaymentEventBanners";

/**
 * T172i K2 — each payment event reads as a timeline: what arrived (amount +
 * tx) → why it was not counted → the refund (net, deducted fee, tx) → and,
 * while the transaction still waits for payment, "send the full amount again".
 */

const INCOMING_TX = "a1".repeat(32);
const REFUND_TX = "b2".repeat(32);

const underpaid: TransactionDetailPaymentEvent = {
  type: "INCORRECT_AMOUNT",
  receivedAmount: "84.90",
  expectedAmount: "100.00",
  incomingTxHash: INCOMING_TX,
  refundAmount: "82.90",
  refundFee: "2.00",
  refundStatus: "CONFIRMED",
  refundTxHash: REFUND_TX,
  refundedAt: "2026-12-11T10:05:00Z",
  occurredAt: "2026-12-11T10:00:00Z",
};

function renderBanners(
  props: Partial<PaymentEventBannersProps> & { events: TransactionDetailPaymentEvent[] },
  messages: object = en,
  locale: "en" | "tr" | "es" | "zh" = "en",
) {
  return render(
    <NextIntlClientProvider locale={locale} messages={messages}>
      <PaymentEventBanners stablecoin="USDT" network={BlockchainNetwork.TRON} {...props} />
    </NextIntlClientProvider>,
  );
}

afterEach(cleanup);

describe("PaymentEventBanners timeline (T172i K2)", () => {
  it("underpayment refunded: received → short → refunded with fee and tx → resend for the buyer", () => {
    renderBanners({ events: [underpaid], role: "buyer", awaitingPayment: true });
    expect(screen.getByTestId("payment-event-received").textContent).toContain(
      "84.90 USDT received",
    );
    expect(screen.getByTestId("payment-event-received").textContent).toContain("Incoming TX");
    expect(screen.getByTestId("payment-event-reason").textContent).toContain(
      "Expected 100.00 USDT",
    );
    const refund = screen.getByTestId("payment-event-refund").textContent;
    expect(refund).toContain("82.90 USDT refunded");
    expect(refund).toContain("2.00 USDT refund network fee deducted");
    expect(refund).toContain("Refund TX");
    expect(screen.getByTestId("payment-event-resend").textContent).toBe(
      "Send the full amount (100.00 USDT) again to the same payment address within the remaining time.",
    );
    const links = screen.getAllByRole("link").map((a) => a.getAttribute("href"));
    expect(links.some((h) => h?.includes(INCOMING_TX))).toBe(true);
    expect(links.some((h) => h?.includes(REFUND_TX))).toBe(true);
  });

  it("the seller sees the waiting line, not the buyer's instruction", () => {
    renderBanners({ events: [underpaid], role: "seller", awaitingPayment: true });
    expect(screen.getByTestId("payment-event-resend").textContent).toBe(
      en.transactionDetail.paymentEvents.resend.seller,
    );
  });

  it("no resend line once the transaction no longer waits for payment", () => {
    renderBanners({ events: [underpaid], role: "buyer", awaitingPayment: false });
    expect(screen.queryByTestId("payment-event-resend")).toBeNull();
  });

  it("only the newest rejected payment carries the resend line", () => {
    const second = { ...underpaid, receivedAmount: "50.00", occurredAt: "2026-12-11T11:00:00Z" };
    renderBanners({ events: [underpaid, second], role: "buyer", awaitingPayment: true });
    expect(screen.getAllByTestId("payment-event")).toHaveLength(2);
    expect(screen.getAllByTestId("payment-event-resend")).toHaveLength(1);
    const last = screen.getAllByTestId("payment-event")[1];
    expect(last.querySelector('[data-testid="payment-event-resend"]')).not.toBeNull();
  });

  it("pending refund says it is being refunded and the fee will be deducted", () => {
    renderBanners({
      events: [{ ...underpaid, refundStatus: "PENDING", refundTxHash: null, refundedAt: null }],
    });
    expect(screen.getByTestId("payment-event-refund").textContent).toBe(
      "82.90 USDT is being refunded (2.00 USDT refund network fee will be deducted).",
    );
  });

  it("no refund row: says the amount is held for review", () => {
    renderBanners({
      events: [
        {
          ...underpaid,
          refundStatus: null,
          refundAmount: null,
          refundFee: null,
          refundTxHash: null,
        },
      ],
    });
    expect(screen.getByTestId("payment-event-refund").textContent).toBe(
      en.transactionDetail.paymentEvents.refund.none,
    );
  });

  it("wrong token: resend names the token and the network's standard", () => {
    renderBanners({
      events: [{ ...underpaid, type: "WRONG_TOKEN" }],
      role: "buyer",
      awaitingPayment: true,
      network: BlockchainNetwork.ETHEREUM,
    });
    expect(screen.getByTestId("payment-event-resend").textContent).toBe(
      "Send 100.00 USDT again within the remaining time, as USDT (ERC-20) only.",
    );
  });

  it("wrong token on the allowlist: amounts in the token that arrived, not the transaction's (S1-1)", () => {
    renderBanners({
      events: [
        {
          ...underpaid,
          type: "WRONG_TOKEN",
          receivedAmount: "104.90",
          refundAmount: "102.90",
          token: "USDC",
          tokenContract: "TEkxiTehnzSmSe2XqrBj4w32RUN966rdz8",
        },
      ],
      role: "buyer",
      awaitingPayment: true,
    });
    expect(screen.getByTestId("payment-event-received").textContent).toContain(
      "104.90 USDC received",
    );
    expect(screen.getByTestId("payment-event-reason").textContent).toBe(
      "USDC is not accepted here — this transaction takes USDT only, so it was not counted.",
    );
    const refund = screen.getByTestId("payment-event-refund").textContent ?? "";
    expect(refund).toContain("102.90 USDC refunded (2.00 USDC refund network fee deducted)");
    expect(screen.getByTestId("payment-event").textContent).not.toMatch(
      /\d USDT (received|refunded)/,
    );
    // What to send again is still the transaction's own token.
    expect(screen.getByTestId("payment-event-resend").textContent).toContain("100.00 USDT");
  });

  it("wrong token outside the allowlist: amounts without a unit and 'unsupported token' (S1-1)", () => {
    renderBanners({
      events: [
        {
          ...underpaid,
          type: "WRONG_TOKEN",
          receivedAmount: "104.90",
          refundAmount: "102.90",
          token: null,
          tokenContract: "TUnknownSpamTokenContract000000000",
        },
      ],
    });
    expect(screen.getByTestId("payment-event-received").textContent).toMatch(/^104\.90 received/);
    expect(screen.getByTestId("payment-event-reason").textContent).toBe(
      en.transactionDetail.paymentEvents.reason.WRONG_TOKEN,
    );
    expect(screen.getByTestId("payment-event-refund").textContent).toMatch(
      /^102\.90 refunded \(2\.00 refund network fee deducted\)\./,
    );
    expect(screen.getByTestId("payment-event").textContent).not.toContain("USDT");
  });

  it("other events print the event's own token", () => {
    renderBanners({ events: [{ ...underpaid, token: "USDC" }], stablecoin: "USDC" });
    expect(screen.getByTestId("payment-event-received").textContent).toContain(
      "84.90 USDC received",
    );
  });

  it("calm card: only the problem line carries the warning tone, the timeline is neutral", () => {
    renderBanners({ events: [underpaid], role: "buyer", awaitingPayment: true });
    const card = screen.getByTestId("payment-event");
    expect(card.className).not.toMatch(/bg-danger-soft|text-danger-text/);
    expect(card.className).toContain("text-fg-muted");
    expect(screen.getByTestId("payment-event-title").className).toContain("text-warning-text");
    for (const id of ["payment-event-received", "payment-event-reason", "payment-event-refund"]) {
      expect(screen.getByTestId(id).className).not.toMatch(/danger|warning/);
    }
  });

  it("a failed refund is the one timeline line in the danger tone", () => {
    renderBanners({ events: [{ ...underpaid, refundStatus: "FAILED", refundTxHash: null }] });
    expect(screen.getByTestId("payment-event-refund").className).toContain("text-danger-text");
  });

  it("excess amount is info and never asks to resend", () => {
    renderBanners({
      events: [
        { ...underpaid, type: "EXCESS_AMOUNT", receivedAmount: "110.00", refundAmount: "8.00" },
      ],
      role: "buyer",
      awaitingPayment: true,
    });
    expect(screen.getByRole("status")).toBeTruthy();
    expect(screen.queryByTestId("payment-event-resend")).toBeNull();
  });

  it("late payment is shown only on a cancelled transaction", () => {
    const late = { ...underpaid, type: "LATE_PAYMENT" };
    renderBanners({ events: [late] });
    expect(screen.queryByTestId("payment-event")).toBeNull();
    cleanup();
    renderBanners({ events: [late], cancelled: true });
    expect(screen.getByTestId("payment-event-reason").textContent).toBe(
      en.transactionDetail.paymentEvents.reason.LATE_PAYMENT,
    );
  });

  it.each([
    ["tr", tr],
    ["es", es],
    ["zh", zh],
  ] as const)("renders translated copy (%s)", (locale, messages) => {
    renderBanners({ events: [underpaid], role: "buyer", awaitingPayment: true }, messages, locale);
    const resend = screen.getByTestId("payment-event-resend").textContent ?? "";
    expect(resend).toContain("100.00 USDT");
    expect(resend).not.toBe(
      "Send the full amount (100.00 USDT) again to the same payment address within the remaining time.",
    );
  });
});
