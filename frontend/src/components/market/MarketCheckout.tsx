"use client";

import { useEffect, useRef, useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { useLocale, useTranslations } from "next-intl";
import { SuspendedScreen } from "@/components/auth/SuspendedScreen";
import { Button, buttonClasses } from "@/components/ui/Button";
import { fetchCheckout } from "@/lib/api/marketTrade";
import { MARKET_PATHS } from "@/lib/market/catalog";
import { asCheckoutCode, CHECKOUT_CODES, withTerms, type PlacedOrder } from "@/lib/market/checkout";
import { attemptsOn, forgetEndedOrders } from "@/lib/market/purchaseAttempt";
import type { Refusal } from "@/lib/market/refusal";
import type { MarketAccess } from "@/lib/market/types";
import { useOpenAttempt, useOrderPlacing, type OrderPlacing } from "@/lib/market/useOrderPlacing";
import { parseNetwork } from "@/lib/utils/blockchain";
import type { ReturnedApproval } from "./CheckoutDelivery";
import { CheckoutForm, RequestLine, Unanswered } from "./CheckoutForm";
import { MarketClosed, MarketFailed, NotFoundBox } from "./MarketAccessScreens";
import { NextOfferCard } from "./NextOfferCard";
import { RefusalText } from "./RefusalText";
import { PageSkeleton, TradeGate, useSecondsLeft, WaitNote } from "./TradeGate";
import { StatusBox } from "./parts";

export interface MarketCheckoutProps {
  /** Biçimi denetlenmiş ilan kimliği; kimlik olamayan adreste `null`. */
  listingId: string | null;
  access: MarketAccess;
}

/** S28 — satın alma onayı (T210, 04 §7.13). */
export function MarketCheckout({ listingId, access }: MarketCheckoutProps) {
  // İzin tek kullanımlıktır; adresten okunur okunmaz silinir (07 §4.7).
  const [approval, setApproval] = useState(readApproval);
  useEffect(() => {
    const params = new URLSearchParams(window.location.search);
    if (!params.has("reAuthToken") && !params.has("walletNetwork")) return;
    window.history.replaceState(window.history.state, "", window.location.pathname);
  }, []);
  return (
    <TradeGate access={access}>
      {(_, userId) =>
        listingId === null ? (
          <NotFoundBox kind="listing" />
        ) : (
          <Loaded
            key={`${userId} ${listingId}`}
            listingId={listingId}
            userId={userId}
            approval={approval}
            onApprovalUsed={() => setApproval(null)}
          />
        )
      }
    </TradeGate>
  );
}

function readApproval(): ReturnedApproval | null {
  if (typeof window === "undefined") return null;
  const params = new URLSearchParams(window.location.search);
  const network = parseNetwork(params.get("walletNetwork"));
  const token = params.get("reAuthToken");
  return network && token ? { network, token } : null;
}

interface PageProps {
  listingId: string;
  userId: string;
  approval: ReturnedApproval | null;
  onApprovalUsed: () => void;
}

/** Sayfanın yerini alan ret: teklif bitti ya da bu ekran bu kişiye kapalı. */
function takesThePage({ code }: Refusal): boolean {
  const known = asCheckoutCode(code);
  return known !== null && ["screen", "gone"].includes(CHECKOUT_CODES[known]);
}

function Loaded(props: PageProps) {
  const { listingId, userId } = props;
  const queryClient = useQueryClient();
  const router = useRouter();
  const locale = useLocale();
  const queryKey = ["market", userId, "checkout", listingId];
  // Yeni tutarı sipariş cevabı getirdi, sayfa onu henüz yeniden okumadı.
  const hasNewTerms = useRef(false);
  const query = useQuery({
    queryKey,
    queryFn: async () => {
      const answer = await fetchCheckout(listingId);
      if (answer.kind === "ok") forgetEndedOrders(userId, listingId, answer.askedAt);
      else if (
        hasNewTerms.current &&
        !(answer.kind === "refused" && takesThePage(answer.refusal))
      ) {
        // Okunamadı: "eski → yeni" ekranda kalır. Tutarı sipariş ucu yine denetler.
        const shown = queryClient.getQueryData<Awaited<ReturnType<typeof fetchCheckout>>>(queryKey);
        if (shown?.kind === "ok") return shown;
      }
      hasNewTerms.current = false;
      return answer;
    },
    retry: false,
    // Eski tutar gösterilmesin: sayfa her açılışta yeniden sorar.
    staleTime: 0,
    gcTime: 0,
  });
  const placing = useOrderPlacing(userId, listingId, {
    onPlaced(order: PlacedOrder) {
      queryClient.setQueryData(["market", userId, "placed", order.orderId], order);
      router.replace(`/${locale}${MARKET_PATHS.order(order.orderId)}`);
    },
    onRefused(refusal, { network }) {
      const { terms } = refusal;
      if (terms) {
        hasNewTerms.current = true;
        queryClient.setQueryData<typeof query.data>(queryKey, (now) =>
          now?.kind === "ok" ? { ...now, data: withTerms(now.data, network, terms) } : now,
        );
      }
      const known = asCheckoutCode(refusal.code);
      if (!takesThePage(refusal) && known && CHECKOUT_CODES[known] !== "wait") {
        void query.refetch();
      }
    },
  });
  const { step } = placing;
  const answer = query.data;

  if (step.kind === "placed") return <PageSkeleton />;
  const isAsking = step.kind !== "idle" && step.kind !== "refused";
  const instead =
    step.kind === "refused" && takesThePage(step.refusal)
      ? step.refusal
      : answer?.kind === "refused" && !isAsking && takesThePage(answer.refusal)
        ? answer.refusal
        : null;
  if (instead) {
    return <Instead refusal={instead} userId={userId} listingId={listingId} placing={placing} />;
  }
  if (answer?.kind === "ok") {
    return (
      <CheckoutForm
        {...props}
        checkout={answer.data}
        placing={placing}
        refreshing={query.isFetching}
        refresh={() => query.refetch()}
      />
    );
  }
  if (isAsking) {
    return (
      <div className="space-y-5">
        <Title />
        <RequestLine attempt={step.attempt} />
        <Unanswered placing={placing} />
      </div>
    );
  }
  if (!answer) return <PageSkeleton />;
  return (
    <LoadRefused
      refusal={answer.kind === "refused" ? answer.refusal : null}
      busy={query.isFetching}
      onRetry={() => void query.refetch()}
    />
  );
}

function Title() {
  const t = useTranslations("marketCheckout");
  return (
    <h1 className="text-2xl font-semibold tracking-[-0.02em] text-fg [overflow-wrap:anywhere]">
      {t("title")}
    </h1>
  );
}

/** MK5 cevap vermedi ya da bekletti: seçilmiş ağ saklıdır, sayfa yeniden sorulur. */
function LoadRefused({
  refusal,
  busy,
  onRetry,
}: {
  refusal: Refusal | null;
  busy: boolean;
  onRetry: () => void;
}) {
  const t = useTranslations("marketCheckout.refusal");
  const tCommon = useTranslations("common");
  const waiting = useSecondsLeft(refusal?.until ?? null) > 0;
  if (!refusal) return <MarketFailed reason="server" onRetry={onRetry} />;
  return (
    <div className="space-y-5">
      <Title />
      <StatusBox
        action={
          <Button
            variant="secondary"
            onClick={onRetry}
            disabled={waiting || busy}
            className="max-lg:h-11"
          >
            {tCommon("retry")}
          </Button>
        }
      >
        <RefusalText t={t} refusal={refusal} />
      </StatusBox>
    </div>
  );
}

/** Teklif artık yok ya da bu kişi bu ekranı kullanamaz. */
function Instead({
  refusal,
  userId,
  listingId,
  placing,
}: {
  refusal: Refusal;
  userId: string;
  listingId: string;
  placing: OrderPlacing;
}) {
  const t = useTranslations("marketCheckout");
  const locale = useLocale();
  const open = useOpenAttempt(userId, listingId);
  const waiting = useSecondsLeft(placing.waitUntil) > 0;
  const code = asCheckoutCode(refusal.code);
  if (code === "ACCOUNT_SUSPENDED") return <SuspendedScreen />;
  if (code === "MARKETPLACE_CLOSED") return <MarketClosed />;
  if (code === "LISTING_NOT_FOUND") return <NotFoundBox kind="listing" />;
  if (code === "OWN_LISTING") {
    return (
      <div className="space-y-5">
        <Title />
        <StatusBox
          action={
            <Link
              href={`/${locale}${MARKET_PATHS.selling}`}
              className={buttonClasses({ variant: "secondary", className: "max-lg:h-11" })}
              data-track="MARKET_SELLING_OPEN"
            >
              {t("sellerPanel")}
            </Link>
          }
        >
          {t("refusal.OWN_LISTING")}
        </StatusBox>
      </div>
    );
  }
  // Teklifi satıştan kaldıran bu kişinin kendi isteği olabilir.
  const attempts = attemptsOn(userId, listingId);
  const placed = attempts.find((a) => a.state === "placed" && a.orderId !== null);
  return (
    <div className="max-w-xl space-y-5">
      <Title />
      {placed ? (
        <StatusBox
          action={
            <Link
              href={`/${locale}${MARKET_PATHS.order(placed.orderId!)}`}
              className={buttonClasses({ className: "max-lg:h-11" })}
              data-track="MARKET_ORDER_OPEN"
            >
              {t("goToOrder")}
            </Link>
          }
        >
          {t("alreadyOrdered")}
        </StatusBox>
      ) : open ? (
        <StatusBox
          action={
            <Button
              onClick={() => placing.check(open)}
              disabled={waiting}
              className="max-lg:h-11"
              data-track="MARKET_ORDER_PLACE"
            >
              {t("checkOrder")}
            </Button>
          }
        >
          {t("requestWithoutAnswer")}
          <RequestLine attempt={open} />
          <WaitNote until={placing.waitUntil} />
        </StatusBox>
      ) : (
        <>
          <StatusBox>
            {t(
              code === "LISTING_TAKEN" ? "refusal.LISTING_TAKEN" : "refusal.LISTING_NOT_AVAILABLE",
            )}
          </StatusBox>
          <NextOfferCard offer={refusal.nextOffer} />
        </>
      )}
    </div>
  );
}
