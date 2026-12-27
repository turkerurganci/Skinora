import { describe, it, expect, vi, afterEach } from "vitest";
import { cleanup, fireEvent, screen, waitFor } from "@testing-library/react";
import { ApiError } from "@/lib/api/client";
import type { AdminDisputeListItem } from "@/lib/api/admin";
import { DisputeStatus, DisputeType, TransactionStatus } from "@/types/enums";
import { DisputeResolveModal } from "./DisputeResolveModal";
import { renderWithProviders } from "./walletTestUtils";

/**
 * T172t — a buyer-favour ruling is refused while the seller's payout may
 * already be on chain (07 §9.30 AD29). ⚠ PARA: the admin must read why, not a
 * generic failure they would simply retry.
 */

const api = vi.hoisted(() => ({
  getAdminDispute: vi.fn(),
  resolveAdminDispute: vi.fn(),
}));
vi.mock("@/lib/api/admin", () => api);

afterEach(() => {
  cleanup();
  vi.clearAllMocks();
});

const dispute = {
  id: "d-1",
  transactionId: "tx-1",
  type: DisputeType.DELIVERY,
  status: DisputeStatus.ESCALATED,
  itemName: "AK-47 | Redline",
  transactionStatus: TransactionStatus.ITEM_DELIVERED,
  openedBy: { steamId: "1", displayName: "Buyer" },
  createdAt: "2026-12-27T10:00:00Z",
} as unknown as AdminDisputeListItem;

async function ruleForBuyer(code: string) {
  api.getAdminDispute.mockResolvedValue({
    buyerFavorRequiresOverride: false,
    transaction: { itemName: "AK-47 | Redline" },
  });
  api.resolveAdminDispute.mockRejectedValue(
    new ApiError({ code, message: "raw", details: null }, "trace", 409),
  );
  const onClose = vi.fn();
  renderWithProviders(<DisputeResolveModal dispute={dispute} onClose={onClose} />);

  const submit = screen.getByRole("button", { name: "Resolve" });
  await waitFor(() => expect(submit).toBeEnabled());
  fireEvent.click(screen.getAllByRole("radio")[1]);
  fireEvent.change(screen.getByRole("textbox"), { target: { value: "note" } });
  fireEvent.click(submit);
  return { alert: await screen.findByRole("alert"), onClose };
}

describe("DisputeResolveModal refusals", () => {
  it.each([
    ["PAYOUT_MAY_HAVE_LEFT", "The seller payout was sent or may have been sent"],
    ["OUTBOUND_DISPATCH_PAUSED", "Outgoing payments are paused"],
    ["TRANSACTION_CHANGED_CONCURRENTLY", "the ruling was not saved"],
    ["SOMETHING_ELSE", "Failed to resolve the dispute."],
  ])("%s is explained and the modal stays open", async (code, text) => {
    const { alert, onClose } = await ruleForBuyer(code);

    expect(alert).toHaveTextContent(text);
    expect(onClose).not.toHaveBeenCalled();
  });
});
