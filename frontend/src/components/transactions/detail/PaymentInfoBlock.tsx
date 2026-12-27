import { useTranslations } from "next-intl";
import { QRCodeSVG } from "qrcode.react";
import { AlertTriangle, ChevronDown, Landmark, Timer } from "lucide-react";
import type { TransactionDetailPayment, TransactionDetailTimeout } from "@/lib/api/transactions";
import { CopyButton, CountdownTimer } from "@/components/common";
import { formatStablecoin } from "@/lib/utils/format";
import { networkLabel, networkMeta } from "@/lib/utils/blockchain";
import { showsNetworkFeeLine } from "@/lib/transactions/networkChoice";
import { BlockchainNetwork } from "@/types/enums";
import { BuyerExchangeNotice } from "@/components/masak";
import { asFreezeReason, computeWarningSeconds } from "./helpers";

export interface PaymentInfoBlockProps {
  payment: TransactionDetailPayment;
  timeout?: TransactionDetailTimeout | null;
  /**
   * T156 — the network the buyer chose (07 §7.5 `network`). `null` means the
   * response did not say which network the address is on; the block then
   * withholds the address instead of guessing (a payment sent on the wrong
   * network is the mistake this block exists to prevent).
   */
  network: BlockchainNetwork | null;
  /** Breakdown parts, verbatim from the detail response (02 §5). */
  price: string;
  commissionAmount?: string | null;
  networkFeeAmount?: string | null;
}

/**
 * 04 §7.3 — Alıcı görünümünde SELLER_CONFIRMED state'inde ödeme bilgileri
 * paneli. T156 (02 §4.2, §5, §12.2; 03 §3.4):
 *   - the network is named in the heading and next to the token, explicitly;
 *   - the amount to send is `payment.expectedAmount` verbatim (T144: shown =
 *     expected), and on TRON its breakdown carries the TRON network fee as its
 *     own line (K8) — Ethereum has no fee line;
 *   - the network warning, plus on Ethereum the note that the same `0x`
 *     address exists on other EVM networks (08 §3.0 "Yanlış ağ").
 *   - T167: what a Turkish exchange does to this withdrawal (MASAK Tebliğ 29
 *     m. 4).
 *
 * T172i (Orta 23): the address is also a QR code, the amount has its own copy
 * button and is the largest figure on the screen, this block owns the only
 * countdown of the state (StateActionPanel drops its frame timer), and the
 * MASAK list starts with the one sentence deciding whether the payment
 * can arrive in time; the rest of the list is folded.
 */
export function PaymentInfoBlock({
  payment,
  timeout,
  network,
  price,
  commissionAmount,
  networkFeeAmount,
}: PaymentInfoBlockProps) {
  const t = useTranslations("transactionDetail.paymentInfo");

  if (network === null) {
    return (
      <section
        role="alert"
        className="rounded-[var(--radius-card)] border border-danger/30 bg-danger-soft p-4 text-sm text-danger-text"
      >
        {t("unknownNetwork")}
      </section>
    );
  }

  const label = networkLabel(network);
  const meta = networkMeta(network);
  const feeLine = showsNetworkFeeLine(network) ? (networkFeeAmount ?? null) : null;

  return (
    <section
      className="surface-card space-y-4 border-accent/40 p-4 sm:p-5"
      aria-labelledby="payment-info-title"
      data-testid="payment-info"
    >
      <header className="flex flex-wrap items-start justify-between gap-3">
        <div className="space-y-1">
          <h2 id="payment-info-title" className="text-lg font-semibold text-fg">
            {t("title")}
          </h2>
          <p
            className="inline-flex items-center gap-2 rounded-full border border-accent/40 bg-accent-soft px-3 py-0.5 text-xs font-semibold text-accent-text"
            data-testid="payment-network"
          >
            {t("networkLabel")}: {label}
          </p>
        </div>
        {timeout && (
          <div
            className="flex items-center gap-2 rounded-[var(--radius-control)] border border-line bg-surface-2 px-3 py-1.5 text-sm"
            data-testid="payment-countdown"
          >
            <Timer className="h-4 w-4 text-fg-muted" aria-hidden="true" />
            <span className="text-fg-muted">{t("remainingLabel")}</span>
            {timeout.frozen ? (
              <CountdownTimer
                deadline={timeout.expiresAt}
                warningThresholdSeconds={computeWarningSeconds(timeout)}
                frozen
                frozenReason={asFreezeReason(timeout.frozenReason)}
              />
            ) : (
              <CountdownTimer
                deadline={timeout.expiresAt}
                warningThresholdSeconds={computeWarningSeconds(timeout)}
                format="clock"
              />
            )}
          </div>
        )}
      </header>

      <p
        className="flex gap-2 rounded-[var(--radius-control)] border border-warning/30 bg-warning-soft p-3 text-sm font-medium text-warning-text"
        role="note"
        data-testid="payment-exchange-critical"
      >
        <AlertTriangle className="mt-0.5 h-4 w-4 shrink-0" aria-hidden="true" />
        <span>{t("exchangeCritical")}</span>
      </p>

      <div className="grid gap-4 sm:grid-cols-[auto_minmax(0,1fr)]">
        <figure className="mx-auto flex flex-col items-center gap-1 sm:mx-0">
          {/* Always dark-on-white: wallet cameras read inverted codes poorly. */}
          <div className="rounded-[var(--radius-control)] bg-white p-2.5 shadow-sm">
            <QRCodeSVG
              value={payment.address}
              size={148}
              level="M"
              bgColor="#ffffff"
              fgColor="#0b0f17"
              data-testid="payment-qr"
              aria-label={t("qrLabel")}
            />
          </div>
          <figcaption className="text-xs text-fg-subtle">{t("qrCaption")}</figcaption>
        </figure>

        <div className="min-w-0 space-y-3">
          <div>
            <p className="text-xs font-medium uppercase tracking-wide text-fg-muted">
              {t("amountLabel")}
            </p>
            <div className="mt-1 flex flex-wrap items-center gap-2">
              <span className="num text-3xl font-bold text-fg" data-testid="payment-amount">
                {formatStablecoin(payment.expectedAmount, payment.stablecoin)}
              </span>
              <CopyButton
                value={payment.expectedAmount}
                track="PAYMENT_AMOUNT_COPY"
                label={t("copyAmount")}
              />
            </div>
            <p className="mt-1 text-xs text-fg-muted" data-testid="payment-breakdown">
              {t("breakdown.price")}: {formatStablecoin(price, payment.stablecoin)}
              {commissionAmount != null && (
                <>
                  {" · "}
                  {t("breakdown.commission")}:{" "}
                  {formatStablecoin(commissionAmount, payment.stablecoin)}
                </>
              )}
              {feeLine !== null && (
                <span data-testid="payment-network-fee">
                  {" · "}
                  {t("breakdown.tronNetworkFee")}: {formatStablecoin(feeLine, payment.stablecoin)}
                </span>
              )}
            </p>
          </div>

          <div>
            <p className="text-xs font-medium uppercase tracking-wide text-fg-muted">
              {t("addressLabel", { network: meta.name })}
            </p>
            <div className="mt-1 flex items-center gap-2 rounded-[var(--radius-control)] border border-line bg-surface-2 px-3 py-2 font-mono text-sm text-fg">
              <span className="min-w-0 flex-1 break-all" data-testid="payment-address">
                {payment.address}
              </span>
              <CopyButton value={payment.address} track="PAYMENT_ADDRESS_COPY" />
            </div>
            <p className="mt-1 text-xs text-fg-muted">
              {t("tokenLabel")}: {payment.stablecoin} ({meta.standard})
            </p>
          </div>
        </div>
      </div>

      <div
        className="rounded-[var(--radius-control)] border border-line bg-surface-2 p-3 text-sm text-fg"
        role="note"
        aria-label={t("warnings.title")}
      >
        <p className="mb-1 font-medium">{t("warnings.title")}</p>
        <ul className="list-disc space-y-0.5 pl-5 text-fg-muted">
          <li className="font-semibold text-fg" data-testid="payment-network-warning">
            {t("warnings.onlyNetwork", { token: payment.stablecoin, network: label })}
          </li>
          {network === BlockchainNetwork.ETHEREUM && (
            <li data-testid="payment-evm-warning">{t("warnings.evmSameAddress")}</li>
          )}
          <li>{t("warnings.fullAmount")}</li>
          <li>{t("warnings.noOtherToken")}</li>
        </ul>
      </div>

      {/* T167 — the buyer's exchange rules (MASAK Tebliğ 29 m. 4; Yönetmelik
          m. 24/A-6). The deciding sentence is shown above; the list folds. */}
      <details className="group rounded-[var(--radius-control)] border border-line">
        <summary className="flex cursor-pointer list-none items-center gap-2 px-3 py-2 text-sm font-medium text-fg">
          <Landmark className="h-4 w-4 text-fg-muted" aria-hidden="true" />
          <span className="flex-1">{t("exchangeRulesToggle")}</span>
          <ChevronDown
            className="h-4 w-4 text-fg-muted transition-transform group-open:rotate-180"
            aria-hidden="true"
          />
        </summary>
        <div className="px-3 pb-3">
          <BuyerExchangeNotice variant="full" />
        </div>
      </details>
    </section>
  );
}
