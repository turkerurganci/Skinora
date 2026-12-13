import { describe, it, expect, vi, afterEach, beforeEach } from "vitest";
import { useState } from "react";
import { cleanup, fireEvent, screen, waitFor, within } from "@testing-library/react";
import { ApiError } from "@/lib/api/client";
import type {
  AdminTransactionDetail,
  AdminTransactionListItem,
  AdminTxSettlement,
} from "@/lib/api/admin";
import {
  canShowClearSettlement,
  clearSettlementBlocker,
  clearSettlementErrorKey,
  isOwnTransaction,
} from "@/lib/admin/settlement";
import { StablecoinType, TransactionStatus } from "@/types/enums";
import { TransactionDetailView } from "./TransactionDetailView";
import { TransactionListTable } from "./TransactionListTable";
import { renderWithProviders } from "./walletTestUtils";

/**
 * T172l — the AD32 "close in the seller's favour" button on the S16 admin
 * detail. What must hold: the button appears exactly where AD32 would accept
 * (the server's `canClearSettlement`) AND the caller holds MANAGE_DISPUTES; the
 * dialog says what happens and refuses a reason under 10 characters; every
 * AD32 failure becomes a specific message; the settlement section shows what
 * the admin needs to decide; the list marks the rows waiting for a decision.
 */

const mocks = vi.hoisted(() => ({
  clearSettlement: vi.fn(),
  me: {
    current: null as null | {
      id: string;
      steamId?: string;
      role: string;
      permissions: string[];
    },
  },
}));

vi.mock("@/lib/api/admin", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@/lib/api/admin")>()),
  clearSettlement: mocks.clearSettlement,
}));
vi.mock("@/lib/api/auth", () => ({
  // A never-settling promise models "me still loading".
  getMe: vi.fn(() =>
    mocks.me.current ? Promise.resolve(mocks.me.current) : new Promise(() => {}),
  ),
}));

const MANAGER = {
  id: "admin-1",
  role: "admin",
  permissions: ["VIEW_TRANSACTIONS", "MANAGE_DISPUTES"],
};
const VIEWER = { id: "admin-2", role: "admin", permissions: ["VIEW_TRANSACTIONS"] };
const SUPER = { id: "admin-3", role: "super_admin", permissions: [] };

beforeEach(() => {
  mocks.me.current = MANAGER;
});

afterEach(() => {
  cleanup();
  vi.clearAllMocks();
});

const party = { steamId: "7656", displayName: "Seller", avatarUrl: null };

function settlement(overrides: Partial<AdminTxSettlement> = {}): AdminTxSettlement {
  return {
    payoutEligibleAt: "2026-12-12T10:00:00Z",
    escalatedAt: "2026-12-13T09:00:00Z",
    escalationReason: "SETTLEMENT_AMBIGUOUS_DEPARTURE",
    escalationDetail: "item left the buyer; not with the seller",
    escalationDetailReason: "SETTLEMENT_AMBIGUOUS_DEPARTURE",
    verifiedAt: null,
    clearedByAdmin: null,
    deliveryReversedAt: null,
    awaitingAdmin: true,
    ...overrides,
  };
}

function detail(overrides: Partial<AdminTransactionDetail> = {}): AdminTransactionDetail {
  return {
    id: "56340d46-0000-0000-0000-000000000018",
    status: TransactionStatus.ITEM_DELIVERED,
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
    seller: party,
    buyer: null,
    createdAt: "2026-12-05T10:00:00Z",
    acceptedAt: null,
    paymentReceivedAt: null,
    itemDeliveredAt: null,
    completedAt: null,
    cancelledAt: null,
    cancelReason: null,
    isOnHold: false,
    emergencyHoldAt: null,
    emergencyHoldReason: null,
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
      canClearSettlement: true,
    },
    settlement: settlement(),
    ...overrides,
  };
}

const BUTTON = "Close in seller's favour";

function renderDetail(tx: AdminTransactionDetail, onRefetch = vi.fn()) {
  renderWithProviders(<TransactionDetailView transaction={tx} onRefetch={onRefetch} />);
  return onRefetch;
}

// ── Visibility table ──────────────────────────────────────────────────────

describe("canShowClearSettlement — server rule × permission", () => {
  const rows: Array<[string, boolean, string | null, string[], boolean]> = [
    ["clearable, MANAGE_DISPUTES", true, "admin", ["MANAGE_DISPUTES"], true],
    ["clearable, super_admin (no claims)", true, "super_admin", [], true],
    ["clearable, no MANAGE_DISPUTES", true, "admin", ["VIEW_TRANSACTIONS"], false],
    ["clearable, not an admin", true, "user", ["MANAGE_DISPUTES"], false],
    ["clearable, me unknown", true, null, [], false],
    ["server refuses (hold/dispute/state)", false, "admin", ["MANAGE_DISPUTES"], false],
    ["server refuses, super_admin", false, "super_admin", [], false],
  ];
  it.each(rows)("%s", (_name, canClear, role, permissions, expected) => {
    const tx = detail({
      adminActions: { ...detail().adminActions, canClearSettlement: canClear },
    });
    expect(canShowClearSettlement(tx, role, permissions)).toBe(expected);
  });

  it("an older backend without the flag never shows the button", () => {
    const tx = detail({
      adminActions: { canApproveFlag: false, canRejectFlag: false, canCancel: false },
    });
    expect(canShowClearSettlement(tx, "super_admin", [])).toBe(false);
  });
});

describe("clearSettlementBlocker — why an open escalation has no button", () => {
  it.each<[string, Partial<AdminTransactionDetail>, string, string[], string | null]>([
    ["clearable + permission", {}, "admin", ["MANAGE_DISPUTES"], null],
    [
      "held",
      {
        isOnHold: true,
        adminActions: {
          canApproveFlag: false,
          canRejectFlag: false,
          canCancel: false,
          canClearSettlement: false,
        },
      },
      "admin",
      ["MANAGE_DISPUTES"],
      "hold",
    ],
    [
      "active dispute",
      {
        adminActions: {
          canApproveFlag: false,
          canRejectFlag: false,
          canCancel: false,
          canClearSettlement: false,
        },
      },
      "admin",
      ["MANAGE_DISPUTES"],
      "dispute",
    ],
    ["no permission", {}, "admin", ["VIEW_TRANSACTIONS"], "permission"],
    [
      "nothing awaiting",
      { settlement: settlement({ awaitingAdmin: false, verifiedAt: "2026-12-13T10:00:00Z" }) },
      "admin",
      [],
      null,
    ],
    ["no settlement section", { settlement: null }, "admin", [], null],
  ])("%s", (_name, overrides, role, permissions, expected) => {
    expect(clearSettlementBlocker(detail(overrides), role, permissions)).toBe(expected);
  });
});

describe("TransactionDetailView — the button", () => {
  it("shows for a clearable escalation and an admin with MANAGE_DISPUTES", async () => {
    renderDetail(detail());
    expect(await screen.findByRole("button", { name: BUTTON })).toBeInTheDocument();
    expect(screen.queryByTestId("settlement-blocker")).toBeNull();
  });

  it("shows for super_admin, whose permission list is empty", async () => {
    mocks.me.current = SUPER;
    renderDetail(detail());
    expect(await screen.findByRole("button", { name: BUTTON })).toBeInTheDocument();
  });

  it("is absent without MANAGE_DISPUTES and says why", async () => {
    mocks.me.current = VIEWER;
    renderDetail(detail());
    expect(await screen.findByTestId("settlement-blocker")).toHaveTextContent(
      "Closing in the seller's favour requires the MANAGE_DISPUTES permission.",
    );
    expect(screen.queryByRole("button", { name: BUTTON })).toBeNull();
  });

  it("is absent under emergency hold and points at releasing it", async () => {
    renderDetail(
      detail({
        isOnHold: true,
        emergencyHoldAt: "2026-12-13T09:00:00Z",
        emergencyHoldReason: "manual",
        adminActions: { ...detail().adminActions, canClearSettlement: false },
      }),
    );
    expect(await screen.findByTestId("settlement-blocker")).toHaveTextContent(
      "under emergency hold",
    );
    expect(screen.queryByRole("button", { name: BUTTON })).toBeNull();
  });

  it("is absent with an active dispute and points at the Disputes screen", async () => {
    renderDetail(detail({ adminActions: { ...detail().adminActions, canClearSettlement: false } }));
    expect(await screen.findByTestId("settlement-blocker")).toHaveTextContent("A dispute is open");
    expect(screen.queryByRole("button", { name: BUTTON })).toBeNull();
  });

  it("is absent while the caller is still loading", () => {
    mocks.me.current = null;
    renderDetail(detail());
    expect(screen.queryByRole("button", { name: BUTTON })).toBeNull();
    expect(screen.queryByTestId("settlement-blocker")).toBeNull();
  });

  it("is absent once the settlement is closed", async () => {
    renderDetail(
      detail({
        adminActions: { ...detail().adminActions, canClearSettlement: false },
        settlement: settlement({ awaitingAdmin: false, verifiedAt: "2026-12-13T10:00:00Z" }),
      }),
    );
    await screen.findByTestId("settlement-panel");
    expect(screen.queryByRole("button", { name: BUTTON })).toBeNull();
    expect(screen.queryByTestId("settlement-blocker")).toBeNull();
  });
});

// ── Dialog ────────────────────────────────────────────────────────────────

async function openDialog() {
  fireEvent.click(await screen.findByRole("button", { name: BUTTON }));
  return screen.getByRole("dialog", { hidden: true });
}

describe("TransactionDetailView — the dialog", () => {
  it("states the effect and refuses a reason under 10 characters", async () => {
    renderDetail(detail());
    const dialog = await openDialog();

    const effect = within(dialog).getByTestId("clear-settlement-effect");
    expect(effect).toHaveTextContent("the seller's payout is queued");
    expect(effect).toHaveTextContent("Money leaves only when the outgoing payment is approved");
    expect(effect).toHaveTextContent("goes through a dispute opened by the buyer");

    const field = within(dialog).getByRole("textbox", { hidden: true });
    const confirm = within(dialog).getByRole("button", { name: BUTTON, hidden: true });
    fireEvent.change(field, { target: { value: "  too short " } });
    expect(confirm).toBeDisabled();
    fireEvent.submit(confirm.closest("form")!);
    expect(mocks.clearSettlement).not.toHaveBeenCalled();
  });

  it("sends the trimmed reason, closes, refreshes and confirms on success", async () => {
    mocks.clearSettlement.mockResolvedValue({
      status: TransactionStatus.ITEM_DELIVERED,
      settlementVerifiedAt: "2026-12-13T12:00:00Z",
      escalationReason: "SETTLEMENT_AMBIGUOUS_DEPARTURE",
    });
    const tx = detail();
    const onRefetch = renderDetail(tx);
    const dialog = await openDialog();

    fireEvent.change(within(dialog).getByRole("textbox", { hidden: true }), {
      target: { value: "  Buyer confirmed, Steam history clean  " },
    });
    fireEvent.click(within(dialog).getByRole("button", { name: BUTTON, hidden: true }));

    await waitFor(() =>
      expect(mocks.clearSettlement).toHaveBeenCalledWith(
        tx.id,
        "Buyer confirmed, Steam history clean",
      ),
    );
    expect(
      await screen.findByText(
        "Settlement closed in the seller's favour; the payout will be queued.",
      ),
    ).toBeInTheDocument();
    expect(onRefetch).toHaveBeenCalled();
  });
});

// ── Error mapping ─────────────────────────────────────────────────────────

function apiError(status: number, code: string) {
  return new ApiError({ code, message: "raw", details: null }, "trace", status);
}

describe("clearSettlementErrorKey — AD32 failures (07 §9.22b)", () => {
  it.each<[string, unknown, string]>([
    ["404", apiError(404, "TRANSACTION_NOT_FOUND"), "NOT_FOUND"],
    ["422 not escalated", apiError(422, "SETTLEMENT_NOT_ESCALATED"), "NOT_ESCALATED"],
    ["422 already resolved", apiError(422, "SETTLEMENT_ALREADY_RESOLVED"), "ALREADY_RESOLVED"],
    ["422 unknown code", apiError(422, "SOMETHING_ELSE"), "GENERIC"],
    ["409", apiError(409, "INVALID_STATE_TRANSITION"), "STATE_CONFLICT"],
    [
      "409 changed meanwhile",
      apiError(409, "TRANSACTION_CHANGED_CONCURRENTLY"),
      "CHANGED_MEANWHILE",
    ],
    ["400", apiError(400, "VALIDATION_ERROR"), "VALIDATION"],
    ["403", apiError(403, "FORBIDDEN"), "FORBIDDEN"],
    ["500", apiError(500, "INTERNAL"), "GENERIC"],
    ["network", new TypeError("fetch failed"), "GENERIC"],
  ])("%s", (_name, error, expected) => {
    expect(clearSettlementErrorKey(error)).toBe(expected);
  });
});

describe("TransactionDetailView — a refused close", () => {
  it.each<[number, string, string]>([
    [409, "INVALID_STATE_TRANSITION", "The transaction changed:"],
    [409, "TRANSACTION_CHANGED_CONCURRENTLY", "changed meanwhile"],
    [422, "SETTLEMENT_ALREADY_RESOLVED", "The settlement is already resolved."],
    [422, "SETTLEMENT_NOT_ESCALATED", "only an escalated settlement can be closed"],
    [404, "TRANSACTION_NOT_FOUND", "Transaction not found."],
  ])(
    "%i %s shows its own message in the dialog and refreshes the detail",
    async (status, code, text) => {
      mocks.clearSettlement.mockRejectedValue(apiError(status, code));
      const onRefetch = renderDetail(detail());
      const dialog = await openDialog();

      fireEvent.change(within(dialog).getByRole("textbox", { hidden: true }), {
        target: { value: "Buyer confirmed receipt" },
      });
      fireEvent.click(within(dialog).getByRole("button", { name: BUTTON, hidden: true }));

      const alert = await within(dialog).findByTestId("clear-settlement-error");
      expect(alert).toHaveTextContent(text);
      expect(onRefetch).toHaveBeenCalled();
      // The generic "action failed" line is not used for AD32.
      expect(screen.queryByText("The action could not be completed. Please try again.")).toBeNull();
    },
  );
});

// S4-5 — the refreshed detail behind an open dialog decides whether the
// confirm button may still be pressed. The harness models AD7's refetch: the
// view's onRefetch swaps in what the server now says.
function RefetchHarness({
  initial,
  refreshed,
}: {
  initial: AdminTransactionDetail;
  refreshed: AdminTransactionDetail;
}) {
  const [tx, setTx] = useState(initial);
  return <TransactionDetailView transaction={tx} onRefetch={() => setTx(refreshed)} />;
}

describe("TransactionDetailView — the dialog after a refused close (S4-5)", () => {
  async function refuse(refreshed: AdminTransactionDetail, status: number, code: string) {
    mocks.clearSettlement.mockRejectedValue(apiError(status, code));
    renderWithProviders(<RefetchHarness initial={detail()} refreshed={refreshed} />);
    const dialog = await openDialog();
    fireEvent.change(within(dialog).getByRole("textbox", { hidden: true }), {
      target: { value: "Buyer confirmed receipt" },
    });
    fireEvent.click(within(dialog).getByRole("button", { name: BUTTON, hidden: true }));
    await within(dialog).findByTestId("clear-settlement-error");
    return dialog;
  }

  it.each<[number, string]>([
    [422, "SETTLEMENT_ALREADY_RESOLVED"],
    [409, "TRANSACTION_CHANGED_CONCURRENTLY"],
  ])(
    "%i %s: the refreshed detail no longer allows it — confirm goes dead and says so",
    async (status, code) => {
      const dialog = await refuse(
        detail({
          adminActions: { ...detail().adminActions, canClearSettlement: false },
          settlement: settlement({ awaitingAdmin: false, verifiedAt: "2026-12-13T10:00:00Z" }),
        }),
        status,
        code,
      );

      const confirm = within(dialog).getByRole("button", { name: BUTTON, hidden: true });
      await waitFor(() => expect(confirm).toBeDisabled());
      expect(within(dialog).getByTestId("clear-settlement-no-longer")).toHaveTextContent(
        "can no longer be closed with this button",
      );
      fireEvent.submit(confirm.closest("form")!);
      expect(mocks.clearSettlement).toHaveBeenCalledTimes(1);
    },
  );

  it("the refreshed detail still allows it: confirm stays usable", async () => {
    const dialog = await refuse(detail(), 409, "TRANSACTION_CHANGED_CONCURRENTLY");

    const confirm = within(dialog).getByRole("button", { name: BUTTON, hidden: true });
    expect(confirm).toBeEnabled();
    expect(within(dialog).queryByTestId("clear-settlement-no-longer")).toBeNull();
  });
});

// ── S4-3 own transaction warning ──────────────────────────────────────────

describe("isOwnTransaction — is the admin a party?", () => {
  const buyer = { steamId: "9999", displayName: "Buyer", avatarUrl: null };
  it.each<[string, string | undefined, boolean]>([
    ["seller", "7656", true],
    ["buyer", "9999", true],
    ["neither", "1234", false],
    ["me not loaded", undefined, false],
  ])("%s", (_name, steamId, expected) => {
    expect(isOwnTransaction(detail({ buyer }), steamId)).toBe(expected);
  });

  it("a transaction without a buyer never matches an empty id", () => {
    expect(isOwnTransaction(detail({ buyer: null }), "")).toBe(false);
  });
});

describe("TransactionDetailView — own transaction warning (S4-3)", () => {
  const OWN = "you are a party to this transaction";

  it("warns when the admin is the seller, and the button still works", async () => {
    mocks.me.current = { ...MANAGER, steamId: party.steamId };
    mocks.clearSettlement.mockResolvedValue({
      status: TransactionStatus.ITEM_DELIVERED,
      settlementVerifiedAt: "2026-12-13T12:00:00Z",
      escalationReason: "SETTLEMENT_AMBIGUOUS_DEPARTURE",
    });
    renderDetail(detail());
    const dialog = await openDialog();

    expect(within(dialog).getByTestId("clear-settlement-own-warning")).toHaveTextContent(OWN);
    fireEvent.change(within(dialog).getByRole("textbox", { hidden: true }), {
      target: { value: "Buyer confirmed receipt" },
    });
    fireEvent.click(within(dialog).getByRole("button", { name: BUTTON, hidden: true }));
    await waitFor(() => expect(mocks.clearSettlement).toHaveBeenCalled());
  });

  it("warns when the admin is the buyer", async () => {
    mocks.me.current = { ...MANAGER, steamId: "9999" };
    renderDetail(detail({ buyer: { steamId: "9999", displayName: "Buyer", avatarUrl: null } }));
    const dialog = await openDialog();
    expect(within(dialog).getByTestId("clear-settlement-own-warning")).toHaveTextContent(OWN);
  });

  it("stays silent for an unrelated admin", async () => {
    mocks.me.current = { ...MANAGER, steamId: "1234" };
    renderDetail(detail());
    const dialog = await openDialog();
    expect(within(dialog).queryByTestId("clear-settlement-own-warning")).toBeNull();
  });
});

// ── AD7 settlement section ────────────────────────────────────────────────

describe("SettlementPanel — what the admin decides with", () => {
  it("shows the localized code, its meaning and the check's own record", async () => {
    renderDetail(detail());
    const panel = await screen.findByTestId("settlement-panel");
    expect(panel).toHaveTextContent("Item left the buyer, not back with the seller");
    expect(panel).toHaveTextContent("passing it on is the likely explanation");
    expect(within(panel).getByTestId("settlement-detail")).toHaveTextContent(
      "item left the buyer; not with the seller",
    );
    expect(within(panel).getByTestId("settlement-awaiting-badge")).toBeInTheDocument();
    expect(panel).toHaveTextContent("Not verified yet");
  });

  it("says when the record belongs to an earlier, weaker finding", async () => {
    renderDetail(
      detail({ settlement: settlement({ escalationDetailReason: "SETTLEMENT_UNREADABLE" }) }),
    );
    expect(await screen.findByTestId("settlement-panel")).toHaveTextContent(
      "This record belongs to the first finding (Inventory unreadable)",
    );
  });

  it("says the record is gone after retention", async () => {
    renderDetail(
      detail({ settlement: settlement({ escalationDetail: null, escalationDetailReason: null }) }),
    );
    expect(await screen.findByTestId("settlement-panel")).toHaveTextContent(
      "The check's record is no longer kept",
    );
  });

  it("names the admin who closed it", async () => {
    renderDetail(
      detail({
        adminActions: { ...detail().adminActions, canClearSettlement: false },
        settlement: settlement({
          awaitingAdmin: false,
          verifiedAt: "2026-12-13T10:00:00Z",
          clearedByAdmin: { id: "a1", displayName: "Owner Admin", steamId: "76561198000000099" },
        }),
      }),
    );
    const panel = await screen.findByTestId("settlement-panel");
    expect(panel).toHaveTextContent("Closed by");
    expect(panel).toHaveTextContent("Owner Admin");
    expect(panel).toHaveTextContent("76561198000000099");
  });

  it("credits the automatic check when no admin closed it", async () => {
    renderDetail(
      detail({
        adminActions: { ...detail().adminActions, canClearSettlement: false },
        settlement: settlement({
          escalatedAt: null,
          escalationReason: null,
          escalationDetail: null,
          escalationDetailReason: null,
          awaitingAdmin: false,
          verifiedAt: "2026-12-13T10:00:00Z",
        }),
      }),
    );
    const panel = await screen.findByTestId("settlement-panel");
    expect(panel).toHaveTextContent("Not escalated");
    expect(panel).toHaveTextContent("Automatic check");
  });

  it("shows an unmapped code as itself", async () => {
    renderDetail(detail({ settlement: settlement({ escalationReason: "SETTLEMENT_NEW_CODE" }) }));
    expect(await screen.findByTestId("settlement-panel")).toHaveTextContent(
      "Unknown reason (SETTLEMENT_NEW_CODE)",
    );
  });

  it("is absent before the settlement window", () => {
    renderDetail(
      detail({
        status: TransactionStatus.PAYMENT_RECEIVED,
        adminActions: { ...detail().adminActions, canClearSettlement: false },
        settlement: null,
      }),
    );
    expect(screen.queryByTestId("settlement-panel")).toBeNull();
  });
});

// ── AD6 list ──────────────────────────────────────────────────────────────

function row(id: string, awaiting: boolean | undefined): AdminTransactionListItem {
  return {
    id,
    itemName: `Item ${id}`,
    itemImageUrl: null,
    price: 10,
    stablecoin: StablecoinType.USDT,
    network: null,
    status: TransactionStatus.ITEM_DELIVERED,
    seller: party,
    buyer: null,
    createdAt: "2026-12-01T10:00:00Z",
    completedAt: null,
    cancelledAt: null,
    settlementAwaitingAdmin: awaiting,
  };
}

describe("TransactionListTable — awaiting-decision badge", () => {
  it("marks only the rows the server flags", () => {
    renderWithProviders(
      <TransactionListTable
        transactions={[
          row("aaaaaaaa-1", true),
          row("bbbbbbbb-2", false),
          row("cccccccc-3", undefined),
        ]}
      />,
    );
    const rows = within(screen.getByRole("table")).getAllByRole("row").slice(1);
    expect(within(rows[0]).getByText("Awaiting decision")).toBeInTheDocument();
    expect(within(rows[1]).queryByText("Awaiting decision")).toBeNull();
    expect(within(rows[2]).queryByText("Awaiting decision")).toBeNull();
  });
});
