import { describe, it, expect, afterEach, beforeEach, vi } from "vitest";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { NextIntlClientProvider } from "next-intl";
import { QRCodeSVG } from "qrcode.react";
import messages from "@/i18n/messages/en.json";
import { BlockchainNetwork, StablecoinType } from "@/types/enums";
import type { TransactionDetailPayment } from "@/lib/api/transactions";
import { PaymentInfoBlock } from "./PaymentInfoBlock";

/**
 * T172i S3-3 — the two values on the payment screen that move money: the QR
 * code must encode the deposit ADDRESS, and the amount copy button must copy
 * `expectedAmount` (what the buyer owes), never the price. Validation round 1
 * swapped each and the existing tests stayed green; a buyer who copies the
 * price underpays and is refunded minus a fee.
 */

const ADDRESS = "TPaymentAddr1234567890abcdef1234";
const payment: TransactionDetailPayment = {
  address: ADDRESS,
  expectedAmount: "23.30",
  stablecoin: StablecoinType.USDT,
  network: "TRON",
};

let writeText: ReturnType<typeof vi.fn>;

beforeEach(() => {
  writeText = vi.fn().mockResolvedValue(undefined);
  Object.defineProperty(navigator, "clipboard", { value: { writeText }, configurable: true });
});

afterEach(cleanup);

function renderBlock() {
  return render(
    <NextIntlClientProvider locale="en" messages={messages}>
      <PaymentInfoBlock
        payment={payment}
        network={BlockchainNetwork.TRON}
        price="20.00"
        commissionAmount="0.40"
        networkFeeAmount="2.90"
      />
    </NextIntlClientProvider>,
  );
}

/** The module paths of a QR code drawn with the block's own settings. */
function qrPathsFor(value: string): string[] {
  const { container, unmount } = render(
    <QRCodeSVG value={value} size={148} level="M" bgColor="#ffffff" fgColor="#0b0f17" />,
  );
  const paths = Array.from(container.querySelectorAll("path")).map(
    (p) => p.getAttribute("d") ?? "",
  );
  unmount();
  return paths;
}

describe("PaymentInfoBlock money values (S3-3)", () => {
  it("the QR code encodes the payment address", () => {
    renderBlock();
    const drawn = Array.from(screen.getByTestId("payment-qr").querySelectorAll("path")).map(
      (p) => p.getAttribute("d") ?? "",
    );
    expect(drawn).toEqual(qrPathsFor(ADDRESS));
    expect(drawn).not.toEqual(qrPathsFor(payment.expectedAmount));
  });

  it("the amount copy button copies expectedAmount, not the price", async () => {
    renderBlock();
    fireEvent.click(screen.getByRole("button", { name: "Copy amount" }));
    await waitFor(() => expect(writeText).toHaveBeenCalledTimes(1));
    expect(writeText).toHaveBeenCalledWith("23.30");
  });

  it("the address copy button copies the address", async () => {
    renderBlock();
    const addressRow = screen.getByTestId("payment-address").parentElement!;
    fireEvent.click(addressRow.querySelector("button")!);
    await waitFor(() => expect(writeText).toHaveBeenCalledTimes(1));
    expect(writeText).toHaveBeenCalledWith(ADDRESS);
  });

  it("the large amount shown is expectedAmount in the payment's stablecoin", () => {
    renderBlock();
    expect(screen.getByTestId("payment-amount").textContent).toBe("23.30 USDT");
  });
});
