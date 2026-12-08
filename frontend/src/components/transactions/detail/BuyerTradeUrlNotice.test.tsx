import { describe, it, expect, vi, beforeEach, afterEach } from "vitest";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { NextIntlClientProvider } from "next-intl";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import messages from "@/i18n/messages/en.json";
import { TransactionStatus } from "@/types/enums";
import { ApiError } from "@/lib/api/client";
import type { TransactionDetailResponse } from "@/lib/api/transactions";
import { StateActionPanel } from "./StateActionPanel";

/**
 * T172g (07 §7.6c) — the buyer's invalid-trade-link warning + form. Driven
 * through the panel so the mount condition (buyer only, field present) is
 * covered together with the form; the real `en.json` catches a missing key.
 */

const { updateBuyerTradeUrl } = vi.hoisted(() => ({ updateBuyerTradeUrl: vi.fn() }));

vi.mock("@/lib/api/transactions", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@/lib/api/transactions")>()),
  updateBuyerTradeUrl,
}));

const NEW_LINK = "https://steamcommunity.com/tradeoffer/new/?partner=40000463&token=NewTok02";

function detail(overrides: Partial<TransactionDetailResponse>): TransactionDetailResponse {
  return {
    id: "11111111-1111-1111-1111-111111111111",
    status: TransactionStatus.PAYMENT_RECEIVED,
    userRole: "buyer",
    item: { name: "Tec-9 | Fuel Injector", imageUrl: "https://cdn.example/tec9.png" },
    price: "100.00",
    stablecoin: "USDT" as TransactionDetailResponse["stablecoin"],
    seller: { displayName: "Seller" },
    availableActions: { canAccept: false, canConfirmReceipt: true },
    buyerTradeUrlInvalidSince: "2026-12-09T11:30:00Z",
    ...overrides,
  };
}

function renderPanel(d: TransactionDetailResponse, onRefetch = () => {}, isSuspended = false) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <NextIntlClientProvider locale="en" messages={messages}>
        <StateActionPanel
          detail={d}
          profileWallets={[]}
          defaultSteamTradeUrl={null}
          isAuthenticated
          isSuspended={isSuspended}
          onRefetch={onRefetch}
        />
      </NextIntlClientProvider>
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  // Braces on purpose: a hook that returns a function gets it called as teardown.
  updateBuyerTradeUrl.mockReset();
});
afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
});

describe("buyer trade link invalid (07 §7.6c)", () => {
  it("shows the warning and form to the buyer while the link is invalid", () => {
    renderPanel(detail({}));
    expect(screen.getByTestId("buyer-trade-url-invalid")).toHaveTextContent(
      messages.transactionDetail.actions.buyerTradeUrlInvalid.title,
    );
    expect(screen.getByTestId("buyer-trade-url-input")).toBeInTheDocument();
  });

  it("shows nothing when the field is absent", () => {
    renderPanel(detail({ buyerTradeUrlInvalidSince: undefined }));
    expect(screen.queryByTestId("buyer-trade-url-invalid")).toBeNull();
  });

  it("shows nothing to the seller", () => {
    renderPanel(detail({ userRole: "seller" }));
    expect(screen.queryByTestId("buyer-trade-url-invalid")).toBeNull();
  });

  it("saves the new link and refetches", async () => {
    updateBuyerTradeUrl.mockResolvedValue({
      status: TransactionStatus.PAYMENT_RECEIVED,
      tradeUrl: NEW_LINK,
      updatedAt: "2026-12-09T12:00:00Z",
    });
    const onRefetch = vi.fn();
    renderPanel(detail({}), onRefetch);

    fireEvent.change(screen.getByTestId("buyer-trade-url-input"), {
      target: { value: ` ${NEW_LINK} ` },
    });
    fireEvent.click(screen.getByTestId("buyer-trade-url-save"));

    await waitFor(() => expect(onRefetch).toHaveBeenCalled());
    expect(updateBuyerTradeUrl).toHaveBeenCalledWith(detail({}).id, NEW_LINK);
  });

  it("shows the per-code message when the link is refused", async () => {
    updateBuyerTradeUrl.mockRejectedValue(
      new ApiError({ code: "INVALID_TRADE_URL", message: "bad", details: null }, "trace", 422),
    );
    renderPanel(detail({}));

    fireEvent.change(screen.getByTestId("buyer-trade-url-input"), { target: { value: NEW_LINK } });
    fireEvent.click(screen.getByTestId("buyer-trade-url-save"));

    expect(await screen.findByTestId("buyer-trade-url-error")).toHaveTextContent(
      messages.transactionDetail.actions.buyerTradeUrlInvalid.errors.INVALID_TRADE_URL,
    );
  });

  it("is read-only for a suspended buyer", () => {
    renderPanel(detail({}), () => {}, true);
    expect(screen.getByTestId("buyer-trade-url-input")).toBeDisabled();
  });
});
