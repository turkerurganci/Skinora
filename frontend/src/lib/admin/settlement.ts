import { ApiError } from "@/lib/api/client";
import type { AdminTransactionDetail } from "@/lib/api/admin";
import { hasPermission } from "@/lib/auth/roles";

/**
 * T172l — client-side rules for the AD32 "close in the seller's favour" button
 * on the S16 admin transaction detail (07 §9.22b).
 */

/** AD32 `reason` floor (07 §9.22b, same as AD19). */
export const CLEAR_SETTLEMENT_REASON_MIN = 10;

/** The permission AD32's policy requires (`Permission:MANAGE_DISPUTES`). */
export const CLEAR_SETTLEMENT_PERMISSION = "MANAGE_DISPUTES";

/**
 * Show the button? Two independent conditions, both required:
 *  - the server says AD32 would accept now (`adminActions.canClearSettlement`,
 *    the same predicate AD32 runs — status ITEM_DELIVERED, no hold, no active
 *    dispute, escalated, neither verified nor reversed);
 *  - the caller holds MANAGE_DISPUTES (super_admin always does).
 *
 * Not a security boundary — the endpoint re-checks both. Hiding where the
 * server would refuse only spares the admin a dead click.
 */
export function canShowClearSettlement(
  tx: Pick<AdminTransactionDetail, "adminActions">,
  role: string | null | undefined,
  permissions: readonly string[] | null | undefined,
): boolean {
  return (
    tx.adminActions.canClearSettlement === true &&
    hasPermission(role, permissions, CLEAR_SETTLEMENT_PERMISSION)
  );
}

/**
 * Why an open escalation cannot be closed from here right now — shown in place
 * of the button so the admin knows what to do instead. `null` when there is no
 * open escalation or the button is shown.
 */
export type ClearSettlementBlocker = "hold" | "dispute" | "permission";

export function clearSettlementBlocker(
  tx: Pick<AdminTransactionDetail, "adminActions" | "isOnHold" | "settlement">,
  role: string | null | undefined,
  permissions: readonly string[] | null | undefined,
): ClearSettlementBlocker | null {
  if (!tx.settlement?.awaitingAdmin) return null;
  if (tx.isOnHold) return "hold";
  if (tx.adminActions.canClearSettlement !== true) {
    // The only other AD32 refusals on an open escalation are hold (above) and
    // an active dispute.
    return "dispute";
  }
  if (!hasPermission(role, permissions, CLEAR_SETTLEMENT_PERMISSION)) return "permission";
  return null;
}

/**
 * T172l (S4-3) — is the signed-in admin the seller or the buyer of this
 * transaction? Then closing the settlement is a decision in their own favour
 * (or against their own refund); the dialog warns. An interim measure until
 * the separation-of-duties decision (backlog `AdminCanClearOwnSettlement`) —
 * the button still works. Compared by Steam ID, the identity both the party
 * view and `/auth/me` carry.
 */
export function isOwnTransaction(
  tx: Pick<AdminTransactionDetail, "seller" | "buyer">,
  meSteamId: string | null | undefined,
): boolean {
  if (!meSteamId) return false;
  return tx.seller?.steamId === meSteamId || tx.buyer?.steamId === meSteamId;
}

/** i18n key under `adminTransactions.settlement.errors`. */
export type ClearSettlementErrorKey =
  | "NOT_FOUND"
  | "NOT_ESCALATED"
  | "ALREADY_RESOLVED"
  | "STATE_CONFLICT"
  | "CHANGED_MEANWHILE"
  | "VALIDATION"
  | "FORBIDDEN"
  | "GENERIC";

/**
 * Map an AD32 failure to a message key (07 §9.22b "Hatalar"): 404 not found,
 * 422 not escalated / already resolved, 409 state conflict (status changed,
 * hold or dispute) or 409 `TRANSACTION_CHANGED_CONCURRENTLY` (the row changed
 * between the server's checks and its write — nothing was written), 400
 * validation, 403 no permission. Anything else — network drop, 5xx, rate
 * limit — is the generic message.
 */
export function clearSettlementErrorKey(error: unknown): ClearSettlementErrorKey {
  if (!(error instanceof ApiError)) return "GENERIC";
  switch (error.status) {
    case 404:
      return "NOT_FOUND";
    case 422:
      if (error.code === "SETTLEMENT_NOT_ESCALATED") return "NOT_ESCALATED";
      if (error.code === "SETTLEMENT_ALREADY_RESOLVED") return "ALREADY_RESOLVED";
      return "GENERIC";
    case 409:
      if (error.code === "TRANSACTION_CHANGED_CONCURRENTLY") return "CHANGED_MEANWHILE";
      return "STATE_CONFLICT";
    case 400:
      return "VALIDATION";
    case 403:
      return "FORBIDDEN";
    default:
      return "GENERIC";
  }
}
