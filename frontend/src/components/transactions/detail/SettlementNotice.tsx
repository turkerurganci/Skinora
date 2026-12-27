"use client";

import { useLocale, useTranslations } from "next-intl";
import type { TransactionDetailTimeout } from "@/lib/api/transactions";
import { CountdownTimer } from "@/components/common";
import { formatDate } from "@/lib/utils/format";
import { asFreezeReason, computeWarningSeconds } from "./helpers";
import type { PanelRole } from "./helpers";
import type { BlockchainNetwork } from "@/types/enums";
import { PayoutSourceNotice } from "@/components/masak";
import { useNow } from "@/lib/hooks/useNow";

export interface SettlementNoticeProps {
  role: PanelRole;
  /**
   * The detail `timeout` block. In ITEM_DELIVERED the backend emits
   * `type: "settlement"` with `expiresAt = PayoutEligibleAt` (07 §7.5) — a
   * countdown, not a deadline: when it elapses nothing is cancelled, the payout
   * simply becomes eligible for its final check (02 §4.5.1).
   */
  timeout?: TransactionDetailTimeout | null;
  /**
   * T167 — the transaction's network; the seller view names the address the
   * payout will leave from, so it can be declared to an exchange before it
   * lands (Tedbirler Yönetmeliği m. 24/A-6). Ignored in the buyer view.
   */
  network?: BlockchainNetwork | null;
}

/**
 * 04 §7.3 ITEM_DELIVERED — the settlement window, for both roles.
 *
 * The transaction stays open at least 7 days after delivery because Steam keeps
 * trades reversible for 7 (02 §4.5.1); after that the payout waits for the item
 * to reach the buyer's unprotected context (2) and be seen there on two reads
 * ≥ 10 minutes apart (T172g, T172r). The date shown is therefore the EARLIEST one
 * (PayoutEligibleAt), never a promise. 04 §7.3 makes explaining that a requirement
 * rather than a nicety: without it the seller reads the wait as a missing
 * payment and opens a support ticket.
 *
 * The two roles get materially different messages, and the difference is the
 * point:
 *   • Seller — when the money arrives, plus why it is not here yet. The
 *     countdown is theirs; 04 §7.3 asks for day/hour granularity, which is what
 *     `CountdownTimer`'s verbose format already produces past the 24h mark.
 *   • Buyer — a GUARANTEE, not a warning: if the seller reverses the trade
 *     inside this window, the money comes back. No countdown: they are not
 *     waiting for anything, and a ticking clock would read as a deadline of
 *     their own.
 */
export function SettlementNotice({ role, timeout, network }: SettlementNoticeProps) {
  const t = useTranslations("transactionDetail.actions.itemDelivered");
  const locale = useLocale();
  const now = useNow();

  if (role === "buyer") {
    return (
      <div
        className="space-y-1 rounded-[var(--radius-control)] border border-success/30 bg-success-soft p-3 text-sm text-success-text"
        role="status"
        data-testid="settlement-notice-buyer"
      >
        <p className="font-medium">{t("buyer.title")}</p>
        <p>{t("buyer.guarantee")}</p>
      </div>
    );
  }

  // The block is emitted only while a settlement countdown exists; a delivered
  // transaction whose PayoutEligibleAt was never armed has no date to promise,
  // so the dated sentence is dropped rather than filled with a placeholder.
  const payoutDate = timeout?.expiresAt ? formatDate(timeout.expiresAt, locale) : null;

  return (
    <div
      className="space-y-2 rounded-[var(--radius-control)] border border-success/30 bg-success-soft p-3 text-sm text-success-text"
      role="status"
      data-testid="settlement-notice-seller"
    >
      <p className="font-medium">
        {payoutDate ? t("seller.titleWithDate", { date: payoutDate }) : t("seller.title")}
      </p>
      <p className="text-success-text">{t("seller.explanation")}</p>
      {timeout && !timeout.frozen && Date.parse(timeout.expiresAt) <= now && (
        // T172i — the window has closed but the payout waits for the last
        // checks (02 §4.5.1); a red "time is up" read like a failure.
        <p className="text-fg" data-testid="settlement-checking">
          {t("seller.checking")}
        </p>
      )}
      {timeout && (timeout.frozen || Date.parse(timeout.expiresAt) > now) && (
        <div className="flex items-center gap-2">
          <span className="text-xs font-medium uppercase text-fg-muted">
            {t("seller.countdownLabel")}
          </span>
          {/* A frozen window must not tick: 05 §4.5 stops the clock during a
              maintenance / outage freeze, and a running countdown would promise
              a payout date the platform is not counting down to. */}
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
              format="verbose"
            />
          )}
        </div>
      )}
      {network && <PayoutSourceNotice network={network} collapsible />}
    </div>
  );
}
