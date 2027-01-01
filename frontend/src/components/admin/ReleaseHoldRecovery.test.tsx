import { describe, it, expect, vi, afterEach } from "vitest";
import { cleanup, fireEvent, screen, within } from "@testing-library/react";
import { ApiError } from "@/lib/api/client";
import type { AdminTransactionDetail } from "@/lib/api/admin";
import { StablecoinType, TransactionStatus } from "@/types/enums";
import { TransactionDetailView } from "./TransactionDetailView";
import { renderWithProviders } from "./walletTestUtils";

/**
 * T226 — while the time the platform was down is still being given back, the
 * server refuses to end a hold (07 §9.22, 503 RESTART_RECOVERY_PENDING). The
 * admin reads why and that trying again helps; any other failure keeps the
 * general message.
 */

const mocks = vi.hoisted(() => ({ releaseEmergencyHold: vi.fn() }));

vi.mock("@/lib/api/admin", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@/lib/api/admin")>()),
  releaseEmergencyHold: mocks.releaseEmergencyHold,
}));
vi.mock("@/lib/api/auth", () => ({
  getMe: vi.fn(() => Promise.resolve({ id: "admin-1", role: "super_admin", permissions: [] })),
}));

afterEach(() => {
  cleanup();
  vi.clearAllMocks();
});

const heldTransaction: AdminTransactionDetail = {
  id: "56340d46-0000-0000-0000-000000000226",
  status: TransactionStatus.ACCEPTED,
  itemName: "Tec-9",
  itemImageUrl: null,
  itemExterior: null,
  itemInspectLink: null,
  price: 50,
  stablecoin: StablecoinType.USDT,
  network: null,
  commissionRate: 0.02,
  commissionAmount: 1,
  totalAmount: 51.77,
  paymentTimeoutMinutes: 60,
  seller: { steamId: "7656", displayName: "Seller", avatarUrl: null },
  buyer: null,
  createdAt: "2026-12-05T10:00:00Z",
  acceptedAt: null,
  paymentReceivedAt: null,
  itemDeliveredAt: null,
  completedAt: null,
  cancelledAt: null,
  cancelReason: null,
  isOnHold: true,
  emergencyHoldAt: "2026-12-05T11:00:00Z",
  emergencyHoldReason: "manual",
  statusHistory: [],
  paymentDetail: null,
  sellerPayoutDetail: null,
  refundDetail: null,
  notificationHistory: [],
  disputeHistory: [],
  flagHistory: [],
  adminActions: {
    canApproveFlag: false,
    canRejectFlag: false,
    canCancel: false,
    canClearSettlement: false,
  },
  settlement: null,
};

const GENERAL = "The action could not be completed. Please try again.";
const RECOVERY = /lost time is still being added back.*the hold stands; try again/;

async function releaseFailingWith(status: number, code: string) {
  mocks.releaseEmergencyHold.mockRejectedValue(
    new ApiError({ code, message: code, details: null }, "trace", status),
  );
  const onRefetch = vi.fn();
  renderWithProviders(
    <TransactionDetailView transaction={heldTransaction} onRefetch={onRefetch} />,
  );
  fireEvent.click(await screen.findByRole("button", { name: /Continue/ }));
  const dialog = screen.getByRole("dialog", { hidden: true });
  const note = within(dialog).getByRole("textbox", { hidden: true });
  fireEvent.change(note, { target: { value: "checked with the seller" } });
  fireEvent.submit(note.closest("form")!);
  return onRefetch;
}

describe("TransactionDetailView — ending a hold right after a restart", () => {
  it("says why the hold stands and to try again", async () => {
    const onRefetch = await releaseFailingWith(503, "RESTART_RECOVERY_PENDING");

    expect(await screen.findByText(RECOVERY)).toBeInTheDocument();
    expect(screen.queryByText(GENERAL)).toBeNull();
    expect(onRefetch).not.toHaveBeenCalled();
  });

  it("keeps the general message for any other failure", async () => {
    await releaseFailingWith(503, "SERVICE_UNAVAILABLE");

    expect(await screen.findByText(GENERAL)).toBeInTheDocument();
    expect(screen.queryByText(RECOVERY)).toBeNull();
  });
});
