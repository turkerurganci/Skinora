import { useTranslations, useLocale } from "next-intl";
import type { TransactionDetailCancelInfo, TransactionDetailRefund } from "@/lib/api/transactions";
import { CopyButton } from "@/components/common";
import { formatDateTime, formatStablecoin } from "@/lib/utils/format";
import { maskAddress } from "./helpers";
import { TxHashLink } from "./TxHashLink";
import { tDynamicOrKey } from "@/lib/i18n/dynamicKey";
import type { BlockchainNetwork } from "@/types/enums";

export interface CancelInfoBlockProps {
  cancelInfo: TransactionDetailCancelInfo;
  refund?: TransactionDetailRefund | null;
  stablecoin: string;
  /** T156 — picks the explorer for the refund hash. */
  network: BlockchainNetwork | null;
}

/**
 * 04 §7.3 — CANCELLED_* state'lerinde iptal bilgisi ve (varsa) iade
 * özeti. cancelledBy enum: TIMEOUT / SELLER / BUYER / ADMIN — her birinin
 * kendi başlığı.
 */
export function CancelInfoBlock({ cancelInfo, refund, stablecoin, network }: CancelInfoBlockProps) {
  const t = useTranslations("transactionDetail.cancelInfo");
  const locale = useLocale();
  return (
    <section className="space-y-3 rounded-[var(--radius-card)] border border-danger/30 bg-danger-soft p-4">
      <h2 className="text-base font-semibold text-danger-text">
        {tDynamicOrKey(t, `cancelledBy.${cancelInfo.cancelledBy}`)}
      </h2>
      <dl className="space-y-1 text-sm">
        <div className="flex justify-between gap-3">
          <dt className="text-fg-muted">{t("cancelledAt")}</dt>
          <dd className="text-fg">{formatDateTime(cancelInfo.cancelledAt, locale)}</dd>
        </div>
        {cancelInfo.reason && (
          <div className="flex flex-col gap-1">
            <dt className="text-fg-muted">{t("reason")}</dt>
            <dd className="rounded-[var(--radius-control)] bg-surface p-2 text-fg">
              {cancelInfo.reason}
            </dd>
          </div>
        )}
        <div className="flex justify-between gap-3">
          <dt className="text-fg-muted">{t("paymentRefunded")}</dt>
          <dd className="text-fg">{cancelInfo.paymentRefunded ? t("yes") : t("no")}</dd>
        </div>
      </dl>
      {refund && (
        <div className="space-y-1 border-t border-danger/30 pt-3 text-sm">
          <h3 className="font-medium text-fg">{t("refund.title")}</h3>
          <div className="flex justify-between gap-3">
            <dt className="text-fg-muted">{t("refund.originalAmount")}</dt>
            <dd className="text-fg">{formatStablecoin(refund.originalAmount, stablecoin)}</dd>
          </div>
          <div className="flex justify-between gap-3">
            <dt className="text-fg-muted">{t("refund.gasFee")}</dt>
            <dd className="text-danger-text">−{formatStablecoin(refund.gasFee, stablecoin)}</dd>
          </div>
          <div className="flex justify-between gap-3 border-t border-danger/30 pt-1 font-semibold">
            <dt className="text-fg">{t("refund.netRefundAmount")}</dt>
            <dd className="text-fg">{formatStablecoin(refund.netRefundAmount, stablecoin)}</dd>
          </div>
          <div className="flex flex-wrap items-center justify-between gap-2">
            <dt className="text-fg-muted">{t("refund.refundAddress")}</dt>
            <dd
              className="flex items-center gap-2 font-mono text-xs text-fg"
              title={refund.refundAddress}
            >
              {maskAddress(refund.refundAddress, 8, 6)}
              <CopyButton value={refund.refundAddress} />
            </dd>
          </div>
          {refund.txHash && (
            <div className="flex flex-wrap items-center justify-between gap-2">
              <dt className="text-fg-muted">{t("refund.txHash")}</dt>
              <dd
                className="flex items-center gap-2 font-mono text-xs text-fg"
                title={refund.txHash}
              >
                <TxHashLink txHash={refund.txHash} network={network} />
              </dd>
            </div>
          )}
          {refund.refundedAt && (
            <div className="flex justify-between gap-3">
              <dt className="text-fg-muted">{t("refund.refundedAt")}</dt>
              <dd className="text-fg">{formatDateTime(refund.refundedAt, locale)}</dd>
            </div>
          )}
        </div>
      )}
    </section>
  );
}
