"use client";

import { FormEvent, useEffect, useRef, useState } from "react";

import { useTranslations } from "next-intl";
import { cn } from "@/lib/utils/cn";

export interface CancelModalProps {
  open: boolean;
  refundDescription?: string;
  onConfirm: (reason: string) => void;
  onClose: () => void;
  minReasonLength?: number;
  className?: string;
}

interface CancelModalFormProps {
  refundDescription?: string;
  minReasonLength: number;
  onConfirm: (reason: string) => void;
  onClose: () => void;
}

function CancelModalForm({
  refundDescription,
  minReasonLength,
  onConfirm,
  onClose,
}: CancelModalFormProps) {
  const t = useTranslations("cancelModal");
  const [reason, setReason] = useState("");
  const [touched, setTouched] = useState(false);

  function handleSubmit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    setTouched(true);
    if (reason.trim().length < minReasonLength) return;
    onConfirm(reason.trim());
  }

  const tooShort = touched && reason.trim().length < minReasonLength;

  return (
    <form onSubmit={handleSubmit} className="flex flex-col gap-4 p-6">
      <h2 id="cancel-modal-title" className="text-lg font-semibold text-fg">
        {t("title")}
      </h2>
      <label className="flex flex-col gap-1 text-sm">
        <span className="font-medium text-fg">
          {t("reasonLabel")}{" "}
          <span className="text-fg-subtle">({t("minChars", { count: minReasonLength })})</span>
        </span>
        <textarea
          value={reason}
          onChange={(e) => setReason(e.target.value)}
          onBlur={() => setTouched(true)}
          minLength={minReasonLength}
          required
          rows={4}
          className={cn(
            "rounded-[var(--radius-control)] border bg-surface px-3 py-2 text-sm text-fg focus:outline-none focus:ring-2",
            tooShort
              ? "border-danger/30 focus:ring-danger/30"
              : "border-line-strong focus:ring-accent/25",
          )}
        />
        {tooShort && <span className="text-xs text-danger-text">{t("tooShort")}</span>}
      </label>
      {/* T172i (Düşük 15) — what cancelling costs, before the button (02 §14.2). */}
      <ul
        className="list-disc space-y-1 rounded-[var(--radius-control)] border border-warning/30 bg-warning-soft py-2 pl-8 pr-3 text-sm text-warning-text"
        data-testid="cancel-consequences"
      >
        {refundDescription && <li className="font-medium">{refundDescription}</li>}
        <li>{t("consequences.reputation")}</li>
        <li>{t("consequences.limit")}</li>
        <li>{t("consequences.final")}</li>
      </ul>
      <div className="flex justify-end gap-2">
        <button
          type="button"
          onClick={onClose}
          className="rounded-[var(--radius-control)] border border-line bg-surface-2 px-4 h-10 text-sm font-medium text-fg transition-colors hover:border-line-strong hover:bg-raised disabled:cursor-not-allowed disabled:opacity-45"
        >
          {t("dismiss")}
        </button>
        <button
          type="submit"
          data-track="TX_CANCEL_CONFIRM"
          className="rounded-[var(--radius-control)] bg-danger px-3 py-2 text-sm font-medium text-white hover:opacity-90 disabled:opacity-50"
          disabled={reason.trim().length < minReasonLength}
        >
          {t("confirm")}
        </button>
      </div>
    </form>
  );
}

export function CancelModal({
  open,
  refundDescription,
  onConfirm,
  onClose,
  minReasonLength = 10,
  className,
}: CancelModalProps) {
  const dialogRef = useRef<HTMLDialogElement>(null);

  useEffect(() => {
    const dialog = dialogRef.current;
    if (!dialog) return;
    if (open && !dialog.open) {
      dialog.showModal();
    } else if (!open && dialog.open) {
      dialog.close();
    }
  }, [open]);

  useEffect(() => {
    const dialog = dialogRef.current;
    if (!dialog) return;
    const handleCancel = (e: Event) => {
      e.preventDefault();
      onClose();
    };
    dialog.addEventListener("cancel", handleCancel);
    return () => dialog.removeEventListener("cancel", handleCancel);
  }, [onClose]);

  return (
    <dialog
      ref={dialogRef}
      className={cn(
        "rounded-[var(--radius-card)] p-0 backdrop:bg-black/50 w-full max-w-md",
        className,
      )}
      aria-labelledby="cancel-modal-title"
    >
      {open && (
        <CancelModalForm
          refundDescription={refundDescription}
          minReasonLength={minReasonLength}
          onConfirm={onConfirm}
          onClose={onClose}
        />
      )}
    </dialog>
  );
}
