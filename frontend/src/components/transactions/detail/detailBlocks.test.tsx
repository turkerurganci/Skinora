import { describe, it, expect, afterEach } from "vitest";
import { cleanup, render, screen } from "@testing-library/react";
import { NextIntlClientProvider } from "next-intl";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import messages from "@/i18n/messages/en.json";
import { BlockchainNetwork, StablecoinType, TransactionStatus } from "@/types/enums";
import type {
  TransactionDetailCancelInfo,
  TransactionDetailResponse,
} from "@/lib/api/transactions";
import { CancelInfoBlock } from "./CancelInfoBlock";
import { FlagHoldBanner } from "./FlagHoldBanner";
import { InviteLinkBlock, isTargetedInvite } from "./InviteLinkBlock";
import { PartiesPanel } from "./PartiesPanel";
import { PaymentInfoBlock } from "./PaymentInfoBlock";
import { SettlementNotice } from "./SettlementNotice";
import { StateActionPanel } from "./StateActionPanel";

/**
 * T172i step 4 — the transaction detail blocks (tour findings Orta 10, 17,
 * 20, 21, 22, 23).
 */

function wrap(node: React.ReactNode) {
  return render(
    <QueryClientProvider client={new QueryClient()}>
      <NextIntlClientProvider locale="en" messages={messages}>
        {node}
      </NextIntlClientProvider>
    </QueryClientProvider>,
  );
}

afterEach(cleanup);

const timeoutCancel = (stoppedAt: string): TransactionDetailCancelInfo => ({
  cancelledBy: "TIMEOUT",
  reason: "Timeout: işlem süresi içinde tamamlanmadı",
  cancelledAt: "2026-12-11T10:00:00Z",
  paymentRefunded: false,
  statusAtCancellation: stoppedAt,
});

describe("CancelInfoBlock (Orta 20)", () => {
  it("a timeout names the stage that ran out, in the viewer's language, not the server sentence", () => {
    wrap(
      <CancelInfoBlock
        cancelInfo={timeoutCancel(TransactionStatus.SELLER_CONFIRMED)}
        stablecoin="USDT"
        network={null}
        viewerRole="buyer"
      />,
    );
    expect(screen.getByTestId("cancel-reason")).toHaveTextContent(
      "The payment did not arrive in time.",
    );
    expect(screen.queryByText(/işlem süresi/)).toBeNull();
  });

  it("no payment was made → no 'payment refunded' line at all", () => {
    wrap(
      <CancelInfoBlock
        cancelInfo={timeoutCancel(TransactionStatus.ACCEPTED)}
        stablecoin="USDT"
        network={null}
        viewerRole="seller"
      />,
    );
    expect(screen.queryByTestId("cancel-refund-status")).toBeNull();
  });

  // T229 — the sentence follows the refund row, in every language; the buyer
  // reads it next to the amounts, the seller without them.
  const refundAmounts = {
    originalAmount: "104.90",
    gasFee: "2.00",
    netRefundAmount: "102.90",
    refundAddress: "TRefundAddr1234567890abcdef12345",
  };
  it.each([
    ["NOT_OPENED", /has not started yet/, undefined],
    ["PENDING", /is being refunded/, refundAmounts],
    ["CONFIRMED", /was sent back to the refund address/, refundAmounts],
    ["FAILED", /could not be sent/, refundAmounts],
  ] as const)(
    "refund %s → its own sentence, to the buyer and the seller",
    (status, text, amounts) => {
      for (const viewerRole of ["buyer", "seller"] as const) {
        wrap(
          <CancelInfoBlock
            cancelInfo={{
              ...timeoutCancel(TransactionStatus.PAYMENT_RECEIVED),
              paymentRefunded: status === "CONFIRMED",
              refundStatus: status,
            }}
            refund={viewerRole === "buyer" ? amounts : null}
            stablecoin="USDT"
            network={null}
            viewerRole={viewerRole}
          />,
        );
        const line = screen.getByTestId("cancel-refund-status");
        expect(line).toHaveTextContent(text);
        if (status !== "CONFIRMED") expect(line).not.toHaveTextContent(/sent back/);
        cleanup();
      }
    },
  );

  it("the seller whose delivery window ran out is told it counts against them; the buyer is not", () => {
    wrap(
      <CancelInfoBlock
        cancelInfo={timeoutCancel(TransactionStatus.PAYMENT_RECEIVED)}
        stablecoin="USDT"
        network={null}
        viewerRole="seller"
      />,
    );
    expect(screen.getByTestId("cancel-seller-consequence")).toHaveTextContent(/reputation/);
    cleanup();

    wrap(
      <CancelInfoBlock
        cancelInfo={timeoutCancel(TransactionStatus.PAYMENT_RECEIVED)}
        stablecoin="USDT"
        network={null}
        viewerRole="buyer"
      />,
    );
    expect(screen.queryByTestId("cancel-seller-consequence")).toBeNull();
  });

  it("a person's typed reason is still shown verbatim, and the refund fee is explained", () => {
    wrap(
      <CancelInfoBlock
        cancelInfo={{
          cancelledBy: "SELLER",
          reason: "Item sold elsewhere",
          cancelledAt: "2026-12-11T10:00:00Z",
          paymentRefunded: true,
          statusAtCancellation: TransactionStatus.PAYMENT_RECEIVED,
        }}
        refund={{
          originalAmount: "104.90",
          gasFee: "2.00",
          netRefundAmount: "102.90",
          refundAddress: "TRefundAddr1234567890abcdef12345",
        }}
        stablecoin="USDT"
        network={BlockchainNetwork.TRON}
        viewerRole="buyer"
      />,
    );
    expect(screen.getByTestId("cancel-reason")).toHaveTextContent("Item sold elsewhere");
    expect(screen.getByTestId("refund-fee-note")).toHaveTextContent(/on-chain transfer/);
  });
});

describe("FlagHoldBanner (Orta 21, 22)", () => {
  it("hold: says the money is safe, that there is no fixed duration, links support; no server sentence", () => {
    wrap(
      <FlagHoldBanner
        holdInfo={{
          previousStatus: "PAYMENT_RECEIVED",
          frozenAt: "2026-12-11T10:00:00Z",
          message: "İşleminiz güvenlik incelemesi nedeniyle donduruldu.",
        }}
      />,
    );
    const banner = screen.getByTestId("hold-banner");
    expect(banner).toHaveTextContent(/no payment or refund is made/);
    expect(banner).toHaveTextContent(/no fixed duration/);
    expect(banner).not.toHaveTextContent("güvenlik");
    expect(screen.getByTestId("hold-support-link")).toHaveAttribute("href", "/en/support");
  });

  it("flag: the body does not repeat the title, and says how it ends", () => {
    wrap(
      <FlagHoldBanner
        flagInfo={{ flagType: "PRICE_DEVIATION", message: "İşleminiz incelemeye alındı." }}
      />,
    );
    const banner = screen.getByTestId("flag-banner");
    expect(banner).not.toHaveTextContent("incelemeye");
    expect(banner).not.toHaveTextContent("PRICE_DEVIATION");
    expect(banner).toHaveTextContent(/If approved/);
  });
});

describe("PartiesPanel (Orta 10, 17)", () => {
  it("no empty account age, a 'New user' badge instead of grey stars, the viewer is marked", () => {
    wrap(
      <PartiesPanel
        seller={{
          displayName: "Seller",
          steamId: "76561198000000060",
          reputationScore: 4.6,
          completedTransactionCount: 12,
        }}
        buyer={{
          displayName: "Buyer",
          steamId: "76561198000000061",
          reputationScore: null,
          completedTransactionCount: 0,
        }}
        viewerRole="buyer"
      />,
    );
    expect(screen.queryByText(/Account age/)).toBeNull();
    expect(screen.getAllByTestId("party-new-user")).toHaveLength(1);
    expect(screen.getByText("4.6")).toBeInTheDocument();
    expect(screen.getByText("You")).toBeInTheDocument();
  });

  it("a targeted listing says the named account is expected", () => {
    wrap(<PartiesPanel seller={{ displayName: "Seller" }} viewerRole="seller" buyerTargeted />);
    expect(screen.getByTestId("parties-buyer-pending")).toHaveTextContent(
      "Waiting for the Steam account you named to accept.",
    );
  });
});

describe("InviteLinkBlock (Orta 17)", () => {
  it("copies an absolute, locale-prefixed link and says only the named account can accept", () => {
    const info = { inviteUrl: "/transactions/abc", buyerRegistered: false, buyerNotified: false };
    expect(isTargetedInvite(info)).toBe(true);
    wrap(<InviteLinkBlock inviteInfo={info} />);
    expect(screen.getByTestId("invite-link-url")).toHaveTextContent(
      `${window.location.origin}/en/transactions/abc`,
    );
    expect(screen.getByTestId("invite-link-block")).toHaveTextContent(/Only the Steam account/);
  });

  it("an open link keeps the first-comer wording", () => {
    const info = { inviteUrl: "/invite/tok", buyerRegistered: false, buyerNotified: false };
    expect(isTargetedInvite(info)).toBe(false);
    wrap(<InviteLinkBlock inviteInfo={info} />);
    expect(screen.getByTestId("invite-link-block")).toHaveTextContent(/first person/);
  });
});

describe("Payment screen (Orta 23)", () => {
  const timeout = {
    type: "payment",
    expiresAt: "2099-01-01T00:00:00Z",
    remainingSeconds: 3600,
    warningThresholdPercent: 75,
    frozen: false,
  } as TransactionDetailResponse["timeout"];

  it("QR code of the address, a copy button for the amount, the critical exchange sentence on top", () => {
    wrap(
      <PaymentInfoBlock
        payment={{
          address: "TPaymentAddr1234567890abcdef1234",
          expectedAmount: "23.30",
          stablecoin: StablecoinType.USDT,
          network: "TRON",
        }}
        timeout={timeout}
        network={BlockchainNetwork.TRON}
        price="20.00"
      />,
    );
    expect(screen.getByTestId("payment-qr")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Copy amount" })).toBeInTheDocument();
    expect(screen.getByTestId("payment-exchange-critical")).toHaveTextContent(/48–72 hours/);
    expect(screen.getByTestId("payment-countdown")).toBeInTheDocument();
  });

  it("StateActionPanel: no frame timer while PaymentInfoBlock shows one", () => {
    wrap(
      <StateActionPanel
        detail={{
          id: "tx",
          status: TransactionStatus.SELLER_CONFIRMED,
          userRole: "buyer",
          item: { name: "AK-47 | Redline" },
          price: "20.00",
          stablecoin: StablecoinType.USDT,
          seller: { displayName: "Seller" },
          timeout,
          payment: {
            address: "TPaymentAddr1234567890abcdef1234",
            expectedAmount: "23.30",
            stablecoin: StablecoinType.USDT,
            network: "TRON",
          },
          availableActions: { canAccept: false },
        }}
        profileWallets={[]}
        defaultSteamTradeUrl={null}
        isAuthenticated
        isSuspended={false}
        onRefetch={() => {}}
      />,
    );
    expect(screen.queryByText("Remaining")).toBeNull();
  });
});

describe("SettlementNotice after the window", () => {
  it('a closed window reads as final checks, not a red "time is up"', () => {
    wrap(
      <SettlementNotice
        role="seller"
        timeout={{
          type: "settlement",
          expiresAt: "2020-01-01T00:00:00Z",
          remainingSeconds: 0,
          warningThresholdPercent: 75,
          frozen: false,
        }}
      />,
    );
    expect(screen.getByTestId("settlement-checking")).toHaveTextContent(/Final checks/);
    expect(screen.queryByRole("timer")).toBeNull();
  });
});
