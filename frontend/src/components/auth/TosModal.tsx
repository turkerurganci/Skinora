"use client";

import { useEffect, useId, useRef, useState, type ReactNode } from "react";
import { useTranslations } from "next-intl";
import { cn } from "@/lib/utils/cn";

export interface TosModalProps {
  open: boolean;
  tosVersion: string;
  tosHref?: string;
  submitting?: boolean;
  errorMessage?: string | null;
  /** Overrides the default heading — used by the version-bump re-prompt (WP11). */
  title?: string;
  /** Overrides the default sub-heading — used by the version-bump re-prompt. */
  description?: string;
  onAccept: (payload: { tosVersion: string; ageOver18: true }) => void;
  onAgeRejected?: () => void;
  /**
   * T168 — what an account that declines the terms (first acceptance or a
   * re-prompt after a version bump) can do instead: close or delete itself
   * (KVKK erasure right). The server exempts exactly those two endpoints from
   * the ToS gate (07 §4.4). Shown behind a "I do not accept" toggle.
   */
  declineSlot?: ReactNode;
  className?: string;
}

export function TosModal({
  open,
  tosVersion,
  tosHref = "/terms",
  submitting = false,
  errorMessage,
  title,
  description,
  onAccept,
  onAgeRejected,
  declineSlot,
  className,
}: TosModalProps) {
  const t = useTranslations("auth.tos");
  const titleId = useId();
  const descId = useId();
  const [ageChecked, setAgeChecked] = useState(false);
  const [tosChecked, setTosChecked] = useState(false);
  const [declineOpen, setDeclineOpen] = useState(false);
  const ageInputRef = useRef<HTMLInputElement | null>(null);

  useEffect(() => {
    if (open) {
      ageInputRef.current?.focus();
    }
  }, [open]);

  if (!open) return null;

  const canSubmit = ageChecked && tosChecked && !submitting;

  const summaryKeys = ["escrow", "commission", "crypto", "disputes", "kyc"] as const;

  return (
    <div
      role="dialog"
      aria-modal="true"
      aria-labelledby={titleId}
      aria-describedby={descId}
      className={cn(
        "fixed inset-0 z-50 flex items-center justify-center bg-black/50 p-4",
        className,
      )}
    >
      <div className="max-h-[90vh] w-full max-w-md overflow-y-auto rounded-xl bg-surface p-6 shadow-xl">
        <h2 id={titleId} className="text-xl font-semibold text-fg">
          {title ?? t("title")}
        </h2>
        <p id={descId} className="mt-2 text-sm text-fg-muted">
          {description ?? t("description")}
        </p>

        <div className="mt-4 rounded-[var(--radius-control)] bg-surface-2 p-4">
          <p className="text-xs font-semibold uppercase tracking-wide text-fg-subtle">
            {t("summaryHeading")}
          </p>
          <ul className="mt-2 list-disc space-y-1 pl-5 text-sm text-fg">
            {summaryKeys.map((key) => (
              <li key={key}>{t(`summary.${key}`)}</li>
            ))}
          </ul>
        </div>

        <fieldset className="mt-5 space-y-3">
          <label className="flex items-start gap-3">
            <input
              ref={ageInputRef}
              type="checkbox"
              checked={ageChecked}
              onChange={(e) => setAgeChecked(e.target.checked)}
              className="mt-1 h-4 w-4 rounded border-line-strong text-accent-text focus:ring-accent/25"
              data-testid="tos-age-checkbox"
            />
            <span className="text-sm text-fg">{t("ageCheckbox")}</span>
          </label>
          <label className="flex items-start gap-3">
            <input
              type="checkbox"
              checked={tosChecked}
              onChange={(e) => setTosChecked(e.target.checked)}
              className="mt-1 h-4 w-4 rounded border-line-strong text-accent-text focus:ring-accent/25"
              data-testid="tos-accept-checkbox"
            />
            <span className="text-sm text-fg">
              {t.rich("tosCheckbox", {
                link: (chunks) => (
                  <a
                    href={tosHref}
                    target="_blank"
                    rel="noopener noreferrer"
                    className="font-medium text-accent-text underline-offset-2 hover:underline"
                  >
                    {chunks}
                  </a>
                ),
              })}
            </span>
          </label>
        </fieldset>

        {errorMessage && (
          <p className="mt-4 text-sm text-danger-text" role="alert">
            {errorMessage}
          </p>
        )}

        <div className="mt-6 flex flex-col gap-2">
          <button
            type="button"
            disabled={!canSubmit}
            aria-disabled={!canSubmit}
            aria-busy={submitting || undefined}
            onClick={() => canSubmit && onAccept({ tosVersion, ageOver18: true })}
            className={cn(
              "inline-flex w-full items-center justify-center rounded-[var(--radius-control)] px-4 py-2.5 text-sm font-semibold shadow-sm focus:outline-none focus:ring-2 focus:ring-offset-2",
              canSubmit
                ? "bg-accent text-white hover:bg-accent-hover focus:ring-accent/25"
                : "cursor-not-allowed bg-line-strong text-fg-muted",
            )}
            data-track="TOS_ACCEPT"
            data-testid="tos-submit"
          >
            {submitting ? t("submitting") : t("continue")}
          </button>
          {onAgeRejected && (
            <button
              type="button"
              onClick={onAgeRejected}
              className="text-xs text-fg-subtle hover:text-fg hover:underline"
            >
              {t("notEligible")}
            </button>
          )}
          {declineSlot && (
            <button
              type="button"
              onClick={() => setDeclineOpen((v) => !v)}
              aria-expanded={declineOpen}
              className="text-xs text-fg-subtle hover:text-fg hover:underline"
              data-track="TOS_DECLINE_OPEN"
              data-testid="tos-decline-toggle"
            >
              {t("decline.toggle")}
            </button>
          )}
        </div>

        {declineSlot && declineOpen && (
          <div className="mt-4 space-y-3" data-testid="tos-decline-panel">
            <p className="text-sm text-fg">{t("decline.description")}</p>
            {declineSlot}
          </div>
        )}
      </div>
    </div>
  );
}
