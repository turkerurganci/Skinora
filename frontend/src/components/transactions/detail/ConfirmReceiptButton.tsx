"use client";

import { useEffect, useRef, useState } from "react";
import { useTranslations } from "next-intl";
import { ApiError } from "@/lib/api/client";
import { confirmReceipt } from "@/lib/api/transactions";
import { tDynamic } from "@/lib/i18n/dynamicKey";
import { PackageCheck, ShieldAlert } from "lucide-react";
import { buttonClasses } from "@/components/ui/Button";

export interface ConfirmReceiptButtonProps {
  transactionId: string;
  /** Server-derived `availableActions.canConfirmReceipt` (07 §7.5). */
  canConfirmReceipt: boolean;
  isSuspended: boolean;
  onConfirmed: () => void;
  /** T172i (Orta 18) — named in the "how to recognise the offer" guide. */
  sellerName?: string;
  itemName?: string;
}

/**
 * 04 §7.3 PAYMENT_RECEIVED × alıcı — **[Teslim Aldım]**.
 *
 * The confirmation is against the buyer's own interest, which is why it counts
 * as sufficient proof of DELIVERY on its own (06 §2.24, 03 §3.5) and why 04
 * §7.3 requires an explicit confirmation dialog: it cannot be taken back.
 *
 * T172m — it does NOT pay the seller. The server moves the transaction to
 * ITEM_DELIVERED and opens the settlement window
 * (`DeliveryConfirmationService` → `SettlementWindowStamper`); the payout is
 * queued only after Steam's trade protection has ended and the settlement
 * round sees the item still with the buyer (T172g, 02 §4.5.1). The dialog
 * used to say "the payment will be transferred to the seller", the pre-T172g
 * behaviour; it now says what the confirmation does.
 *
 * It is also not the only route to ITEM_DELIVERED: the evidence engine reads
 * the buyer's trade-offer list and verifies delivery without them (02 §9.2).
 * So the button is secondary and its hint says when to press it — the item
 * has arrived but the page still waits for delivery.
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
  sellerName = "",
  itemName = "",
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
    <div className="surface-card space-y-4 p-4 sm:p-5" data-testid="confirm-receipt-panel">
      <div className="space-y-1">
        <h2 className="text-base font-semibold text-fg">{t("title")}</h2>
        <p className="text-sm text-fg-muted">{t("expect")}</p>
      </div>
      {/* T172i (Orta 18) — how to recognise the real offer comes before any
          button: the green "received" button used to stand alone while the
          trade had not even been sent. */}
      <ol className="space-y-2 text-sm text-fg" data-testid="confirm-receipt-guide">
        {(["from", "contents", "nothingAsked"] as const).map((key, i) => (
          <li key={key} className="flex gap-3">
            <span className="num flex h-6 w-6 shrink-0 items-center justify-center rounded-full bg-accent-soft text-xs font-semibold text-accent-text">
              {i + 1}
            </span>
            <span>{t(`recognise.${key}`, { seller: sellerName, item: itemName })}</span>
          </li>
        ))}
      </ol>
      <p className="flex gap-2 rounded-[var(--radius-control)] border border-warning/30 bg-warning-soft p-3 text-sm text-warning-text">
        <ShieldAlert className="mt-0.5 h-4 w-4 shrink-0" aria-hidden="true" />
        <span>{t("recognise.decline")}</span>
      </p>
      <div className="flex flex-col gap-2 border-t border-line pt-4 sm:flex-row sm:items-center">
        <button
          type="button"
          data-track="RECEIPT_OPEN"
          data-testid="confirm-receipt-open"
          disabled={disabled}
          onClick={() => setOpen(true)}
          className={buttonClasses({
            variant: "secondary",
            size: "md",
            className: "w-full sm:w-auto",
          })}
        >
          <PackageCheck className="h-4 w-4" aria-hidden="true" />
          {t("cta")}
        </button>
        <p className="text-xs text-fg-muted">{t("ctaHint")}</p>
      </div>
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
                data-track="RECEIPT_CONFIRM"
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
