"use client";

import { useEffect, useRef, useState } from "react";
import { useTranslations } from "next-intl";
import { ApiError } from "@/lib/api/client";
import { confirmReceipt } from "@/lib/api/transactions";
import { tDynamic } from "@/lib/i18n/dynamicKey";

export interface ConfirmReceiptButtonProps {
  transactionId: string;
  /** Server-derived `availableActions.canConfirmReceipt` (07 §7.5). */
  canConfirmReceipt: boolean;
  isSuspended: boolean;
  onConfirmed: () => void;
}

/**
 * 04 §7.3 PAYMENT_RECEIVED × alıcı — **[Teslim Aldım]**.
 *
 * The confirmation is against the buyer's own interest — once given, the payout
 * is released to the seller — which is exactly why it counts as sufficient
 * proof on its own (06 §2.24, 03 §3.5) and why 04 §7.3 requires an explicit
 * confirmation dialog before it is sent: it cannot be taken back.
 *
 * It is also not the only route to ITEM_DELIVERED. When the buyer's inventory
 * is readable the evidence engine can verify delivery without them (02 §9.2),
 * so this button is an accelerator in the normal case and the ONLY route when
 * the baseline could not be taken — which is what the sibling
 * `InventoryHiddenNotice` tells the buyer.
 *
 * The endpoint is idempotent (07 §7.6b): a repeat on an already-delivered
 * transaction answers 200 with the current state, so a double submit or a retry
 * after a dropped response is not an error path.
 */
export function ConfirmReceiptButton({
  transactionId,
  canConfirmReceipt,
  isSuspended,
  onConfirmed,
}: ConfirmReceiptButtonProps) {
  const t = useTranslations("transactionDetail.actions.paymentReceived.buyer");
  const [open, setOpen] = useState(false);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const dialogRef = useRef<HTMLDialogElement>(null);

  const disabled = !canConfirmReceipt || isSuspended || submitting;

  useEffect(() => {
    const dialog = dialogRef.current;
    if (!dialog) return;
    if (open && !dialog.open) dialog.showModal();
    else if (!open && dialog.open) dialog.close();
  }, [open]);

  useEffect(() => {
    const dialog = dialogRef.current;
    if (!dialog) return;
    const handleCancel = (e: Event) => {
      e.preventDefault();
      if (!submitting) setOpen(false);
    };
    dialog.addEventListener("cancel", handleCancel);
    return () => dialog.removeEventListener("cancel", handleCancel);
  }, [submitting]);

  async function handleConfirm() {
    setSubmitting(true);
    setError(null);
    try {
      await confirmReceipt(transactionId);
      setOpen(false);
      onConfirmed();
    } catch (err) {
      if (err instanceof ApiError) {
        const code = err.code;
        setError(tDynamic(t, `errors.${code}`, t("errors.generic")));
      } else {
        setError(t("errors.generic"));
      }
      setOpen(false);
    } finally {
      setSubmitting(false);
    }
  }

  return (
    <div className="space-y-3 rounded-[var(--radius-control)] border border-warning/30 bg-warning-soft p-3">
      <p className="text-sm text-warning-text">{t("title")}</p>
      <button
        type="button"
        data-testid="confirm-receipt-open"
        disabled={disabled}
        onClick={() => setOpen(true)}
        className="w-full rounded-[var(--radius-control)] bg-success px-4 py-2 text-sm font-semibold text-white shadow-sm hover:opacity-90 disabled:cursor-not-allowed disabled:opacity-50 sm:w-auto"
      >
        {t("cta")}
      </button>
      {error && (
        <p
          className="rounded-[var(--radius-control)] border border-danger/30 bg-danger-soft p-2 text-sm text-danger-text"
          role="alert"
          data-testid="confirm-receipt-error"
        >
          {error}
        </p>
      )}

      <dialog
        ref={dialogRef}
        className="w-full max-w-md rounded-[var(--radius-card)] p-0 backdrop:bg-black/50"
        aria-labelledby="confirm-receipt-title"
      >
        {open && (
          <div className="flex flex-col gap-4 p-6">
            <h2 id="confirm-receipt-title" className="text-lg font-semibold text-fg">
              {t("confirmModal.title")}
            </h2>
            <p className="text-sm text-fg">{t("confirmModal.body")}</p>
            <div className="flex justify-end gap-2">
              <button
                type="button"
                data-testid="confirm-receipt-dismiss"
                onClick={() => setOpen(false)}
                disabled={submitting}
                className="rounded-[var(--radius-control)] border border-line bg-surface-2 px-4 h-10 text-sm font-medium text-fg transition-colors hover:border-line-strong hover:bg-raised disabled:cursor-not-allowed disabled:opacity-45"
              >
                {t("confirmModal.dismiss")}
              </button>
              <button
                type="button"
                data-testid="confirm-receipt-submit"
                onClick={handleConfirm}
                disabled={submitting}
                className="rounded-[var(--radius-control)] bg-success px-3 py-2 text-sm font-medium text-white hover:opacity-90 disabled:opacity-50"
              >
                {submitting ? t("submitting") : t("confirmModal.confirm")}
              </button>
            </div>
          </div>
        )}
      </dialog>
    </div>
  );
}
