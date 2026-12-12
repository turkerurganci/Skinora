import { useTranslations, useLocale } from "next-intl";
import { CircleSlash, Info } from "lucide-react";
import type { TransactionDetailCancelInfo, TransactionDetailRefund } from "@/lib/api/transactions";
import { CopyButton } from "@/components/common";
import { formatDateTime, formatStablecoin } from "@/lib/utils/format";
import { maskAddress } from "./helpers";
import { TxHashLink } from "./TxHashLink";
import { tDynamicOrKey } from "@/lib/i18n/dynamicKey";
import { TransactionStatus, type BlockchainNetwork } from "@/types/enums";

export interface CancelInfoBlockProps {
  cancelInfo: TransactionDetailCancelInfo;
  refund?: TransactionDetailRefund | null;
  stablecoin: string;
  /** T156 — picks the explorer for the refund hash. */
  network: BlockchainNetwork | null;
  /** T172i — the consequence line differs for the seller and the buyer. */
  viewerRole?: "seller" | "buyer" | null;
}

/** Stages at which the buyer's money had already arrived (02 §4.2). */
const PAID_STAGES: ReadonlySet<string> = new Set([
  TransactionStatus.PAYMENT_RECEIVED,
  TransactionStatus.ITEM_DELIVERED,
]);

/** Stages a timeout can stop at, each with its own plain-language reason. */
const TIMEOUT_STAGES: ReadonlySet<string> = new Set([
  TransactionStatus.CREATED,
  TransactionStatus.ACCEPTED,
  TransactionStatus.SELLER_CONFIRMED,
  TransactionStatus.PAYMENT_RECEIVED,
]);

/**
 * 04 §7.3 — CANCELLED_* state'lerinde iptal bilgisi ve (varsa) iade özeti.
 *
 * T172i (Orta 20):
 *   - a timeout's reason is the stage that ran out, in the viewer's language;
 *     the server's fixed sentence ("Timeout: işlem süresi…") is Turkish-only
 *     and says nothing about whose step it was. Free-text reasons that a person
 *     typed (seller, buyer, admin) are still shown verbatim.
 *   - "payment refunded: no" is not shown when no payment was ever made;
 *   - the refund's network fee says what it is;
 *   - a seller whose delivery window ran out is told it counts against them
 *     (02 §13 non-delivery rule).
 */
export function CancelInfoBlock({
  cancelInfo,
  refund,
  stablecoin,
  network,
  viewerRole,
}: CancelInfoBlockProps) {
  const t = useTranslations("transactionDetail.cancelInfo");
  const locale = useLocale();
  const stoppedAt = cancelInfo.statusAtCancellation ?? null;
  const isTimeout = cancelInfo.cancelledBy === "TIMEOUT";
  const timeoutStage = isTimeout && stoppedAt && TIMEOUT_STAGES.has(stoppedAt) ? stoppedAt : null;
  const paid =
    Boolean(refund) ||
    cancelInfo.paymentRefunded ||
    (stoppedAt !== null && PAID_STAGES.has(stoppedAt));
  const sellerMissedDelivery =
    isTimeout && viewerRole === "seller" && stoppedAt === TransactionStatus.PAYMENT_RECEIVED;

  return (
    <section
      className="surface-card space-y-4 border-danger/30 p-4 sm:p-5"
      aria-labelledby="cancel-info-title"
      data-testid="cancel-info"
    >
      <div className="flex items-start gap-3">
        <span className="flex h-9 w-9 shrink-0 items-center justify-center rounded-[var(--radius-control)] bg-danger-soft text-danger-text">
          <CircleSlash className="h-4 w-4" aria-hidden="true" />
        </span>
        <div className="min-w-0 space-y-1">
          <h2 id="cancel-info-title" className="text-base font-semibold text-fg">
            {tDynamicOrKey(t, `cancelledBy.${cancelInfo.cancelledBy}`)}
          </h2>
          <p className="text-sm text-fg-muted" data-testid="cancel-reason">
            {timeoutStage
              ? tDynamicOrKey(t, `timeoutAt.${timeoutStage}`)
              : !isTimeout && cancelInfo.reason
                ? cancelInfo.reason
                : null}
          </p>
          <p className="text-xs text-fg-subtle">
            {t("cancelledAt")}: {formatDateTime(cancelInfo.cancelledAt, locale)}
          </p>
        </div>
      </div>

      {sellerMissedDelivery && (
        <p
          className="flex gap-2 rounded-[var(--radius-control)] border border-warning/30 bg-warning-soft p-3 text-sm text-warning-text"
          role="note"
          data-testid="cancel-seller-consequence"
        >
          <Info className="mt-0.5 h-4 w-4 shrink-0" aria-hidden="true" />
          <span>{t("sellerNonDelivery")}</span>
        </p>
      )}

      {paid && !refund && (
        <p className="text-sm text-fg" data-testid="cancel-payment-refunded">
          {cancelInfo.paymentRefunded ? t("paymentRefundedYes") : t("paymentRefundPending")}
        </p>
      )}

      {refund && (
        <div className="border-t border-line pt-3 text-sm">
          <h3 className="mb-1.5 font-medium text-fg">{t("refund.title")}</h3>
          <dl className="space-y-1.5">
            <div className="flex justify-between gap-3">
              <dt className="text-fg-muted">{t("refund.originalAmount")}</dt>
              <dd className="num text-fg">{formatStablecoin(refund.originalAmount, stablecoin)}</dd>
            </div>
            <div className="flex flex-wrap justify-between gap-x-3">
              <dt className="text-fg-muted">{t("refund.gasFee")}</dt>
              <dd className="num text-danger-text">
                −{formatStablecoin(refund.gasFee, stablecoin)}
              </dd>
              <dd className="w-full text-xs text-fg-subtle" data-testid="refund-fee-note">
                {t("refund.gasFeeNote")}
              </dd>
            </div>
            <div className="flex justify-between gap-3 border-t border-line pt-1.5 font-semibold">
              <dt className="text-fg">{t("refund.netRefundAmount")}</dt>
              <dd className="num text-fg">
                {formatStablecoin(refund.netRefundAmount, stablecoin)}
              </dd>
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
          </dl>
        </div>
      )}
    </section>
  );
}
