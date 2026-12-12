import { useTranslations } from "next-intl";
import { AlertTriangle, Info } from "lucide-react";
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
 * - INCORRECT_AMOUNT: warning (eksik tutar iade)
 * - EXCESS_AMOUNT: info (fazla tutar iade, işlem devam)
 * - WRONG_TOKEN: warning (yanlış token iade)
 * - LATE_PAYMENT: info (cancelled state'te gösterilir — spec)
 *
 * T172i validation round 1: the card is neutral; only the problem line (title
 * + icon) and the left stripe carry the warning / info tone, the timeline is
 * neutral text. Received and refunded amounts are in the event's own token
 * (S1-1); a token outside the allowlist is printed without a unit.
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
        // S1-1 — what arrived and what goes back are in the EVENT's token; only
        // the expected amount is in the transaction's own stablecoin.
        const unit = eventUnit(event, stablecoin);
        const money = (amount: string) => (unit ? formatStablecoin(amount, unit) : amount);
        const expected = (amount: string) => formatStablecoin(amount, stablecoin);
        const Icon = variant === "warning" ? AlertTriangle : Info;
        return (
          <div
            key={`${event.type}-${event.occurredAt}-${idx}`}
            className={cn(
              // Calm card: only the problem line carries the warning / info
              // tone; the timeline below it reads in neutral text.
              "rounded-[var(--radius-control)] border border-l-4 border-line bg-surface p-3 text-sm text-fg-muted",
              variant === "warning" ? "border-l-warning" : "border-l-accent",
            )}
            role={variant === "warning" ? "alert" : "status"}
            data-testid="payment-event"
          >
            <p
              className={cn(
                "flex items-center gap-2 font-semibold",
                variant === "warning" ? "text-warning-text" : "text-accent-text",
              )}
              data-testid="payment-event-title"
            >
              <Icon className="h-4 w-4 shrink-0" aria-hidden="true" />
              <span>{tDynamicOrKey(t, `${event.type}.title`)}</span>
            </p>
            <ol className="mt-1.5 space-y-1 pl-6">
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
                {reasonLine(event, unit, stablecoin, expected, t)}
              </li>
              <li
                className={cn(event.refundStatus === "FAILED" && "text-danger-text")}
                data-testid="payment-event-refund"
              >
                {refundLine(event, money, t)}
                {event.refundTxHash && (
                  <span className="ml-1 inline-flex items-center gap-1 font-mono text-xs">
                    <span>{t("refundTxHashLabel")}:</span>
                    <TxHashLink txHash={event.refundTxHash} network={network} />
                  </span>
                )}
              </li>
              {idx === lastResendIndex && (
                <li className="font-medium text-fg" data-testid="payment-event-resend">
                  {resendLine(event, role, stablecoin, network, expected, t)}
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

/**
 * T172i S1-1 — the unit to print next to the event's amounts. The response
 * names the event's token; a wrong-token event without one is a token outside
 * the allowlist, printed without a unit (never as the transaction's token). An
 * event from a response predating the field falls back to the transaction's
 * stablecoin, except a wrong-token one.
 */
function eventUnit(event: TransactionDetailPaymentEvent, stablecoin: string): string | null {
  if (event.token) return event.token;
  return event.type === "WRONG_TOKEN" ? null : stablecoin;
}

function reasonLine(
  event: TransactionDetailPaymentEvent,
  unit: string | null,
  stablecoin: string,
  expected: (amount: string) => string,
  t: Translator,
): string {
  if (event.type === "WRONG_TOKEN" && unit) {
    return t("reason.WRONG_TOKEN_NAMED", { token: unit, accepted: stablecoin });
  }
  return tDynamic(t, `reason.${event.type}`, t("unknown.body"), {
    expected: event.expectedAmount ? expected(event.expectedAmount) : "",
  });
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
  expectedMoney: (amount: string) => string,
  t: Translator,
): string {
  if (role !== "buyer") return t("resend.seller");
  const expected = event.expectedAmount ? expectedMoney(event.expectedAmount) : "";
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
