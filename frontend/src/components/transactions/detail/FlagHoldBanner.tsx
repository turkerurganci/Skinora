import { useTranslations, useLocale } from "next-intl";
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
 * holdInfo.reason is intentionally not surfaced to end users — 04 §7.3 says
 * "hold sebebi gösterilmez (güvenlik)". The DTO carries it for admin views
 * only; here we display holdInfo.message verbatim.
 */
export function FlagHoldBanner({ flagInfo, holdInfo }: FlagHoldBannerProps) {
  const t = useTranslations("transactionDetail.flagHold");
  const locale = useLocale();
  if (holdInfo) {
    return (
      <div
        className="rounded-[var(--radius-control)] border border-orange-400 bg-warning-soft p-3 text-sm text-warning-text"
        role="alert"
      >
        <p className="font-semibold">{t("hold.title")}</p>
        <p>{holdInfo.message}</p>
        <p className="mt-1 text-xs text-orange-800">
          {t("hold.frozenAt", { value: formatDateTime(holdInfo.frozenAt, locale) })}
        </p>
      </div>
    );
  }
  if (flagInfo) {
    return (
      <div
        className="rounded-[var(--radius-control)] border border-warning/30 bg-warning-soft p-3 text-sm text-warning-text"
        role="status"
      >
        <p className="font-semibold">{t("flag.title")}</p>
        <p>{flagInfo.message}</p>
      </div>
    );
  }
  return null;
}
