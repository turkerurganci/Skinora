import { useTranslations } from "next-intl";
import type { TransactionDetailPaymentEvent } from "@/lib/api/transactions";
import { cn } from "@/lib/utils/cn";
import { formatStablecoin } from "@/lib/utils/format";
import { TxHashLink } from "./TxHashLink";
import { tDynamic, tDynamicOrKey } from "@/lib/i18n/dynamicKey";
import { networkMeta } from "@/lib/utils/blockchain";
import { BlockchainNetwork } from "@/types/enums";

export interface PaymentEventBannersProps {
  events: TransactionDetailPaymentEvent[];
  stablecoin: string;
  cancelled?: boolean;
  /** T156 — the transaction's network: explorer links and the token standard in copy. */
  network: BlockchainNetwork | null;
  /** T172i K2 — whose screen this is: the "send again" line is the buyer's to act on. */
  role?: "seller" | "buyer" | null;
  /**
   * T172i K2 — the transaction still waits for payment (SELLER_CONFIRMED). Only
   * then is a rejected payment followed by "send the full amount again".
   */
  awaitingPayment?: boolean;
}

/**
 * 04 §7.3 — Ödeme edge case banner'ları (4 type), T172i K2'den beri her biri
 * kısa bir zaman çizelgesi: ne geldi (tutar + tx) → neden sayılmadı → iade
 * (net tutar, düşülen iade ağ ücreti, durumu ve tx'i) → işlem hâlâ ödeme
 * bekliyorsa alıcıya "kalan sürede tam tutarı yeniden gönderin".
 * - INCORRECT_AMOUNT: red warning (eksik tutar iade)
 * - EXCESS_AMOUNT: blue info (fazla tutar iade, işlem devam)
 * - WRONG_TOKEN: red warning (yanlış token iade)
 * - LATE_PAYMENT: blue info (cancelled state'te gösterilir — spec)
 *
 * Görsel dil bilinçli olarak sade (mevcut banner); son görünüşü T172i'nin
 * görsel ayağı verir.
 */
export function PaymentEventBanners({
  events,
  stablecoin,
  cancelled,
  network,
  role,
  awaitingPayment,
}: PaymentEventBannersProps) {
  const t = useTranslations("transactionDetail.paymentEvents");
  if (!events || events.length === 0) return null;

  // The "send again" line is attached to the newest rejected payment only:
  // repeating it under every past underpayment would read as several debts.
  const lastResendIndex = awaitingPayment
    ? findLastIndex(events, (e) => e.type === "INCORRECT_AMOUNT" || e.type === "WRONG_TOKEN")
    : -1;

  return (
    <div className="space-y-2">
      {events.map((event, idx) => {
        const variant = bannerVariant(event.type);
        if (event.type === "LATE_PAYMENT" && !cancelled) return null;
        const money = (amount: string) => formatStablecoin(amount, stablecoin);
        return (
          <div
            key={`${event.type}-${event.occurredAt}-${idx}`}
            className={cn(
              "rounded-[var(--radius-control)] border p-3 text-sm",
              variant === "warning"
                ? "border-danger/30 bg-danger-soft text-danger-text"
                : "border-accent/30 bg-accent-soft text-accent-text",
            )}
            role={variant === "warning" ? "alert" : "status"}
            data-testid="payment-event"
          >
            <p className="font-medium">{tDynamicOrKey(t, `${event.type}.title`)}</p>
            <ol className="mt-1 space-y-1">
              {event.receivedAmount && (
                <li data-testid="payment-event-received">
                  {t("received", { amount: money(event.receivedAmount) })}
                  {event.incomingTxHash && (
                    <span className="ml-1 inline-flex items-center gap-1 font-mono text-xs">
                      <span>{t("incomingTxHashLabel")}:</span>
                      <TxHashLink txHash={event.incomingTxHash} network={network} />
                    </span>
                  )}
                </li>
              )}
              <li data-testid="payment-event-reason">
                {tDynamic(t, `reason.${event.type}`, t("unknown.body"), {
                  expected: event.expectedAmount ? money(event.expectedAmount) : "",
                })}
              </li>
              <li data-testid="payment-event-refund">
                {refundLine(event, money, t)}
                {event.refundTxHash && (
                  <span className="ml-1 inline-flex items-center gap-1 font-mono text-xs">
                    <span>{t("refundTxHashLabel")}:</span>
                    <TxHashLink txHash={event.refundTxHash} network={network} />
                  </span>
                )}
              </li>
              {idx === lastResendIndex && (
                <li className="font-medium" data-testid="payment-event-resend">
                  {resendLine(event, role, stablecoin, network, money, t)}
                </li>
              )}
            </ol>
          </div>
        );
      })}
    </div>
  );
}

type Variant = "warning" | "info";
type Translator = ReturnType<typeof useTranslations<"transactionDetail.paymentEvents">>;

function bannerVariant(type: string): Variant {
  return type === "INCORRECT_AMOUNT" || type === "WRONG_TOKEN" ? "warning" : "info";
}

function refundLine(
  event: TransactionDetailPaymentEvent,
  money: (amount: string) => string,
  t: Translator,
): string {
  // No refund row: below the minimum-refund rule or no refund address — the
  // money waits on the platform for an admin (02 §4.4).
  if (!event.refundStatus) return t("refund.none");
  if (event.refundStatus === "FAILED") return t("refund.FAILED");
  const values = {
    amount: event.refundAmount ? money(event.refundAmount) : "",
    fee: money(event.refundFee ?? "0.00"),
  };
  return event.refundStatus === "CONFIRMED"
    ? t("refund.CONFIRMED", values)
    : t("refund.PENDING", values);
}

function resendLine(
  event: TransactionDetailPaymentEvent,
  role: "seller" | "buyer" | null | undefined,
  stablecoin: string,
  network: BlockchainNetwork | null,
  money: (amount: string) => string,
  t: Translator,
): string {
  if (role !== "buyer") return t("resend.seller");
  const expected = event.expectedAmount ? money(event.expectedAmount) : "";
  if (event.type === "WRONG_TOKEN") {
    // 04 §7.3 (T156): the standard follows the buyer's network (TRC-20 /
    // ERC-20). A record without a network is pre-F8, i.e. TRON.
    return t("resend.WRONG_TOKEN", {
      expected,
      token: stablecoin,
      standard: networkMeta(network ?? BlockchainNetwork.TRON).standard,
    });
  }
  return t("resend.INCORRECT_AMOUNT", { expected });
}

function findLastIndex<T>(items: T[], predicate: (item: T) => boolean): number {
  for (let i = items.length - 1; i >= 0; i--) {
    if (predicate(items[i])) return i;
  }
  return -1;
}
