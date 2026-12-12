import { describe, it, expect, afterEach } from "vitest";
import { cleanup, render, screen } from "@testing-library/react";
import { NextIntlClientProvider } from "next-intl";
import en from "@/i18n/messages/en.json";
import { StablecoinType } from "@/types/enums";
import type { TransactionListItem } from "@/lib/api/transactions";
import { TransactionRow } from "./TransactionRow";

/**
 * T172i K2 — a row still awaiting payment after a rejected (refunded) payment
 * must not read like a plain "awaiting payment": it carries a secondary line.
 */

const base: TransactionListItem = {
  id: "11111111-2222-3333-4444-555555555555",
  itemName: "AK-47 | Redline",
  status: "SELLER_CONFIRMED" as TransactionListItem["status"],
  price: "100.00",
  stablecoin: StablecoinType.USDT,
  userRole: "buyer",
  createdAt: "2026-12-11T10:00:00Z",
};

function renderRow(item: TransactionListItem) {
  return render(
    <NextIntlClientProvider locale="en" messages={en}>
      <TransactionRow item={item} readOnly />
    </NextIntlClientProvider>,
  );
}

afterEach(cleanup);

describe("TransactionRow lapsed deadline", () => {
  it("an expired your-turn row is not your move and says it is closing", () => {
    const { container } = renderRow({
      ...base,
      status: "PAYMENT_RECEIVED" as TransactionListItem["status"],
      userRole: "seller",
      activeTimeout: {
        type: "DELIVERY",
        expiresAt: "2020-01-01T00:00:00Z",
        remainingSeconds: 0,
        warningThresholdPercent: 10,
      },
    });
    expect(screen.getAllByTestId("transaction-row-lapsed")[0].textContent).toBe(
      en.dashboard.row.lapsed,
    );
    expect(container.querySelector("[data-your-turn]")).toBeNull();
    expect(screen.getByText(en.status.PAYMENT_RECEIVED)).toBeTruthy();
  });
});

describe("TransactionRow payment issue (T172i K2)", () => {
  it("plain awaiting payment has no secondary line", () => {
    renderRow(base);
    expect(screen.queryByTestId("transaction-row-payment-issue")).toBeNull();
  });

  it.each([
    ["INCORRECT_AMOUNT", en.dashboard.row.paymentIssue.INCORRECT_AMOUNT],
    ["WRONG_TOKEN", en.dashboard.row.paymentIssue.WRONG_TOKEN],
    ["EXCESS_AMOUNT", en.dashboard.row.paymentIssue.other],
  ])("%s gets its own line", (issue, text) => {
    renderRow({ ...base, paymentIssue: issue });
    expect(screen.getByTestId("transaction-row-payment-issue").textContent).toBe(text);
  });
});
