"use client";

import { useCallback, useEffect, useMemo, useState } from "react";
import { useTranslations, useLocale } from "next-intl";
import Link from "next/link";
import { usePathname, useRouter, useSearchParams } from "next/navigation";
import { useMutation } from "@tanstack/react-query";
import { BlockchainNetwork, BuyerIdentificationMethod, StablecoinType } from "@/types/enums";
import { ApiError } from "@/lib/api/client";
import {
  createTransaction,
  type EligibilityResponse,
  type TransactionParamsResponse,
} from "@/lib/api/transactions";
import { ErrorState, Skeleton } from "@/components/common";
import { useMyProfile } from "@/lib/hooks/useMyProfile";
import { useSteamInventory } from "@/lib/hooks/useSteamInventory";
import { useTransactionList } from "@/lib/hooks/useTransactionList";
import type { SteamInventoryItem } from "@/lib/api/steam";
import {
  clearWizardDraft,
  readWizardDraft,
  writeWizardDraft,
} from "@/lib/transactions/wizardDraft";
import {
  effectiveAcceptedNetworks,
  networkGateReason,
  sellerNetworkOptions,
  withPriceMinimums,
} from "@/lib/transactions/networkChoice";
import { networkLabel, parseNetwork } from "@/lib/utils/blockchain";
import { EligibilityGate, NetworkGate, getBlockingReasons } from "./EligibilityGate";
import { StepIndicator } from "./StepIndicator";
import { Step1ItemSelection } from "./Step1ItemSelection";
import { Step2Details } from "./Step2Details";
import { Step3Buyer } from "./Step3Buyer";
import type { ActionKey } from "@/lib/telemetry/actionKeys";
import { Step4Summary } from "./Step4Summary";

type StepNumber = 1 | 2 | 3 | 4;

const STEAM_ID_REGEX = /^\d{17}$/;

export interface NewTransactionFormProps {
  eligibility: EligibilityResponse;
  params: TransactionParamsResponse;
}

export function NewTransactionForm({ eligibility, params }: NewTransactionFormProps) {
  const t = useTranslations("newTransaction");
  const locale = useLocale();
  const router = useRouter();
  const pathname = usePathname();
  const searchParams = useSearchParams();

  const gateReasons = useMemo(() => getBlockingReasons(eligibility), [eligibility]);
  const isGated = gateReasons.length > 0;

  // WP2b (wizard-hard-refresh-resets) — seed every field from the sessionStorage
  // draft so a hard refresh resumes instead of restarting.
  //
  // Read in the lazy initializer, not an effect. This component is mounted only
  // after the eligibility + params queries resolve client-side, so the server
  // never renders it — there is no server markup for a storage-seeded value to
  // disagree with, and no cascading re-render to pay for.
  const [draft] = useState(readWizardDraft);

  const [item, setItem] = useState<SteamInventoryItem | null>(draft?.item ?? null);
  // T166 (11 §F8 K2) — the token is not a choice any more: always the one
  // the backend offers (USDT). A draft saved before T166 may still say USDC;
  // it is deliberately NOT restored, or the create call would be rejected.
  const stablecoin: StablecoinType = params.supportedStablecoins[0] ?? StablecoinType.USDT;
  const [price, setPrice] = useState(draft?.price ?? "");
  const [paymentTimeoutHours, setPaymentTimeoutHours] = useState(
    draft?.paymentTimeoutHours ?? params.paymentTimeout.defaultHours,
  );
  const [method, setMethod] = useState<BuyerIdentificationMethod>(
    draft?.method ?? BuyerIdentificationMethod.STEAM_ID,
  );
  const [buyerSteamId, setBuyerSteamId] = useState(draft?.buyerSteamId ?? "");
  // T156 — the networks the seller ticked in step 2. `null` = untouched, which
  // reads as "every selectable network" (effectiveAcceptedNetworks).
  const [chosenNetworks, setChosenNetworks] = useState<BlockchainNetwork[] | null>(
    draft?.acceptedNetworks ?? null,
  );

  // The payout address is NOT wizard state any more — it is read from the
  // profile server-side (02 §12.3). The profile query stays because step 4 still
  // has to show the seller where the money will go (03 §2.2 step 15); it is now
  // display-only, so there is no input, no draft field and no confirm step.
  //
  // What was here before (WP2b prefill + `walletInput`/`walletConfirmed`) could
  // not work: the typed address went into the request body, the backend gate
  // read the profile, and the seller met a 422 after four steps.
  //
  // T156 — the profile now also decides which networks the seller can accept
  // (02 §4.2: only networks with a saved payout address), so step 2 needs it.
  const profile = useMyProfile(!isGated);
  const networkOptions = useMemo(
    () => sellerNetworkOptions(params.supportedNetworks, profile.data?.wallets),
    [params.supportedNetworks, profile.data?.wallets],
  );
  // T169 — the options at the entered price (no TRON below its own minimum).
  // The gate below keeps the price-free options: it answers "can this seller
  // list at all", not "on which networks at this price".
  const pricedNetworkOptions = useMemo(
    () => withPriceMinimums(networkOptions, price, params.networkMinPrices),
    [networkOptions, price, params.networkMinPrices],
  );
  const acceptedNetworks = useMemo(
    () => effectiveAcceptedNetworks(chosenNetworks, pricedNetworkOptions),
    [chosenNetworks, pricedNetworkOptions],
  );
  const networkGate = profile.data ? networkGateReason(networkOptions) : null;

  function toggleNetwork(network: BlockchainNetwork) {
    const next = acceptedNetworks.includes(network)
      ? acceptedNetworks.filter((n) => n !== network)
      : [...acceptedNetworks, network];
    setChosenNetworks(next);
  }

  // Persisting to sessionStorage is exactly the external-system synchronisation
  // an effect is for.
  useEffect(() => {
    writeWizardDraft({
      item,
      stablecoin,
      price,
      paymentTimeoutHours,
      method,
      buyerSteamId,
      ...(chosenNetworks !== null ? { acceptedNetworks: chosenNetworks } : {}),
    });
  }, [item, stablecoin, price, paymentTimeoutHours, method, buyerSteamId, chosenNetworks]);

  const inventory = useSteamInventory(!isGated);
  // T172i Orta 14 — açık ilandaki eşya seçilemesin (hata son adımda ITEM_ALREADY_LISTED
  // olarak geliyordu). Satıcının aynı anda en çok birkaç açık işlemi olur; tek sayfa yeter.
  const activeList = useTransactionList({ tab: "active", pageSize: 100 }, !isGated);
  const listedAssetIds = useMemo(
    () =>
      new Set(
        (activeList.data?.items ?? [])
          .filter((row) => row.userRole === "seller" && row.itemAssetId)
          .map((row) => row.itemAssetId as string),
      ),
    [activeList.data],
  );

  const inventoryErrorCode = inventory.error instanceof ApiError ? inventory.error.code : null;

  const priceError = useMemo(() => {
    if (price === "") return null;
    const n = Number(price);
    if (!Number.isFinite(n)) return t("step2.price.errors.notNumber");
    const min = Number(params.minPrice);
    const max = Number(params.maxPrice);
    if (n < min) return t("step2.price.errors.belowMin", { min: params.minPrice });
    if (n > max) return t("step2.price.errors.aboveMax", { max: params.maxPrice });
    return null;
  }, [price, params.minPrice, params.maxPrice, t]);

  // T172i K1 — the seller's own Steam ID is refused before submit; the
  // backend refuses it too (422 SELF_TRADE_NOT_ALLOWED), this only spares the
  // seller a round trip to step 4.
  const ownSteamId = profile.data?.steamId ?? null;
  const steamIdError = useMemo(() => {
    if (method !== BuyerIdentificationMethod.STEAM_ID) return null;
    if (buyerSteamId === "") return null;
    if (!STEAM_ID_REGEX.test(buyerSteamId)) return t("step3.buyer.steamId.errors.format");
    if (ownSteamId !== null && buyerSteamId === ownSteamId)
      return t("step3.buyer.steamId.errors.self");
    return null;
  }, [method, buyerSteamId, ownSteamId, t]);

  const isStep1Valid = item !== null && item.tradeable;
  const isStep2Valid =
    isStep1Valid &&
    price !== "" &&
    priceError === null &&
    // T156 — a listing must accept at least one network (07 §7.2).
    acceptedNetworks.length > 0 &&
    paymentTimeoutHours >= params.paymentTimeout.minHours &&
    paymentTimeoutHours <= params.paymentTimeout.maxHours;
  // No `walletConfirmed` term any more: with the address input gone there is
  // nothing left to confirm, and keeping the term would make step 3 permanently
  // impassable.
  const isStep3Valid =
    isStep2Valid &&
    (method === BuyerIdentificationMethod.OPEN_LINK
      ? params.openLinkEnabled
      : STEAM_ID_REGEX.test(buyerSteamId) && steamIdError === null);

  // Wizard step is mirrored in the URL (WP13 url-state-sync) so the browser
  // back button moves between steps instead of leaving the wizard. The form
  // data is not URL-safe (a live-inventory item object + a wallet address), so
  // it lives in the WP2b sessionStorage draft instead — a hard refresh now
  // restores it and the URL step it lands on is genuinely reachable.
  //
  // The clamp stays, and still earns its place: it guards the first paint
  // (before the restore effect runs), a tab with no draft, a draft this build
  // rejected, and a hand-edited `?step=4`. In all of those the wizard opens at
  // the furthest step the data actually supports rather than on an empty one.
  const stepParam = Number(searchParams.get("step"));
  const urlStep: StepNumber =
    Number.isInteger(stepParam) && stepParam >= 1 && stepParam <= 4 ? (stepParam as StepNumber) : 1;
  const maxReachableStep: StepNumber = !isStep1Valid
    ? 1
    : !isStep2Valid
      ? 2
      : !isStep3Valid
        ? 3
        : 4;
  const step = Math.min(urlStep, maxReachableStep) as StepNumber;

  const setStep = useCallback(
    (next: StepNumber) => {
      const params = new URLSearchParams(searchParams.toString());
      if (next > 1) params.set("step", String(next));
      else params.delete("step");
      const qs = params.toString();
      // push (not replace) so each step is a history entry → back navigates steps.
      router.push(qs ? `${pathname}?${qs}` : pathname);
    },
    [router, pathname, searchParams],
  );

  const mutation = useMutation({
    mutationFn: () => {
      if (!item) throw new Error("item required");
      return createTransaction({
        itemAssetId: item.assetId,
        stablecoin,
        price,
        paymentTimeoutHours,
        buyerIdentificationMethod: method,
        buyerSteamId: method === BuyerIdentificationMethod.STEAM_ID ? buyerSteamId : undefined,
        acceptedNetworks,
      });
    },
    onSuccess: (data) => {
      // WP2b — the draft has served its purpose; leaving it behind would offer
      // to "resume" a listing that already exists as a transaction.
      clearWizardDraft();
      router.push(`/${locale}/transactions/${data.id}`);
    },
  });

  if (isGated) {
    return (
      <div className="space-y-4">
        <EligibilityGate eligibility={eligibility} />
        <Link
          href={`/${locale}/dashboard`}
          className="inline-block text-sm text-accent-text hover:underline"
        >
          {t("gate.backToDashboard")}
        </Link>
      </div>
    );
  }

  // T156 — the profile decides the network choice, so the wizard waits for it.
  if (profile.isLoading) {
    return <Skeleton className="h-48 w-full" />;
  }
  if (profile.isError || !profile.data) {
    return <ErrorState error={profile.error ?? undefined} onRetry={() => profile.refetch()} />;
  }

  // T156 (T147 validation) — eligible on paper, but no open network carries a
  // payout address: say why, instead of an empty step 2.
  if (networkGate) {
    return (
      <div className="space-y-4">
        <NetworkGate reason={networkGate} openNetworks={networkOptions.map((o) => o.network)} />
        <Link
          href={`/${locale}/dashboard`}
          className="inline-block text-sm text-accent-text hover:underline"
        >
          {t("gate.backToDashboard")}
        </Link>
      </div>
    );
  }

  const submitError = (() => {
    if (!mutation.error) return null;
    if (!(mutation.error instanceof ApiError)) return { message: t("step4.errors.generic") };
    const network = parseNetwork(detailString(mutation.error, "network"));
    return {
      message: resolveErrorMessage(mutation.error.code, (k) => t(k as never)),
      network: network ? networkLabel(network) : undefined,
    };
  })();

  return (
    <div className="space-y-6">
      <StepIndicator current={step} />

      {step === 1 && (
        <>
          <Step1ItemSelection
            inventory={inventory.data?.items}
            totalCount={inventory.data?.totalCount}
            tradeableCount={inventory.data?.tradeableCount}
            isLoading={inventory.isLoading}
            isError={inventory.isError}
            errorCode={inventoryErrorCode}
            error={inventory.error}
            selectedAssetId={item?.assetId ?? null}
            listedAssetIds={listedAssetIds}
            onSelect={setItem}
            onRetry={() => inventory.refetch()}
          />
          <NavButtons
            backDisabled
            nextDisabled={!isStep1Valid}
            nextTrack="TX_CREATE_ITEM_NEXT"
            onNext={() => setStep(2)}
            backHref={`/${locale}/dashboard`}
          />
        </>
      )}

      {step === 2 && item && (
        <>
          <Step2Details
            item={item}
            params={params}
            stablecoin={stablecoin}
            price={price}
            paymentTimeoutHours={paymentTimeoutHours}
            priceError={priceError}
            networkOptions={pricedNetworkOptions}
            acceptedNetworks={acceptedNetworks}
            onToggleNetwork={toggleNetwork}
            onChangeItem={() => setStep(1)}
            onChangePrice={setPrice}
            onChangeTimeout={setPaymentTimeoutHours}
          />
          <NavButtons
            onBack={() => setStep(1)}
            nextTrack="TX_CREATE_PRICE_NEXT"
            onNext={() => setStep(3)}
            nextDisabled={!isStep2Valid}
          />
        </>
      )}

      {step === 3 && item && (
        <>
          <Step3Buyer
            method={method}
            buyerSteamId={buyerSteamId}
            steamIdError={steamIdError}
            openLinkEnabled={params.openLinkEnabled}
            onChangeMethod={setMethod}
            onChangeBuyerSteamId={setBuyerSteamId}
          />
          <NavButtons
            onBack={() => setStep(2)}
            nextTrack="TX_CREATE_BUYER_NEXT"
            onNext={() => setStep(4)}
            nextDisabled={!isStep3Valid}
          />
        </>
      )}

      {step === 4 && item && (
        <Step4Summary
          item={item}
          stablecoin={stablecoin}
          price={price}
          commissionRate={params.commissionRate}
          paymentTimeoutHours={paymentTimeoutHours}
          buyerMethod={method}
          buyerSteamId={buyerSteamId}
          acceptedNetworks={acceptedNetworks}
          networkOptions={pricedNetworkOptions}
          submitError={submitError}
          isSubmitting={mutation.isPending}
          onBack={() => setStep(3)}
          onSubmit={() => mutation.mutate()}
        />
      )}

      {/* Fallback skeleton when item was unset between renders. */}
      {step > 1 && !item && (
        <>
          <Skeleton className="h-48 w-full" />
          <NavButtons onBack={() => setStep(1)} nextDisabled />
        </>
      )}
    </div>
  );
}

interface NavButtonsProps {
  onBack?: () => void;
  onNext?: () => void;
  nextTrack?: ActionKey;
  backDisabled?: boolean;
  nextDisabled?: boolean;
  backHref?: string;
}

function NavButtons({
  onBack,
  onNext,
  nextTrack,
  backDisabled,
  nextDisabled,
  backHref,
}: NavButtonsProps) {
  const t = useTranslations("newTransaction.nav");
  return (
    <div className="flex flex-col-reverse gap-2 sm:flex-row sm:justify-between">
      {backHref ? (
        <Link
          href={backHref}
          className="rounded-[var(--radius-control)] border border-line-strong bg-surface px-4 py-2 text-center text-sm font-medium text-fg hover:bg-surface-2"
        >
          {t("cancel")}
        </Link>
      ) : (
        <button
          type="button"
          data-track="TX_CREATE_BACK"
          onClick={onBack}
          disabled={backDisabled}
          className="rounded-[var(--radius-control)] border border-line bg-surface-2 px-4 h-10 text-sm font-medium text-fg transition-colors hover:border-line-strong hover:bg-raised disabled:cursor-not-allowed disabled:opacity-45"
        >
          {t("back")}
        </button>
      )}
      {onNext && (
        <button
          type="button"
          data-track={nextTrack}
          onClick={onNext}
          disabled={nextDisabled}
          className="rounded-[var(--radius-control)] bg-accent px-4 h-10 text-sm font-medium text-accent-fg transition-colors hover:bg-accent-hover disabled:cursor-not-allowed disabled:opacity-45"
        >
          {t("next")}
        </button>
      )}
    </div>
  );
}

// Backend `POST /transactions` error codes that the step 4 error panel
// recognises (07 §7.2 + TransactionErrorCodes). Codes outside this set fall
// through to the generic message.
export const POST_ERROR_CODES = new Set([
  "VALIDATION_ERROR",
  "INVALID_WALLET_ADDRESS",
  "SANCTIONS_MATCH",
  "CONCURRENT_LIMIT_REACHED",
  "CANCEL_COOLDOWN_ACTIVE",
  "NEW_ACCOUNT_LIMIT_REACHED",
  "MOBILE_AUTHENTICATOR_REQUIRED",
  "ACCOUNT_FLAGGED",
  "ITEM_NOT_TRADEABLE",
  // T172g — the item carries no usable trace (no Item Certificate), so its
  // delivery under Steam's Trade Protection could not be verified (02 §9.2).
  // Permanent for that item: the fix is "pick another", not "retry".
  "ITEM_NOT_TRACEABLE",
  "ITEM_NOT_IN_INVENTORY",
  // T128 — 02 §2.3: this asset is already committed to one of the seller's
  // open transactions. Needs its own message because the fix is neither "pick
  // a tradeable item" nor "refresh your inventory": the item is fine, it is
  // just spoken for.
  "ITEM_ALREADY_LISTED",
  // T121 — the create path re-reads the seller's inventory, so it can now end
  // in the same two non-readable outcomes step 1 already reports (07 §6.1).
  // Each needs its own message: one asks the seller to change a Steam setting,
  // the other asks them to wait and retry.
  "INVENTORY_PRIVATE",
  // P2P-InventoryUnauthorizedMapping — Steam's 401: the account has no CS2
  // inventory. Permanent, so it must not borrow STEAM_UNAVAILABLE's "retry".
  "INVENTORY_NOT_FOUND",
  // T228 — Steam leaves items out of this seller's list.
  "INVENTORY_INCOMPLETE",
  "STEAM_UNAVAILABLE",
  // 08 §2.2a — the seller's own Steam trade restrictions. Their step-4 strings
  // shipped in all four locales with #319 but never reached a screen: the codes
  // were missing from this set, so a real 403 fell through to the generic
  // message and the seller was told "something went wrong" about the one class
  // of rejection they can actually act on (spend US$5 / wait out the 15 days).
  "STEAM_ACCOUNT_LIMITED",
  "STEAM_ACCOUNT_TOO_NEW",
  "PRICE_OUT_OF_RANGE",
  "TIMEOUT_OUT_OF_RANGE",
  "OPEN_LINK_DISABLED",
  "BUYER_STEAM_ID_NOT_FOUND",
  // T172i K1 — the STEAM_ID target is the seller's own Steam ID.
  "SELF_TRADE_NOT_ALLOWED",
  "PAYOUT_ADDRESS_COOLDOWN_ACTIVE",
  "SELLER_WALLET_ADDRESS_MISSING",
  // T147/T156 — one of the ticked networks is not open (no service or under a
  // health freeze, 07 §7.2). Retryable; `details.network` names it.
  "NETWORK_UNAVAILABLE",
  "NETWORK_MIN_AMOUNT_NOT_MET",
]);

function resolveErrorMessage(code: string, t: (key: string) => string): string {
  if (POST_ERROR_CODES.has(code)) return t(`step4.errors.${code}`);
  return t("step4.errors.generic");
}

/** T147 — network-scoped errors carry `details.network` (07 §7.2). */
function detailString(err: ApiError, key: string): string | null {
  const details = err.error.details as unknown as Record<string, unknown> | null;
  const value = details?.[key];
  return typeof value === "string" ? value : null;
}
