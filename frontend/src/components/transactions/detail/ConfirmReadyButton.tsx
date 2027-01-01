"use client";

import { useState } from "react";
import { useTranslations } from "next-intl";
import { ApiError } from "@/lib/api/client";
import { confirmReady } from "@/lib/api/transactions";
import { tDynamic } from "@/lib/i18n/dynamicKey";

export interface ConfirmReadyButtonProps {
  transactionId: string;
  /** Server-derived `availableActions.canConfirmReady` (07 §7.5). */
  canConfirmReady: boolean;
  isSuspended: boolean;
  onConfirmed: () => void;
}

/**
 * 04 §7.3 ACCEPTED × satıcı — **[Göndermeye Hazırım]**.
 *
 * The seller asserts the sale can still happen; the platform then runs the
 * three 03 §2.3 checks itself (item still in the inventory and tradeable, the
 * buyer's Mobile Authenticator still active, the buyer's delivery baseline).
 * Nothing is submitted, so this is a button rather than a form — the whole
 * point of the step is that the *platform* verifies, not the seller.
 *
 * Failure copy is per error code because the codes prescribe different actions
 * (07 §7.6a):
 *   • ITEM_NO_LONGER_AVAILABLE — a positive finding: the item really is gone or
 *     untradeable. Paired with the cancel hint 04 §7.3 asks for.
 *   • INVENTORY_PRIVATE — an absence of information about the SELLER's own
 *     profile. The instruction is "open your profile", not "find your item".
 *   • INVENTORY_NOT_FOUND — Steam's 401: the account has no CS2 inventory.
 *     Permanent, so not a retry either (P2P-InventoryUnauthorizedMapping).
 *   • BUYER_MOBILE_AUTHENTICATOR_INACTIVE — the fix belongs to the other party,
 *     so the message must not read as "enable your authenticator".
 *   • INVENTORY_INCOMPLETE — Steam leaves items out of the seller's own list
 *     (T228); retryable, but not an outage.
 *   • STEAM_UNAVAILABLE — retryable; everything else here is not.
 *
 * On success the caller refetches. The "buyer's inventory is hidden" warning is
 * deliberately NOT raised here: it is a standing condition for the rest of the
 * transaction, so it is read off the detail envelope's `buyerInventoryVisible`
 * (07 §7.5) in the states that follow — where a reload keeps it and where the
 * buyer, who carries the resulting obligation, can see it too.
 */
export function ConfirmReadyButton({
  transactionId,
  canConfirmReady,
  isSuspended,
  onConfirmed,
}: ConfirmReadyButtonProps) {
  const t = useTranslations("transactionDetail.actions.accepted.seller");
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [errorCode, setErrorCode] = useState<string | null>(null);

  const disabled = !canConfirmReady || isSuspended || submitting;

  async function handleClick() {
    if (disabled) return;
    setSubmitting(true);
    setError(null);
    setErrorCode(null);
    try {
      await confirmReady(transactionId);
      onConfirmed();
    } catch (err) {
      if (err instanceof ApiError) {
        const code = err.code;
        setErrorCode(code ?? null);
        setError(tDynamic(t, `errors.${code}`, t("errors.generic")));
      } else {
        setError(t("errors.generic"));
      }
    } finally {
      setSubmitting(false);
    }
  }

  return (
    <div className="space-y-3 rounded-[var(--radius-control)] border border-accent/30 bg-accent-soft p-3">
      <p className="text-sm text-accent-text">{t("title")}</p>
      <button
        type="button"
        data-track="SELLER_READY_CONFIRM"
        data-testid="confirm-ready-submit"
        disabled={disabled}
        onClick={handleClick}
        className="w-full rounded-[var(--radius-control)] bg-accent px-4 h-10 text-sm font-medium text-accent-fg transition-colors hover:bg-accent-hover disabled:cursor-not-allowed disabled:opacity-45 disabled:opacity-50 sm:w-auto"
      >
        {submitting ? t("submitting") : t("cta")}
      </button>
      {error && (
        <div
          className="space-y-1 rounded-[var(--radius-control)] border border-danger/30 bg-danger-soft p-2 text-sm text-danger-text"
          role="alert"
          data-testid="confirm-ready-error"
        >
          <p>{error}</p>
          {errorCode === "ITEM_NO_LONGER_AVAILABLE" && (
            <p className="text-xs text-danger-text">{t("itemGoneHint")}</p>
          )}
        </div>
      )}
      {isSuspended && <p className="text-xs text-fg-muted">{t("suspendedHint")}</p>}
    </div>
  );
}
