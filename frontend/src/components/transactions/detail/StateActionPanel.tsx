"use client";

import { useState, type ReactNode } from "react";
import { useTranslations, useLocale } from "next-intl";
import Link from "next/link";
import { Timer } from "lucide-react";
import { ApiError } from "@/lib/api/client";
import { cancelTransaction, type TransactionDetailResponse } from "@/lib/api/transactions";
import type { UserWalletEntry } from "@/lib/api/users";
import { CancelModal, CountdownTimer } from "@/components/common";
import {
  asFreezeReason,
  computeWarningSeconds,
  detailNetwork,
  isActivePartyRow,
  panelRowFor,
  type PanelRole,
  type PanelRow,
} from "./helpers";
import { AcceptForm } from "./AcceptForm";
import { BuyerTradeUrlNotice } from "./BuyerTradeUrlNotice";
import { ConfirmReadyButton } from "./ConfirmReadyButton";
import { ConfirmReceiptButton } from "./ConfirmReceiptButton";
import { DisputeModal } from "./DisputeModal";
import { InventoryHiddenNotice } from "./InventoryHiddenNotice";
import { SellerTradeCta } from "./SellerTradeCta";
import { SettlementNotice } from "./SettlementNotice";
import { tDynamic } from "@/lib/i18n/dynamicKey";

export interface StateActionPanelProps {
  detail: TransactionDetailResponse;
  /**
   * T156 — the viewer's saved addresses (07 §5.1 `wallets[]`). The accept
   * form prefills the refund address of the network the buyer picks.
   */
  profileWallets: readonly UserWalletEntry[];
  defaultSteamTradeUrl: string | null;
  /** T172i — kabul formunda takas bağlantısının sahiplik kontrolü için. */
  viewerSteamId?: string | null;
  isAuthenticated: boolean;
  isSuspended: boolean;
  onRefetch: () => void;
  /**
   * Relative path (locale-less) the public login CTA returns to after Steam
   * auth. Defaults to the id-based detail route; the OPEN_LINK invite page
   * passes `/invite/:token` so the visitor lands back on the invite as a
   * prospective buyer. The auth flow reads this as the `returnUrl` query
   * param and prepends the locale (auth/callback localePath).
   */
  loginReturnTo?: string;
}

/**
 * 04 §7.3 — S07 State × Role aksiyon paneli (v3.0).
 *
 * The matrix itself lives in `helpers.panelRowFor`: every (status × role) pair
 * resolves to exactly one {@link PanelRow}, and this file renders exactly one
 * branch per row. Splitting the classification from the rendering is what makes
 * the matrix checkable — `StateActionPanel.matrix.test.ts` walks every cell and
 * fails on an unclassified one, instead of a new status quietly falling through
 * to an empty action area (the failure mode REFUNDED had actually been in, and
 * the one T134's validation recorded for the timeline as observation G1).
 *
 * Three shapes of row:
 *   • Self-contained — frozen, unwound, public, completed. Return their own
 *     block (or null) and no secondary actions.
 *   • Active party rows — share the countdown + primary action + secondary
 *     (cancel / dispute) frame.
 *   • Rows whose mechanics need state of their own (a mutation, a modal) live
 *     in sibling components, the way CREATED × buyer already did with
 *     `AcceptForm`: `ConfirmReadyButton`, `ConfirmReceiptButton`,
 *     `SellerTradeCta`, `SettlementNotice`.
 *
 * Suspended override (04 §7.3): every button is disabled and the read-only
 * banner is rendered above by `SuspendedBanner`; here `isSuspended` only
 * controls activation.
 */
/** Whose move each deadline waits for (timeout.type → acting party). */
const COUNTDOWN_ACTOR: Record<string, PanelRole> = {
  accept: "buyer",
  seller_confirm: "seller",
  payment: "buyer",
  delivery: "seller",
};

export function StateActionPanel({
  detail,
  profileWallets,
  defaultSteamTradeUrl,
  viewerSteamId,
  isAuthenticated,
  isSuspended,
  onRefetch,
  loginReturnTo,
}: StateActionPanelProps) {
  const t = useTranslations("transactionDetail.actions");
  const locale = useLocale();
  const [cancelOpen, setCancelOpen] = useState(false);
  const [cancelError, setCancelError] = useState<string | null>(null);
  const [cancelling, setCancelling] = useState(false);
  const [disputeOpen, setDisputeOpen] = useState(false);

  const { status, timeout, userRole, availableActions } = detail;
  const role: PanelRole | null = userRole ?? null;
  const row = panelRowFor(status, role);

  // 04 §7.3 FLAGGED / EMERGENCY_HOLD — every action off; the banner is already
  // rendered by FlagHoldBanner, so all that belongs here is the frozen clock.
  if (row === "frozen") {
    return (
      <div className="rounded-[var(--radius-card)] border border-line bg-surface-2 p-4 text-sm text-fg">
        {t("frozenInfo")}
        {timeout && (
          <div className="mt-2">
            <CountdownTimer
              deadline={timeout.expiresAt}
              warningThresholdSeconds={computeWarningSeconds(timeout)}
              frozen
              frozenReason={asFreezeReason(timeout.frozenReason)}
            />
          </div>
        )}
      </div>
    );
  }

  // 04 §7.3 CANCELLED_* (and REFUNDED, 07 §7.5) — the record, not an action
  // area. CancelInfoBlock owns that surface at page level; a LATE_PAYMENT note
  // comes from PaymentEventBanners.
  if (row === "unwound") return null;

  // A status the matrix has never been taught. Rendering nothing is the safe
  // half of the answer; the loud half is the matrix guard.
  if (row === "unclassified") return null;

  if (row === "publicNoAction") return null;

  // 04 §7.3 public varyant — scoped to CREATED (07 §7.5).
  if (row === "publicCreated") {
    // The auth flow reads `returnUrl` (login + callback both) and prepends the
    // locale on success; pass a locale-less relative path.
    const returnTarget = loginReturnTo ?? `/transactions/${detail.id}`;
    return (
      <div className="space-y-3 rounded-[var(--radius-card)] border border-accent/30 bg-accent-soft p-4">
        <p className="text-sm text-fg">{t("public.acceptHint")}</p>
        <Link
          href={`/${locale}/auth/login?returnUrl=${encodeURIComponent(returnTarget)}`}
          className="inline-flex items-center justify-center rounded-[var(--radius-control)] bg-accent px-4 h-10 text-sm font-medium text-accent-fg transition-colors hover:bg-accent-hover disabled:cursor-not-allowed disabled:opacity-45"
        >
          {t("public.loginCta")}
        </Link>
      </div>
    );
  }

  // 04 §7.3 COMPLETED — SellerPayoutSummary carries the seller's breakdown at
  // page level; this is the one-line confirmation next to it.
  if (row === "completedSeller" || row === "completedBuyer") {
    return (
      <div
        className="rounded-[var(--radius-control)] border border-success/30 bg-success-soft p-3 text-sm text-success-text"
        role="status"
      >
        {row === "completedSeller" ? t("completed.seller") : t("completed.buyer")}
      </div>
    );
  }

  async function handleCancelConfirm(reason: string) {
    setCancelling(true);
    setCancelError(null);
    try {
      await cancelTransaction(detail.id, { reason });
      setCancelOpen(false);
      onRefetch();
    } catch (err) {
      if (err instanceof ApiError) {
        setCancelError(tDynamic(t, `cancelErrors.${err.code}`, t("cancelErrors.generic")));
      } else {
        setCancelError(t("cancelErrors.generic"));
      }
    } finally {
      setCancelling(false);
    }
  }

  // T172i — a cancel button that can never be pressed (and says nothing) is
  // hidden; the one disabled case that matters, the buyer after paying, keeps
  // its button and states the reason below it (04 §7.3).
  const cancelButtonShown =
    availableActions.canCancel === true ||
    (row === "paymentReceivedBuyer" && availableActions.canCancel != null);
  const cancelButtonEnabled = Boolean(availableActions.canCancel) && !isSuspended && !cancelling;
  // T92 — server's `canDispute` flag drives both visibility and enablement.
  // The button is shown whenever the server surfaces the flag (i.e. the
  // user is the buyer + transaction is in a disputable state — 02 §10.2)
  // and enabled only when it's true + the session isn't suspended.
  // T172i (Düşük 6) — disputes are the buyer's tool (02 §10.2); the seller
  // always got a greyed-out button with no reason, so it is not shown to them.
  const disputeButtonShown =
    role === "buyer" && (availableActions.canDispute === true || Boolean(detail.dispute));
  const disputeButtonEnabled = Boolean(availableActions.canDispute) && !isSuspended;

  // 04 §7.3 PAYMENT_RECEIVED — the cancel asymmetry, both halves. The seller may
  // still walk away (02 §7), so their modal carries the consequence; the buyer
  // may not, and 04 §7.3 asks for the reason to be stated rather than left as a
  // greyed-out button with no explanation.
  const cancelRefundWarning =
    row === "paymentReceivedSeller" ? t("paymentReceived.seller.cancelWarning") : undefined;
  const cancelDisabledReason =
    row === "paymentReceivedBuyer" && cancelButtonShown && !isSuspended
      ? t("paymentReceived.buyer.cannotCancel")
      : null;
  const disputeDisabledReason =
    disputeButtonShown && !availableActions.canDispute && !isSuspended
      ? t("disputeDisabled.active")
      : null;

  // 04 §7.3 ITEM_DELIVERED — the settlement window owns its own countdown
  // (labelled, day/hour) for the seller and the buyer gets none at all, so the
  // generic timer at the top of the frame is suppressed for both.
  const showFrameCountdown =
    Boolean(timeout) &&
    row !== "itemDeliveredSeller" &&
    row !== "itemDeliveredBuyer" &&
    // T172i (Orta 23) — the payment block carries the one countdown the buyer
    // needs while paying; a second timer here showed the same deadline twice.
    !(row === "sellerConfirmedBuyer" && detail.payment);

  return (
    <div className="space-y-4">
      {showFrameCountdown && timeout && (
        <div
          className="flex items-center gap-3 rounded-[var(--radius-control)] border border-line bg-surface p-3"
          data-testid="frame-countdown"
        >
          <Timer className="h-4 w-4 text-fg-muted" aria-hidden="true" />
          {/* T172i — whose clock it is (accept / ready / payment / delivery). */}
          <span className="text-sm text-fg-muted">
            {tDynamic(
              t,
              // T172i doğrulama S4-6 — süre izleyicinin kendisininse "sizin" dili.
              COUNTDOWN_ACTOR[timeout.type] === role
                ? `countdownForYou.${timeout.type}`
                : `countdownFor.${timeout.type}`,
              t("countdownLabel"),
            )}
          </span>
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
              className="shrink-0 whitespace-nowrap"
            />
          )}
        </div>
      )}

      {/* T172g (07 §7.6c) — Steam rejected the buyer's trade link; delivery
          and payout wait for a new one. Above the primary action because it
          blocks whatever that action is waiting for. */}
      {role === "buyer" && detail.buyerTradeUrlInvalidSince && (
        <BuyerTradeUrlNotice
          transactionId={detail.id}
          isSuspended={isSuspended}
          onSaved={onRefetch}
        />
      )}

      <PrimaryActionPanel
        row={row}
        detail={detail}
        profileWallets={profileWallets}
        defaultSteamTradeUrl={defaultSteamTradeUrl}
        viewerSteamId={viewerSteamId}
        isAuthenticated={isAuthenticated}
        isSuspended={isSuspended}
        onAccepted={onRefetch}
      />

      {isActivePartyRow(row) && (cancelButtonShown || disputeButtonShown) && (
        <div className="space-y-2 border-t border-line pt-3">
          <div className="flex flex-wrap gap-2">
            {cancelButtonShown && (
              <button
                type="button"
                disabled={!cancelButtonEnabled}
                data-track="TX_CANCEL_OPEN"
                onClick={() => setCancelOpen(true)}
                className="rounded-[var(--radius-control)] border border-danger/30 bg-surface px-3 py-1.5 text-sm font-medium text-danger-text hover:bg-danger-soft disabled:cursor-not-allowed disabled:opacity-50"
              >
                {t("cancel")}
              </button>
            )}
            {disputeButtonShown && (
              <button
                type="button"
                disabled={!disputeButtonEnabled}
                data-track="DISPUTE_OPEN"
                onClick={() => setDisputeOpen(true)}
                className="rounded-[var(--radius-control)] border border-warning/30 bg-surface px-3 py-1.5 text-sm font-medium text-warning-text hover:bg-warning-soft disabled:cursor-not-allowed disabled:opacity-50"
              >
                {t("dispute")}
              </button>
            )}
          </div>
          {cancelDisabledReason && (
            <p className="text-xs text-fg-muted" data-testid="cancel-disabled-reason">
              {cancelDisabledReason}
            </p>
          )}
          {disputeDisabledReason && (
            <p className="text-xs text-fg-muted" data-testid="dispute-disabled-reason">
              {disputeDisabledReason}
            </p>
          )}
        </div>
      )}

      <CancelModal
        open={cancelOpen}
        refundDescription={cancelRefundWarning}
        onConfirm={handleCancelConfirm}
        onClose={() => {
          if (!cancelling) {
            setCancelOpen(false);
            setCancelError(null);
          }
        }}
      />
      {cancelError && (
        <p
          className="rounded-[var(--radius-control)] border border-danger/30 bg-danger-soft p-2 text-sm text-danger-text"
          role="alert"
        >
          {cancelError}
        </p>
      )}
      <DisputeModal
        open={disputeOpen}
        transactionId={detail.id}
        disputableTypes={availableActions.disputableTypes ?? undefined}
        onClose={() => {
          setDisputeOpen(false);
          onRefetch();
        }}
      />
    </div>
  );
}

interface PrimaryActionPanelProps {
  row: PanelRow;
  detail: TransactionDetailResponse;
  profileWallets: readonly UserWalletEntry[];
  defaultSteamTradeUrl: string | null;
  /** T172i — kabul formunda takas bağlantısının sahiplik kontrolü için. */
  viewerSteamId?: string | null;
  isAuthenticated: boolean;
  isSuspended: boolean;
  onAccepted: () => void;
}

/**
 * One branch per active party row of the 04 §7.3 matrix. The switch is
 * exhaustive over the rows `isActivePartyRow` admits; anything else is handled
 * by the caller before this component is reached.
 */
function PrimaryActionPanel({
  row,
  detail,
  profileWallets,
  defaultSteamTradeUrl,
  viewerSteamId,
  isAuthenticated,
  isSuspended,
  onAccepted,
}: PrimaryActionPanelProps) {
  const t = useTranslations("transactionDetail.actions");
  const { availableActions } = detail;
  // 07 §7.5 — `buyerInventoryVisible` is tri-state. `undefined` means the read
  // has not happened yet (before the seller confirms readiness) and must not be
  // reported as "hidden", so the check is strict.
  const inventoryHidden = detail.buyerInventoryVisible === false;

  switch (row) {
    // CREATED — buyer gets the Accept form, seller waits.
    case "createdBuyer": {
      const cantAccept = !availableActions.canAccept;
      return (
        <AcceptForm
          transactionId={detail.id}
          acceptedNetworks={detail.acceptedNetworks}
          networkQuotes={detail.networkQuotes}
          stablecoin={detail.stablecoin}
          profileWallets={profileWallets}
          defaultSteamTradeUrl={defaultSteamTradeUrl}
          viewerSteamId={viewerSteamId}
          disabled={cantAccept || isSuspended || !isAuthenticated}
          disabledReason={
            isSuspended
              ? t("suspendedReadOnly")
              : cantAccept
                ? t("created.buyer.cannotAcceptReason")
                : undefined
          }
          onAccepted={onAccepted}
        />
      );
    }
    case "createdSeller":
      return <InfoBox>{t("created.seller")}</InfoBox>;

    // ACCEPTED — the seller's readiness confirmation is the awaited action.
    case "acceptedSeller":
      return (
        <ConfirmReadyButton
          transactionId={detail.id}
          canConfirmReady={Boolean(availableActions.canConfirmReady)}
          isSuspended={isSuspended}
          onConfirmed={onAccepted}
        />
      );
    case "acceptedBuyer":
      return <InfoBox>{t("accepted.buyer")}</InfoBox>;

    // SELLER_CONFIRMED — the deposit address is open to the buyer, who sees it
    // in PaymentInfoBlock at page level (04 §7.3 "Ödeme Bilgileri Bölümü").
    // The panel carries the waiting message and, for both parties, the standing
    // "no inventory evidence" condition if it applies.
    case "sellerConfirmedSeller":
      return (
        <div className="space-y-3">
          <InfoBox>{t("sellerConfirmed.seller")}</InfoBox>
          {inventoryHidden && <InventoryHiddenNotice role="seller" />}
        </div>
      );
    case "sellerConfirmedBuyer":
      return (
        <div className="space-y-3">
          <InfoBox>{t("sellerConfirmed.buyer")}</InfoBox>
          {inventoryHidden && <InventoryHiddenNotice role="buyer" />}
        </div>
      );

    // PAYMENT_RECEIVED — 04 §7.3's most critical state: the money is escrowed
    // and the awaited action is the seller's Steam trade.
    case "paymentReceivedSeller":
      return (
        <div className="space-y-3">
          <SellerTradeCta tradeUrl={detail.steamTradeOfferUrl} item={detail.item} />
          {inventoryHidden && <InventoryHiddenNotice role="seller" />}
        </div>
      );
    case "paymentReceivedBuyer":
      return (
        <div className="space-y-3">
          <ConfirmReceiptButton
            transactionId={detail.id}
            sellerName={detail.seller.displayName}
            itemName={detail.item.name}
            canConfirmReceipt={Boolean(availableActions.canConfirmReceipt)}
            isSuspended={isSuspended}
            onConfirmed={onAccepted}
          />
          {inventoryHidden && <InventoryHiddenNotice role="buyer" />}
        </div>
      );

    // ITEM_DELIVERED — the settlement window (02 §4.5.1).
    case "itemDeliveredSeller":
      return (
        <SettlementNotice role="seller" timeout={detail.timeout} network={detailNetwork(detail)} />
      );
    case "itemDeliveredBuyer":
      return <SettlementNotice role="buyer" timeout={detail.timeout} />;

    default:
      return null;
  }
}

/** The "nothing to do, here is why" box the four waiting cells share. */
function InfoBox({ children }: { children: ReactNode }) {
  return (
    <div className="rounded-[var(--radius-control)] border border-accent/30 bg-accent-soft p-3 text-sm text-accent-text">
      {children}
    </div>
  );
}
