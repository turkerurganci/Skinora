"use client";

import { useTranslations } from "next-intl";
import type { PanelRole } from "./helpers";

export interface InventoryHiddenNoticeProps {
  role: PanelRole;
}

/**
 * 04 §7.3 ACCEPTED note + 03 §2.3 step 3 / §3.5 note — the buyer's PUBLIC Steam
 * inventory could not be read when the seller confirmed readiness, so the old
 * count route of 02 §9.2 is closed for this transaction.
 *
 * T172m — since T172g delivery is verified from the buyer's trade-offer list
 * (read through the trade link, separate from the public inventory; confirm-ready
 * refuses to proceed when that list cannot be read), so a private inventory no
 * longer means "cannot verify". The text says what the code does: we track the
 * delivery through that list, and "Teslim Aldım" is the fallback when the item
 * arrived but the page still waits. Behaviour (when it renders) is unchanged.
 *
 * Rendered from the detail envelope's `buyerInventoryVisible === false`
 * (07 §7.5), NOT from the one-shot confirm-ready reply, for two reasons that
 * both matter:
 *   • The condition is standing, not momentary — it holds until delivery — so a
 *     message that vanishes on the next reload would under-report it.
 *   • The fallback it points at is the BUYER's: if the trade-offer list cannot
 *     be read either, their own "Teslim Aldım" is what records the delivery
 *     before the delivery timeout. The buyer never sees the seller's
 *     confirm-ready reply.
 *
 * Strict `=== false` at the call site: `undefined` means the read has not
 * happened yet (before the seller confirms), which is not the same claim.
 */
export function InventoryHiddenNotice({ role }: InventoryHiddenNoticeProps) {
  const t = useTranslations("transactionDetail.actions.inventoryHidden");
  return (
    <p
      className="rounded-[var(--radius-control)] border border-warning/30 bg-warning-soft p-3 text-sm text-warning-text"
      role="status"
      data-testid={`inventory-hidden-${role}`}
    >
      {t(role)}
    </p>
  );
}
