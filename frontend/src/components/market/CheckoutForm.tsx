"use client";

import { useId, useRef, useState, type ReactNode } from "react";
import { useQueryClient } from "@tanstack/react-query";
import Link from "next/link";
import { useLocale, useTranslations } from "next-intl";
import { Spinner } from "@/components/common/LoadingState";
import { Button, buttonClasses } from "@/components/ui/Button";
import { ItemImage } from "@/components/ui/ItemImage";
import { useMyProfile } from "@/lib/hooks/useMyProfile";
import { MARKET_PATHS, asItemExterior } from "@/lib/market/catalog";
import {
  asCheckoutCode,
  CHECKOUT_CODES,
  sameTerms,
  termsOf,
  type Checkout,
} from "@/lib/market/checkout";
import { formatMarketAmount, formatMarketPrice, formatWear } from "@/lib/market/format";
import {
  openAttempt,
  rememberedNetwork,
  rememberNetwork,
  type PurchaseAttempt,
} from "@/lib/market/purchaseAttempt";
import { readRefusal, type OrderTerms, type Refusal } from "@/lib/market/refusal";
import { useOpenAttempt, type OrderPlacing } from "@/lib/market/useOrderPlacing";
import { formatPercent } from "@/lib/utils/format";
import { CheckoutDelivery, type ReturnedApproval } from "./CheckoutDelivery";
import { marketNetworkLabel, NetworkChoice } from "./NetworkChoice";
import { SellerLink } from "./OfferList";
import { ItemVariant } from "./ProductCard";
import { RefusalText } from "./RefusalText";
import { SellerMetrics } from "./SellerMetrics";
import { useSecondsLeft, useWhenOver, WaitNote } from "./TradeGate";
import { StatusBox, WearBar } from "./parts";

type Missing = "network" | "tradeUrl" | "refund";

export interface CheckoutFormProps {
  listingId: string;
  userId: string;
  checkout: Checkout;
  placing: OrderPlacing;
  /** MK5 yeniden soruluyor: ekrandaki tutar birazdan değişebilir. */
  refreshing: boolean;
  refresh: () => Promise<unknown>;
  approval: ReturnedApproval | null;
  onApprovalUsed: () => void;
}

/**
 * S28'in kendisi: eşya, ağ, teslim ve iade, ödeme özeti (04 §7.13).
 *
 * ⚠ PARA: sonucu bilinmeyen bir istek varken (`locked`) sayfa yalnız onu gösterir
 * ve yalnız onu yeniden gönderir; ağ, adres ve takas bağlantısı değiştirilemez.
 */
export function CheckoutForm({
  listingId,
  userId,
  checkout,
  placing,
  refreshing,
  refresh,
  approval,
  onApprovalUsed,
}: CheckoutFormProps) {
  const t = useTranslations("marketCheckout");
  const locale = useLocale();
  const queryClient = useQueryClient();
  const profile = useMyProfile(true);
  const { step } = placing;
  const { quotes } = checkout;

  const open = useOpenAttempt(userId, listingId);
  // Yoldaki istek; yoksa bu sekmenin ya da başka bir sekmenin cevapsız kalanı.
  const locked =
    step.kind === "sending" || step.kind === "checking" || step.kind === "unresolved"
      ? step.attempt
      : open;

  const [picked, setPicked] = useState<string | null>(
    () =>
      openAttempt(userId, listingId)?.network ?? approval?.network ?? rememberedNetwork(listingId),
  );
  // Tek ağ kendiliğinden seçilir ve seçili sayılır: o da kapanırsa yerine başkası geçmez.
  if (picked === null && !locked && quotes.length === 1) setPicked(quotes[0].network);
  const isGone = !locked && picked !== null && !quotes.some((q) => q.network === picked);
  // Seçilen ağ kapandı: kalan tek ağ bile olsa kişi onu kendisi seçer.
  const [mustChoose, setMustChoose] = useState(false);
  if (isGone && !mustChoose) setMustChoose(true);
  const network = locked ? locked.network : isGone ? null : picked;
  const quote = quotes.find((q) => q.network === network) ?? null;
  const terms = locked ? locked.terms : termsOf(checkout, network);

  // Alıcının gördüğü ilk tutarlar; sonra değişen her tutar yeniden onay ister.
  const [first] = useState(checkout);
  const [accepted, setAccepted] = useState<Record<string, OrderTerms>>({});
  const agreed = network === null ? null : (accepted[network] ?? termsOf(first, network));
  const changed = !locked && terms !== null && agreed !== null && !sameTerms(agreed, terms);

  const [missing, setMissing] = useState<Missing | null>(null);
  const networkBox = useRef<HTMLDivElement>(null);
  const tradeUrlBox = useRef<HTMLDivElement>(null);
  const refundBox = useRef<HTMLDivElement>(null);

  const refusal = step.kind === "refused" ? step.refusal : null;
  const where = refusal && asCheckoutCode(refusal.code);
  const kind = where && CHECKOUT_CODES[where];
  const inForm = (...codes: string[]) =>
    refusal && codes.includes(refusal.code) ? <RefusalText t={tRefusal} refusal={refusal} /> : null;
  const tRefusal = useTranslations("marketCheckout.refusal");

  // Eksik bağlantı ve adres kendi bölümünde yazar; ötekiler sipariş vermeyi durdurur.
  const blockers = checkout.blockers.filter((b) => {
    const known = asCheckoutCode(b.code);
    return !known || CHECKOUT_CODES[known] !== "form";
  });
  const refusalWaits = useSecondsLeft(refusal?.until ?? null) > 0;
  const waiting = useSecondsLeft(placing.waitUntil) > 0;
  const coolingDown = useSecondsLeft(quote?.refundCooldownEndsAt ?? null) > 0;
  useWhenOver(quote?.refundCooldownEndsAt ?? null, () => void refresh());
  const isBusy = step.kind === "sending" || step.kind === "checking";
  // Cevapsız istek yeni bir sipariş değildir: engeller ve eksikler onu sormayı durdurmaz.
  const disabled =
    isBusy ||
    waiting ||
    (!locked &&
      (refusalWaits || refreshing || blockers.length > 0 || coolingDown || quotes.length === 0));

  function choose(next: string) {
    setPicked(next);
    rememberNetwork(listingId, next);
    setMissing(null);
    placing.reset();
  }

  async function saved() {
    await Promise.all([queryClient.invalidateQueries({ queryKey: ["users", "me"] }), refresh()]);
    setMissing(null);
    placing.reset();
  }

  function order() {
    if (disabled) return;
    // Başka sekme, bu sayfa çizildikten sonra istek göndermiş olabilir; sayfa birazdan onu gösterir.
    if (openAttempt(userId, listingId)?.id !== locked?.id) return;
    if (locked) {
      setPicked(locked.network);
      setAccepted({ ...accepted, [locked.network]: locked.terms });
      return placing.check(locked);
    }
    const needed: Missing | null =
      !network || !terms
        ? "network"
        : !checkout.hasTradeUrl
          ? "tradeUrl"
          : !quote?.hasRefundAddress
            ? "refund"
            : null;
    setMissing(needed);
    if (needed) {
      const box = { network: networkBox, tradeUrl: tradeUrlBox, refund: refundBox }[needed];
      return box.current?.focus();
    }
    if (!network || !terms) return;
    setAccepted({ ...accepted, [network]: terms });
    placing.place(network, terms);
  }

  const networkErrorId = useId();
  const networkError =
    inForm("NETWORK_NOT_SELLABLE", "NETWORK_MIN_AMOUNT_NOT_MET") ??
    (isGone ? (
      <RefusalText
        t={tRefusal}
        refusal={readRefusal("NETWORK_NOT_SELLABLE", { network: picked })}
      />
    ) : null);
  const chooseFirst = missing === "network" && !network ? t("missing.network") : null;

  return (
    <div className="flex flex-col gap-5 lg:grid lg:grid-cols-[minmax(0,1fr)_24rem] lg:items-start lg:gap-7">
      <div className="min-w-0 space-y-5">
        <h1 className="text-2xl font-semibold tracking-[-0.02em] text-fg">{t("title")}</h1>
        {blockers.map((blocker) => (
          <Blocker key={blocker.code} refusal={blocker} onOver={() => void refresh()} />
        ))}
        <ItemSection checkout={checkout} />
        <Card title={t("network.title")}>
          <div
            ref={networkBox}
            role="group"
            aria-label={t("network.title")}
            aria-describedby={networkError || chooseFirst ? networkErrorId : undefined}
            tabIndex={-1}
            data-track="MARKET_CHECKOUT_NETWORK"
            data-track-detail=""
          >
            {locked ? (
              <RequestLine attempt={locked} testId="network-text" />
            ) : (
              <NetworkChoice
                networks={quotes.map((q) => ({ network: q.network, acceptsNewOrders: true }))}
                value={network}
                onChange={choose}
                isLabelHidden
                mustChoose={mustChoose}
                detail={(name) => {
                  const total = quotes.find((q) => q.network === name)?.totalAmount;
                  return total && <span className="num"> — {formatMarketPrice(total)}</span>;
                }}
              />
            )}
            {(networkError || chooseFirst) && (
              <p id={networkErrorId} role="alert" className="mt-2 text-sm text-danger-text">
                {networkError} {chooseFirst}
              </p>
            )}
          </div>
        </Card>
        <Card title={t("delivery.title")}>
          <CheckoutDelivery
            listingId={listingId}
            profile={profile.data}
            hasTradeUrl={checkout.hasTradeUrl}
            quote={quote}
            approval={approval}
            onApprovalUsed={onApprovalUsed}
            onSaved={saved}
            tradeUrlError={
              refusal?.code === "BUYER_TRADE_URL_MISSING"
                ? t("refusal.BUYER_TRADE_URL_MISSING")
                : missing === "tradeUrl"
                  ? t("missing.tradeUrl")
                  : null
            }
            refundError={
              inForm(
                "BUYER_REFUND_ADDRESS_MISSING",
                "INVALID_WALLET_ADDRESS",
                "WALLET_CHANGE_COOLDOWN_ACTIVE",
              ) ?? (missing === "refund" ? t("missing.refund") : null)
            }
            tradeUrlRef={tradeUrlBox}
            refundRef={refundBox}
            isLocked={locked !== null}
          />
          {profile.isError && (
            <p className="mt-3 flex flex-wrap items-center gap-3 text-sm text-warning-text">
              {t("delivery.loadFailed")}
              <Button
                variant="secondary"
                className="max-lg:h-11"
                onClick={() => void profile.refetch()}
              >
                {t("tryAgain")}
              </Button>
            </p>
          )}
        </Card>
      </div>

      {/* Dar ekranda toplam ve düğme altta sabit kalsın diye sütun orada erir. */}
      <aside className="max-lg:contents">
        <Card title={t("summary.title")} className="lg:rounded-b-none lg:border-b-0">
          <Summary checkout={checkout} terms={terms} />
          <Notes checkout={checkout} />
        </Card>
        <div
          className="surface-card p-5 max-lg:sticky max-lg:bottom-0 max-lg:z-20 max-lg:-mx-4 max-lg:rounded-none max-lg:border-x-0 max-lg:border-b-0 max-lg:px-4 max-lg:py-3 sm:max-lg:-mx-6 sm:max-lg:px-6 lg:rounded-t-none"
          data-testid="order-bar"
          data-sticky-bar=""
        >
          <p className="flex items-baseline justify-between gap-4 text-base font-semibold text-fg">
            <span>{t("summary.total")}</span>
            <span className="num" data-testid="order-total">
              {terms ? formatMarketPrice(terms.totalAmount) : "–"}
            </span>
          </p>
          <div className="mt-3 space-y-3">
            {step.kind === "checking" || step.kind === "unresolved" ? (
              <Unanswered placing={placing} />
            ) : (
              <>
                {changed && agreed && terms && step.kind !== "sending" ? (
                  <Changed old={agreed} now={terms} />
                ) : (
                  refusal &&
                  kind !== "form" && (
                    <p role="alert" className="text-sm text-danger-text" data-testid="refusal">
                      <RefusalText t={tRefusal} refusal={refusal} />{" "}
                      {t(locked ? "mayHaveOrder" : "noOrder")}
                      <RefusalLink refusal={refusal} />
                    </p>
                  )
                )}
                {locked && step.kind === "idle" && (
                  <p className="text-sm text-warning-text">{t("sameRequestNote")}</p>
                )}
                {(!refusal || kind === "form") && <WaitNote until={placing.waitUntil} />}
                {step.kind === "sending" && (
                  <p role="status" className="text-sm text-fg-muted">
                    {t("sending")}
                  </p>
                )}
                <div className="flex flex-wrap gap-2">
                  <Button
                    size="lg"
                    onClick={order}
                    disabled={disabled}
                    aria-busy={isBusy || undefined}
                    className="h-auto min-h-12 flex-1 whitespace-normal py-2"
                    data-track={changed ? "MARKET_ORDER_ACCEPT_CHANGE" : "MARKET_ORDER_PLACE"}
                  >
                    {isBusy && (
                      <span aria-hidden="true">
                        <Spinner size="sm" />
                      </span>
                    )}
                    {changed && agreed && terms && step.kind !== "sending"
                      ? t(
                          agreed.price !== terms.price
                            ? "change.acceptPrice"
                            : "change.acceptTotal",
                        )
                      : t("order")}
                  </Button>
                  {changed && step.kind !== "sending" && (
                    <Link
                      href={`/${locale}${MARKET_PATHS.product(checkout.listing.itemSlug)}`}
                      className={buttonClasses({ variant: "secondary", size: "lg" })}
                      data-track="MARKET_ORDER_CANCEL_CHANGE"
                    >
                      {t("change.cancel")}
                    </Link>
                  )}
                </div>
              </>
            )}
          </div>
        </div>
      </aside>
    </div>
  );
}

function Card({
  title,
  className = "",
  children,
}: {
  title: string;
  className?: string;
  children: ReactNode;
}) {
  const id = useId();
  return (
    <section aria-labelledby={id} className={`surface-card min-w-0 p-5 ${className}`}>
      <h2 id={id} className="mb-3 text-base font-semibold text-fg">
        {title}
      </h2>
      {children}
    </section>
  );
}

function ItemSection({ checkout: { listing } }: { checkout: Checkout }) {
  const t = useTranslations("marketCheckout.item");
  const tCommon = useTranslations("marketCommon.item");
  const exterior = asItemExterior(listing.exterior);
  const details = [
    t("pattern", { seed: listing.paintSeed }),
    listing.phase,
    ...listing.stickers,
  ].filter(Boolean);
  return (
    <Card title={t("title")}>
      <div className="flex flex-wrap gap-4">
        <ItemImage src={listing.imageUrl} name={listing.name} size="md" className="w-36 shrink-0" />
        <div className="min-w-0 flex-1 basis-48 space-y-2">
          <div>
            <p className="font-semibold text-fg [overflow-wrap:anywhere]">{listing.name}</p>
            <p className="text-sm text-fg-muted">
              <ItemVariant item={{ ...listing, isStatTrak: false, isSouvenir: false }} />
            </p>
          </div>
          {exterior ? (
            <WearBar wear={listing.wear} exterior={exterior} />
          ) : (
            <p className="num text-xs text-fg-muted">
              {tCommon("wearValue", { wear: formatWear(listing.wear) })}
            </p>
          )}
          <p className="text-xs text-fg-muted [overflow-wrap:anywhere]">{details.join(" · ")}</p>
        </div>
      </div>
      <div className="mt-4 border-t border-line pt-3">
        <h3 className="sr-only">{t("seller")}</h3>
        <SellerLink seller={listing.seller} />
        <SellerMetrics seller={listing.seller} />
      </div>
    </Card>
  );
}

/** Her tutar sunucunun yazdığı metindir; burada toplama yapılmaz. */
function Summary({ checkout, terms }: { checkout: Checkout; terms: OrderTerms | null }) {
  const t = useTranslations("marketCheckout.summary");
  const locale = useLocale();
  const lines = [
    [t("price"), formatMarketAmount((terms ?? checkout).price)],
    [
      t("commission", { rate: formatPercent((terms ?? checkout).commissionRate * 100, locale, 2) }),
      formatMarketAmount((terms ?? checkout).commissionAmount),
    ],
    [
      t("networkFee"),
      !terms
        ? t("chooseNetwork")
        : Number(terms.networkFeeAmount) === 0
          ? t("noFee")
          : formatMarketAmount(terms.networkFeeAmount),
    ],
  ];
  return (
    <dl className="text-sm" data-testid="order-summary">
      {lines.map(([name, value]) => (
        <div key={name} className="flex items-baseline justify-between gap-4 py-1.5">
          <dt className="text-fg-muted">{name}</dt>
          <dd className="num text-right font-medium text-fg">{value}</dd>
        </div>
      ))}
    </dl>
  );
}

function Notes({ checkout }: { checkout: Checkout }) {
  const t = useTranslations("marketCheckout.notes");
  return (
    <div className="mt-3 space-y-2 border-t border-line pt-3 text-[13px] text-fg-muted">
      <p>
        {t("noPaymentNow", {
          approval: checkout.approvalTimeoutMinutes,
          payment: checkout.paymentTimeoutMinutes,
        })}
      </p>
      <p className="font-medium text-fg" data-testid="exchange-note">
        {t("exchange", { payment: checkout.paymentTimeoutMinutes })}
      </p>
    </div>
  );
}

/** Değişen her satır eski → yeni, altında eski ve yeni toplam (04 §7.13, 02 §24.4). */
function Changed({ old, now }: { old: OrderTerms; now: OrderTerms }) {
  const t = useTranslations("marketCheckout.change");
  const locale = useLocale();
  const amounts = (a: string, b: string) => ({
    before: formatMarketAmount(a),
    after: formatMarketAmount(b),
  });
  const lines = [
    old.price !== now.price && t("price", amounts(old.price, now.price)),
    (old.commissionRate !== now.commissionRate ||
      (old.price === now.price && old.commissionAmount !== now.commissionAmount)) &&
      t("commission", {
        before: formatPercent(old.commissionRate * 100, locale, 2),
        after: formatPercent(now.commissionRate * 100, locale, 2),
      }),
    old.networkFeeAmount !== now.networkFeeAmount &&
      t("networkFee", amounts(old.networkFeeAmount, now.networkFeeAmount)),
    t("total", amounts(old.totalAmount, now.totalAmount)),
  ].filter((line) => line !== false);
  return (
    <div
      role="alert"
      className="space-y-1 rounded-[var(--radius-control)] bg-warning-soft p-3 text-sm text-warning-text"
      data-testid="terms-changed"
    >
      {lines.map((line) => (
        <p key={line} className="num">
          {line}
        </p>
      ))}
    </div>
  );
}

function RefusalLink({ refusal }: { refusal: Refusal }) {
  const t = useTranslations("marketCheckout");
  const locale = useLocale();
  const link =
    refusal.code === "ORDER_PENDING_WITH_SELLER" && refusal.orderId
      ? {
          path: MARKET_PATHS.order(refusal.orderId),
          text: t("goToOrder"),
          track: "MARKET_ORDER_OPEN",
        }
      : refusal.code === "OPEN_ORDER_LIMIT_REACHED" || refusal.code === "ORDER_PENDING_WITH_SELLER"
        ? { path: MARKET_PATHS.orders, text: t("myOrders"), track: "MARKET_ORDERS_OPEN" }
        : refusal.code === "MOBILE_AUTHENTICATOR_REQUIRED"
          ? { path: "/settings", text: t("settings"), track: undefined }
          : refusal.code === "ACCOUNT_FLAGGED"
            ? { path: "/support", text: t("support"), track: undefined }
            : null;
  return (
    link && (
      <Link
        href={`/${locale}${link.path}`}
        className="inline-flex min-h-11 items-center font-medium underline lg:min-h-8"
        data-track={link.track}
      >
        {link.text}
      </Link>
    )
  );
}

function Blocker({ refusal, onOver }: { refusal: Refusal; onOver: () => void }) {
  const t = useTranslations("marketCheckout.refusal");
  useWhenOver(refusal.until, onOver);
  return (
    <StatusBox action={<RefusalLink refusal={refusal} />}>
      <RefusalText t={t} refusal={refusal} />
    </StatusBox>
  );
}

/** Gönderilmiş isteğin ağı ve toplamı; sayfanın şimdiki tutarları değil. */
export function RequestLine({
  attempt,
  testId = "request-line",
}: {
  attempt: PurchaseAttempt;
  testId?: string;
}) {
  return (
    <p className="text-sm text-fg" data-testid={testId}>
      {marketNetworkLabel(attempt.network)}
      <span className="num"> — {formatMarketPrice(attempt.terms.totalAmount)}</span>
    </p>
  );
}

/** Sipariş isteğinin sonucu belirsiz (04 §7.13): aynı istek yinelenir, "olmadı" denmez. */
export function Unanswered({ placing }: { placing: OrderPlacing }) {
  const t = useTranslations("marketCheckout");
  const locale = useLocale();
  const { step } = placing;
  const waiting = useSecondsLeft(placing.waitUntil) > 0;
  if (step.kind !== "unresolved") {
    return (
      <p role="status" className="flex items-center gap-2 text-sm text-fg" data-testid="checking">
        <span aria-hidden="true">
          <Spinner size="sm" />
        </span>
        {t(step.kind === "sending" ? "sending" : "checking")}
      </p>
    );
  }
  return (
    <div role="alert" className="space-y-3" data-testid="unresolved">
      <p className="text-sm text-warning-text">{t("unresolved")}</p>
      <WaitNote until={placing.waitUntil} />
      <div className="flex flex-wrap gap-2">
        <Button
          onClick={() => placing.check(step.attempt)}
          disabled={waiting}
          className="max-lg:h-11"
          data-track="MARKET_ORDER_PLACE"
        >
          {t("tryAgain")}
        </Button>
        <Link
          href={`/${locale}${MARKET_PATHS.orders}`}
          className={buttonClasses({ variant: "secondary", className: "max-lg:h-11" })}
          data-track="MARKET_ORDERS_OPEN"
        >
          {t("myOrders")}
        </Link>
      </div>
    </div>
  );
}
