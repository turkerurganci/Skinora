import Link from "next/link";
import { useTranslations, useLocale } from "next-intl";
import { LifeBuoy, PauseCircle, ShieldCheck, ShieldAlert } from "lucide-react";
import type { TransactionDetailFlagInfo, TransactionDetailHoldInfo } from "@/lib/api/transactions";
import { formatDateTime } from "@/lib/utils/format";

export interface FlagHoldBannerProps {
  flagInfo?: TransactionDetailFlagInfo | null;
  holdInfo?: TransactionDetailHoldInfo | null;
}

/**
 * 04 §7.3 — FLAGGED veya EMERGENCY_HOLD banner. holdInfo precedes flagInfo
 * because EMERGENCY_HOLD is the stronger overlay (06 §2.20).
 *
 * The hold reason is not surfaced to end users — 04 §7.3 says
 * "hold sebebi gösterilmez (güvenlik)", and since T172i (tur 2 S4-1) the API
 * no longer sends it (03 §8.8); the flag's rule is not named either.
 *
 * T172i (Orta 21, 22): the server's `message` is a fixed Turkish sentence that
 * repeated the title, so the banner now says in the viewer's language what is
 * happening, what it means for the money and the clocks, how it ends, and how
 * long it takes (no fixed duration — an admin decides, 02 §7 / §14.4).
 */
export function FlagHoldBanner({ flagInfo, holdInfo }: FlagHoldBannerProps) {
  const t = useTranslations("transactionDetail.flagHold");
  const locale = useLocale();
  const supportHref = `/${locale}/support`;

  if (holdInfo) {
    return (
      <section
        className="surface-card space-y-3 border-warning/40 p-4 sm:p-5"
        role="alert"
        aria-labelledby="hold-title"
        data-testid="hold-banner"
      >
        <div className="flex items-start gap-3">
          <span className="flex h-9 w-9 shrink-0 items-center justify-center rounded-[var(--radius-control)] bg-warning-soft text-warning-text">
            <PauseCircle className="h-5 w-5" aria-hidden="true" />
          </span>
          <div className="min-w-0 space-y-1">
            <h2 id="hold-title" className="text-base font-semibold text-fg">
              {t("hold.title")}
            </h2>
            <p className="text-sm text-fg-muted">{t("hold.what")}</p>
            <p className="text-xs text-fg-subtle">
              {t("hold.frozenAt", { value: formatDateTime(holdInfo.frozenAt, locale) })}
            </p>
          </div>
        </div>
        <ul className="space-y-2 text-sm text-fg">
          <li className="flex gap-2">
            <ShieldCheck className="mt-0.5 h-4 w-4 shrink-0 text-success" aria-hidden="true" />
            <span>{t("hold.safe")}</span>
          </li>
          <li className="flex gap-2">
            <PauseCircle className="mt-0.5 h-4 w-4 shrink-0 text-fg-muted" aria-hidden="true" />
            <span>{t("hold.duration")}</span>
          </li>
        </ul>
        <Link
          href={supportHref}
          className="inline-flex items-center gap-1.5 text-sm font-medium text-accent hover:underline"
          data-testid="hold-support-link"
        >
          <LifeBuoy className="h-4 w-4" aria-hidden="true" />
          {t("supportLink")}
        </Link>
      </section>
    );
  }
  if (flagInfo) {
    return (
      <section
        className="surface-card space-y-3 border-warning/40 p-4 sm:p-5"
        role="status"
        aria-labelledby="flag-title"
        data-testid="flag-banner"
      >
        <div className="flex items-start gap-3">
          <span className="flex h-9 w-9 shrink-0 items-center justify-center rounded-[var(--radius-control)] bg-warning-soft text-warning-text">
            <ShieldAlert className="h-5 w-5" aria-hidden="true" />
          </span>
          <div className="min-w-0 space-y-1">
            <h2 id="flag-title" className="text-base font-semibold text-fg">
              {t("flag.title")}
            </h2>
            <p className="text-sm text-fg-muted">{t("flag.what")}</p>
          </div>
        </div>
        <ul className="space-y-2 text-sm text-fg">
          <li className="flex gap-2">
            <ShieldCheck className="mt-0.5 h-4 w-4 shrink-0 text-success" aria-hidden="true" />
            <span>{t("flag.nothingMoved")}</span>
          </li>
          <li className="flex gap-2">
            <PauseCircle className="mt-0.5 h-4 w-4 shrink-0 text-fg-muted" aria-hidden="true" />
            <span>{t("flag.outcome")}</span>
          </li>
        </ul>
        <Link
          href={supportHref}
          className="inline-flex items-center gap-1.5 text-sm font-medium text-accent hover:underline"
        >
          <LifeBuoy className="h-4 w-4" aria-hidden="true" />
          {t("supportLink")}
        </Link>
      </section>
    );
  }
  return null;
}
