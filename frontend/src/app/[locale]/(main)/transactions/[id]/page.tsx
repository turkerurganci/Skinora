"use client";

import { use, useEffect } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { useTranslations } from "next-intl";
import { ApiError } from "@/lib/api/client";
import { useAuthStore } from "@/lib/stores/auth-store";
import { useTransactionDetail } from "@/lib/hooks/useTransactionDetail";
import { useMyProfile } from "@/lib/hooks/useMyProfile";
import { useTransactionRealtime } from "@/lib/hooks/useTransactionRealtime";
import {
  ErrorState,
  ItemCard,
  Skeleton,
  SlowLoadingHint,
  TransactionTimeline,
} from "@/components/common";
import { SuspendedBanner } from "@/components/dashboard";
import {
  CancelInfoBlock,
  DetailHeader,
  DisputeBlock,
  FlagHoldBanner,
  InviteLinkBlock,
  PartiesPanel,
  PaymentEventBanners,
  PaymentInfoBlock,
  SellerPayoutSummary,
  StateActionPanel,
  TransactionInfoPanel,
} from "@/components/transactions/detail";
import { isTargetedInvite } from "@/components/transactions/detail/InviteLinkBlock";
import { TransactionStatus } from "@/types/enums";
import {
  detailNetwork,
  isCancelledStatus,
  isEmergencyHold,
} from "@/components/transactions/detail/helpers";

interface TransactionDetailPageProps {
  params: Promise<{ id: string }>;
}

/**
 * S07 — İşlem Detay (04 §7.3). Platformun en karmaşık tekil ekranı:
 *
 *   • Sabit layout: header + timeline + (item + info + parties).
 *   • State × role action panel — 12 state × seller/buyer + public surface.
 *   • Conditional panels: paymentInfo (buyer SELLER_CONFIRMED — 04 §7.3), payout
 *     (seller COMPLETED), cancelInfo (CANCELLED_*), flag/hold banners,
 *     dispute, invite link, payment edge case banners.
 *   • Suspended session override: banner + tüm aksiyonlar disabled.
 *
 * Real-time updates: `useTransactionRealtime(id)` joins the per-transaction
 * SignalR room (T96 — 07 §11.1). Global cache invalidation for every event
 * lives in `RealtimeProvider`; the hook keeps room membership tight to the
 * mounted detail surface so the server stops pushing once the user navigates
 * away.
 *
 * Known limitations (T-future devir):
 *   K1 — Dispute UI (T92) wired: StateActionPanel "İtiraz Et" → C07
 *        modal; DisputeBlock "TX Hash Gir" / "Admin'e İlet" → C07 modal
 *        in existing-dispute resume mode.
 *   K2 — İade adresi "Değiştir" linki disabled. Backend AcceptRequest tek
 *        adres alanı + cooldown check yapıyor; per-transaction override
 *        field T-future.
 */
export default function TransactionDetailPage({ params }: TransactionDetailPageProps) {
  const { id } = use(params);
  const t = useTranslations("transactionDetail");
  const queryClient = useQueryClient();

  const isAuthenticated = useAuthStore((s) => s.isAuthenticated);
  const isSuspended = useAuthStore((s) => s.isSuspended);

  const detail = useTransactionDetail(id);
  const profile = useMyProfile(isAuthenticated);

  useTransactionRealtime(id);

  // T172i (Düşük 7) — the tab and history name the item, not just "Skinora".
  const itemName = detail.data?.item.name;
  useEffect(() => {
    if (itemName) document.title = `${itemName} · Skinora`;
  }, [itemName]);

  function handleRefetch() {
    queryClient.invalidateQueries({ queryKey: ["transactions", "detail", id] });
  }

  if (detail.isLoading) {
    return (
      <div className="mx-auto w-full max-w-6xl space-y-4 px-4 py-6">
        <Skeleton className="h-10 w-2/3" />
        <Skeleton className="h-12 w-full" />
        <Skeleton className="h-64 w-full" />
        <Skeleton className="h-32 w-full" />
        <SlowLoadingHint />
      </div>
    );
  }

  if (detail.error instanceof ApiError) {
    if (detail.error.status === 404) {
      return (
        <ErrorState
          kind="notFound"
          title={t("errors.notFound.title")}
          message={t("errors.notFound.message")}
        />
      );
    }
    if (detail.error.status === 403) {
      return (
        <ErrorState
          kind="forbidden"
          title={t("errors.forbidden.title")}
          message={t("errors.forbidden.message")}
        />
      );
    }
  }

  // T172i S3-2 (tur Orta 5) — 500 / çevrimdışı / 401 / 429 ayrı metin: tür hatadan çıkar.
  if (detail.isError || !detail.data) {
    return <ErrorState error={detail.error ?? undefined} onRetry={() => detail.refetch()} />;
  }

  const data = detail.data;
  const status = data.status;
  const role = data.userRole;
  const cancelled = isCancelledStatus(status);
  const emergencyHold = isEmergencyHold(status);
  // T156 — the chosen network (null before acceptance): labels, the TRON fee
  // line and the explorer each block links to.
  const network = detailNetwork(data);
  // 04 §7.3 SELLER_CONFIRMED — the deposit address is revealed to the buyer only
  // once the seller has confirmed readiness (02 §2.2 step 3).
  const showPaymentInfo =
    role === "buyer" && data.payment && status === TransactionStatus.SELLER_CONFIRMED;
  const showSellerPayout =
    role === "seller" && data.sellerPayout && status === TransactionStatus.COMPLETED;
  // T172i (Orta 17) — the server sends `inviteInfo` only while no buyer is
  // bound; a listing aimed at a registered Steam ID has its buyer bound at
  // creation and got nothing to share. Its link is the detail page itself
  // (02 §6.1), which only that account can accept from.
  const inviteInfo =
    role === "seller" && status === TransactionStatus.CREATED
      ? (data.inviteInfo ?? {
          inviteUrl: `/transactions/${data.id}`,
          buyerRegistered: false,
          buyerNotified: false,
        })
      : null;

  const timelineStatus =
    // WP6a (T135-TimelineHoldPreviousStatus) — EMERGENCY_HOLD is an overlay,
    // not a step, so the timeline draws the status the transaction is held AT
    // (`holdInfo.previousStatus`, 07 §7.5); the constant is the fallback for a
    // hold with no recorded previous status.
    status === "EMERGENCY_HOLD"
      ? ((data.holdInfo?.previousStatus as TransactionStatus | undefined) ??
        TransactionStatus.SELLER_CONFIRMED)
      : (status as TransactionStatus);

  return (
    <div className="mx-auto w-full max-w-6xl space-y-5 px-4 py-6 sm:py-8">
      {isSuspended && <SuspendedBanner />}

      <DetailHeader
        id={data.id}
        status={status}
        itemName={data.item.name}
        role={role ?? null}
        refundStatus={data.cancelInfo?.refundStatus ?? "UNKNOWN"}
      />

      <div className="surface-card px-4 py-4 sm:px-6">
        <TransactionTimeline
          status={timelineStatus}
          cancelled={cancelled}
          flagged={status === TransactionStatus.FLAGGED || emergencyHold}
          stoppedAtStatus={
            (data.cancelInfo?.statusAtCancellation as TransactionStatus | undefined) ?? null
          }
        />
      </div>

      {/* T172i — the action column comes first in the DOM, so on a phone the
          viewer reaches "what do I do now" before the item and price cards;
          on wide screens the item, figures and parties sit in a side column. */}
      <div className="grid grid-cols-1 items-start gap-5 lg:grid-cols-[minmax(0,1fr)_360px]">
        <div className="min-w-0 space-y-4">
          {emergencyHold && <FlagHoldBanner holdInfo={data.holdInfo} />}
          {!emergencyHold && data.flagInfo && <FlagHoldBanner flagInfo={data.flagInfo} />}

          {data.paymentEvents && data.paymentEvents.length > 0 && (
            <PaymentEventBanners
              events={data.paymentEvents}
              stablecoin={data.stablecoin}
              cancelled={cancelled}
              network={network}
              role={role}
              awaitingPayment={status === TransactionStatus.SELLER_CONFIRMED}
            />
          )}

          {showPaymentInfo && data.payment && (
            <PaymentInfoBlock
              payment={data.payment}
              timeout={data.timeout}
              network={network}
              price={data.price}
              commissionAmount={data.commissionAmount}
              networkFeeAmount={data.networkFeeAmount}
            />
          )}

          {showSellerPayout && data.sellerPayout && (
            <SellerPayoutSummary
              payout={data.sellerPayout}
              stablecoin={data.stablecoin}
              network={network}
            />
          )}

          {cancelled && data.cancelInfo && (
            <CancelInfoBlock
              cancelInfo={data.cancelInfo}
              refund={data.refund}
              stablecoin={data.stablecoin}
              network={network}
              viewerRole={role ?? null}
            />
          )}

          {data.dispute && (
            <DisputeBlock
              transactionId={data.id}
              dispute={data.dispute}
              isSuspended={isSuspended}
            />
          )}
          {inviteInfo && <InviteLinkBlock inviteInfo={inviteInfo} />}

          {/* T172i (Orta 21) — on hold or under review the banner above says it
              all; the panel only repeated "actions are disabled" under it. */}
          {!emergencyHold && status !== TransactionStatus.FLAGGED && (
            <StateActionPanel
              detail={data}
              profileWallets={profile.data?.wallets ?? []}
              defaultSteamTradeUrl={profile.data?.steamTradeUrl ?? null}
              viewerSteamId={profile.data?.steamId ?? null}
              isAuthenticated={isAuthenticated}
              isSuspended={isSuspended}
              onRefetch={handleRefetch}
            />
          )}
        </div>

        <aside className="min-w-0 space-y-4" aria-label={t("asideLabel")}>
          <ItemCard
            item={{
              steamItemId: data.item.assetId ?? "",
              name: data.item.name,
              type: data.item.type,
              wear: data.item.wear,
              imageUrl: data.item.imageUrl,
              tradeable: true,
            }}
            variant="detailed"
          />
          <TransactionInfoPanel detail={data} />
          {role && (
            <PartiesPanel
              seller={data.seller}
              buyer={data.buyer}
              viewerRole={role}
              buyerTargeted={inviteInfo ? isTargetedInvite(inviteInfo) : false}
            />
          )}
        </aside>
      </div>
    </div>
  );
}
