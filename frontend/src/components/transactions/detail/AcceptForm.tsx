"use client";

import { FormEvent, useState } from "react";
import { CircleAlert } from "lucide-react";
import { buttonClasses } from "@/components/ui/Button";
import { cn } from "@/lib/utils/cn";
import { checkTradeUrl } from "@/lib/utils/tradeUrl";
import Link from "next/link";
import { useLocale, useTranslations } from "next-intl";
import { ApiError } from "@/lib/api/client";
import { acceptTransaction, type TransactionNetworkQuote } from "@/lib/api/transactions";
import { findWallet, type UserWalletEntry } from "@/lib/api/users";
import { buyerNetworkOptions, showsNetworkFeeLine } from "@/lib/transactions/networkChoice";
import { checkAddressShape, networkLabel, networkMeta } from "@/lib/utils/blockchain";
import { formatStablecoin } from "@/lib/utils/format";
import { tDynamic } from "@/lib/i18n/dynamicKey";
import { BlockchainNetwork } from "@/types/enums";
import { BuyerExchangeNotice } from "@/components/masak";

export interface AcceptFormProps {
  transactionId: string;
  /**
   * T156 — the listing's `acceptedNetworks` and per-network quotes (07 §7.5).
   * Absent only from a server that predates T147, where every listing was
   * TRON-only; the form then offers TRON alone, which is exactly what that
   * server would have done with a body that names no network.
   */
  acceptedNetworks?: readonly string[] | null;
  networkQuotes?: readonly TransactionNetworkQuote[] | null;
  stablecoin: string;
  /** The buyer's saved addresses (07 §5.1 `wallets[]`) — refund address prefill per network. */
  profileWallets: readonly UserWalletEntry[];
  /**
   * T119a — trade URL saved on the buyer's profile (U17), used to prefill the
   * mandatory field. Null when they never saved one; the input then starts
   * empty and they paste it here.
   */
  defaultSteamTradeUrl: string | null;
  /** Görüntüleyenin SteamID64 değeri — takas bağlantısı kendisine ait mi (Orta 24). */
  viewerSteamId?: string | null;
  disabled?: boolean;
  disabledReason?: string;
  onAccepted: () => void;
}

/**
 * 04 §7.3 — CREATED state, alıcı görünümü (03 §3.2 adım 4–6).
 *
 * T156 — the buyer picks ONE of the listing's networks first (02 §4.2). Each
 * choice shows what it costs, verbatim from `networkQuotes` (TRON: total with
 * the TRON network fee as a named part, K8; Ethereum: no fee part). With a
 * single network it is preselected; with several nothing is, so the buyer
 * makes the choice that decides where the money moves.
 *
 * The refund address belongs to the chosen network (02 §12.2, K9 — every
 * refund of this transaction, rejected payments included, goes there): the
 * profile's address for that network prefills the input (K4 — the per-tx
 * override stays disabled); without one the buyer types it, its shape is
 * checked for that network, and an Ethereum address without an EIP-55
 * checksum needs an explicit confirmation before submit (02 §12.3). The server
 * enforces it too (T156 verification, security): the accept body carries
 * `confirmLowercase: true` once the box is ticked, and a 400
 * `INVALID_WALLET_ADDRESS` with `details.reason = "CHECKSUM_CONFIRMATION_REQUIRED"`
 * brings the box up even when the local shape check did not (07 §7.6). This
 * covers a profile default too: the box is shown for it as well.
 *
 * T119a — **Steam trade URL** is mandatory (02 §2.2 adım 6) and stays editable
 * even when prefilled from the profile.
 */
export function AcceptForm({
  transactionId,
  acceptedNetworks,
  networkQuotes,
  stablecoin,
  profileWallets,
  defaultSteamTradeUrl,
  viewerSteamId,
  disabled,
  disabledReason,
  onAccepted,
}: AcceptFormProps) {
  const t = useTranslations("transactionDetail.accept");
  const locale = useLocale();
  const options = buyerNetworkOptions(acceptedNetworks ?? [BlockchainNetwork.TRON], networkQuotes);
  // T169 — a network whose own minimum the price misses is shown, not chosen.
  const choosable = options.filter((o) => !o.belowMinPrice);
  const [network, setNetwork] = useState<BlockchainNetwork | null>(
    choosable.length === 1 ? choosable[0].network : null,
  );
  const [typedAddress, setTypedAddress] = useState("");
  const [checksumConfirmed, setChecksumConfirmed] = useState(false);
  // The server asked for the second confirmation (400 CHECKSUM_CONFIRMATION_REQUIRED).
  const [serverWantsConfirm, setServerWantsConfirm] = useState(false);
  // AcceptFormTradeUrlEmpty — profil form çizildikten sonra gelirse alan boş
  // kalıyordu: kullanıcı yazana kadar değer profilden türetilir.
  const [typedTradeUrl, setTypedTradeUrl] = useState<string | null>(null);
  const tradeUrl = typedTradeUrl ?? defaultSteamTradeUrl ?? "";
  const [submitting, setSubmitting] = useState(false);
  // T172i Orta 24 — alan başına hata, hepsi birden; sunucu hatası ayrı.
  const [fieldErrors, setFieldErrors] = useState<FieldErrors>({});
  const [error, setError] = useState<string | null>(null);
  // T119a doğrulaması — 03 §3.2 adım 7, MA reddinde kurulum rehberine yönlendirme.
  const [errorCode, setErrorCode] = useState<string | null>(null);

  const profileAddress = network ? findWallet(profileWallets, network, "REFUND") : null;
  const hasDefault = profileAddress !== null;
  const address = hasDefault ? profileAddress : typedAddress;
  const shape = network && address ? checkAddressShape(network, address) : null;
  const needsChecksumConfirm = shape === "NO_CHECKSUM" || serverWantsConfirm;
  const chosenQuote = network ? options.find((o) => o.network === network)?.quote : undefined;

  function chooseNetwork(next: BlockchainNetwork) {
    if (next === network) return;
    setNetwork(next);
    // An address typed for one network is never carried over to another —
    // the same `0x` string would be accepted on Ethereum for a TRON choice
    // only by accident, and a TRON address is never valid on Ethereum.
    setTypedAddress("");
    setChecksumConfirmed(false);
    setServerWantsConfirm(false);
    setFieldErrors({});
    setError(null);
    setErrorCode(null);
  }

  function validate(): FieldErrors {
    const next: FieldErrors = {};
    if (!network) {
      next.network = t("errors.NETWORK_REQUIRED");
    } else if (!address.trim()) {
      next.address = t("errors.REFUND_ADDRESS_REQUIRED");
    } else if (!hasDefault && checkAddressShape(network, address.trim()) === "INVALID_FORMAT") {
      next.address = t("errors.addressFormat", { network: networkLabel(network) });
    } else if (needsChecksumConfirm && !checksumConfirmed) {
      next.checksum = t("errors.CHECKSUM_CONFIRMATION_REQUIRED");
    }
    const tradeProblem = checkTradeUrl(tradeUrl, viewerSteamId);
    if (tradeProblem) next.tradeUrl = t(`errors.tradeUrl.${tradeProblem}`);
    return next;
  }

  async function handleSubmit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    if (disabled) return;
    setErrorCode(null);
    setError(null);
    const problems = validate();
    setFieldErrors(problems);
    if (Object.keys(problems).length > 0 || !network) return;
    setSubmitting(true);
    try {
      await acceptTransaction(transactionId, {
        refundWalletAddress: address.trim(),
        steamTradeUrl: tradeUrl.trim(),
        network,
        ...(needsChecksumConfirm && checksumConfirmed ? { confirmLowercase: true } : {}),
      });
      onAccepted();
    } catch (err) {
      if (err instanceof ApiError) {
        const code = err.code;
        const reason = (err.details as Record<string, unknown> | null)?.reason;
        if (code === "INVALID_WALLET_ADDRESS" && reason === "CHECKSUM_CONFIRMATION_REQUIRED") {
          // The server wants the second confirmation the local check missed.
          setServerWantsConfirm(true);
          setChecksumConfirmed(false);
          setErrorCode(code);
          setFieldErrors({ checksum: t("errors.CHECKSUM_CONFIRMATION_REQUIRED") });
          return;
        }
        setErrorCode(code ?? null);
        const message = tDynamic(t, `errors.${code}`, t("errors.generic"), {
          network: networkLabel(network),
        });
        // Alanı belli sunucu hataları alanın altında, kırmızı kenarla.
        if (code === "INVALID_TRADE_URL") setFieldErrors({ tradeUrl: message });
        else if (code === "INVALID_WALLET_ADDRESS" || code === "SANCTIONS_MATCH")
          setFieldErrors({ address: message });
        else setError(message);
      } else {
        setError(t("errors.generic"));
      }
    } finally {
      setSubmitting(false);
    }
  }

  const fieldsDisabled = submitting || disabled;
  const inputClass = (invalid: boolean) =>
    cn(
      "w-full rounded-[var(--radius-control)] border bg-surface px-3 py-2.5 font-mono text-sm text-fg focus:outline-none focus:ring-2 disabled:bg-surface-2",
      invalid
        ? "border-danger focus:ring-danger/25"
        : "border-line-strong focus:border-accent focus:ring-accent/25",
    );

  return (
    <form
      onSubmit={handleSubmit}
      noValidate
      className="surface-card space-y-5 border-accent/35 p-5 shadow-glow sm:p-6"
    >
      <div>
        <h3 className="text-base font-semibold text-fg">{t("formTitle")}</h3>
        <p className="mt-1 text-sm text-fg-muted">{t("formLead")}</p>
      </div>

      <fieldset
        className="space-y-2"
        aria-describedby="accept-network-hint"
        aria-invalid={fieldErrors.network ? true : undefined}
      >
        <legend className="text-sm font-medium text-fg">
          <span className="num mr-2 text-accent-text">1</span>
          {t("networkLabel")}
        </legend>
        <p id="accept-network-hint" className="text-xs text-fg-muted">
          {t("networkHint")}
        </p>
        <div className="grid gap-2 sm:grid-cols-2">
          {options.map((option) => {
            const id = `accept-network-${option.network}`;
            const checked = option.network === network;
            const quote = option.quote;
            return (
              <label
                key={option.network}
                htmlFor={id}
                className={cn(
                  "flex cursor-pointer items-start gap-3 rounded-[var(--radius-control)] border bg-surface p-3 transition-colors",
                  checked
                    ? "border-accent ring-2 ring-accent/30"
                    : fieldErrors.network
                      ? "border-danger"
                      : "border-line-strong hover:border-accent/50",
                  option.belowMinPrice && "cursor-not-allowed opacity-70",
                )}
              >
                <input
                  id={id}
                  type="radio"
                  name="accept-network"
                  value={option.network}
                  checked={checked}
                  disabled={fieldsDisabled || Boolean(option.belowMinPrice)}
                  data-track="TX_ACCEPT_NETWORK"
                  data-track-detail={option.network}
                  onChange={() => chooseNetwork(option.network)}
                  className="mt-1 accent-[var(--color-accent)]"
                  data-testid={`accept-network-${option.network}`}
                />
                <span className="min-w-0 flex-1 text-sm">
                  <span className="block font-semibold text-fg">
                    {networkLabel(option.network)}
                  </span>
                  {option.belowMinPrice ? (
                    <span
                      className="block text-xs text-warning-text"
                      data-testid={`accept-below-min-${option.network}`}
                    >
                      {t("belowNetworkMin", {
                        network: networkLabel(option.network),
                        min: option.belowMinPrice,
                      })}
                    </span>
                  ) : quote ? (
                    <span
                      className="num block text-fg"
                      data-testid={`accept-quote-${option.network}`}
                    >
                      {t("quote.total", {
                        amount: formatStablecoin(quote.totalAmount, stablecoin),
                      })}
                      {showsNetworkFeeLine(option.network) && (
                        <span className="block text-xs text-fg-muted">
                          {t("quote.tronFee", {
                            amount: formatStablecoin(quote.networkFeeAmount, stablecoin),
                          })}
                        </span>
                      )}
                    </span>
                  ) : (
                    <span className="block text-xs text-fg-muted">{t("quote.unavailable")}</span>
                  )}
                </span>
              </label>
            );
          })}
        </div>
        <FieldError id="accept-network-error" message={fieldErrors.network} />
      </fieldset>

      <div className="space-y-1.5">
        <label htmlFor="refund-address" className="text-sm font-medium text-fg">
          <span className="num mr-2 text-accent-text">2</span>
          {network
            ? t("addressLabel", { network: networkLabel(network) })
            : t("addressLabelNoNetwork")}
        </label>
        <p id="refund-address-hint" className="text-xs text-fg-muted">
          {network
            ? t("addressHint", { network: networkLabel(network) })
            : t("addressHintNoNetwork")}
        </p>
        <input
          id="refund-address"
          data-testid="accept-refund-input"
          type="text"
          value={address}
          onChange={(e) => {
            setTypedAddress(e.target.value);
            setChecksumConfirmed(false);
            setServerWantsConfirm(false);
            setFieldErrors((f) => ({ ...f, address: undefined, checksum: undefined }));
          }}
          disabled={!network || hasDefault || fieldsDisabled}
          autoComplete="off"
          spellCheck={false}
          placeholder={network ? networkMeta(network).addressPlaceholder : ""}
          aria-describedby={cn(
            "refund-address-hint",
            fieldErrors.address && "refund-address-error",
          )}
          aria-invalid={fieldErrors.address ? true : undefined}
          className={inputClass(Boolean(fieldErrors.address))}
        />
        <FieldError id="refund-address-error" message={fieldErrors.address} />
        {hasDefault && (
          <div className="flex items-center justify-between text-xs">
            <span className="text-fg-muted">{t("usingDefault")}</span>
            <button
              type="button"
              disabled
              title={t("changeUnavailable")}
              className="text-accent-text underline disabled:cursor-not-allowed disabled:text-fg-subtle disabled:no-underline"
            >
              {t("change")}
            </button>
          </div>
        )}
        {network && needsChecksumConfirm && (
          <label
            className={cn(
              "flex items-start gap-2 rounded-[var(--radius-control)] border bg-warning-soft p-2.5 text-xs text-warning-text",
              fieldErrors.checksum ? "border-danger" : "border-warning/30",
            )}
          >
            <input
              type="checkbox"
              checked={checksumConfirmed}
              onChange={(e) => {
                setChecksumConfirmed(e.target.checked);
                setFieldErrors((f) => ({ ...f, checksum: undefined }));
              }}
              disabled={fieldsDisabled}
              className="mt-0.5"
              data-testid="accept-checksum-confirm"
            />
            <span>{t("noChecksumConfirm")}</span>
          </label>
        )}
        <FieldError id="accept-checksum-error" message={fieldErrors.checksum} />
      </div>

      <div className="space-y-1.5">
        <label htmlFor="steam-trade-url" className="text-sm font-medium text-fg">
          <span className="num mr-2 text-accent-text">3</span>
          {t("tradeUrlLabel")}
        </label>
        <p id="steam-trade-url-hint" className="text-xs text-fg-muted">
          {t("tradeUrlHint")}
        </p>
        <input
          id="steam-trade-url"
          data-testid="accept-trade-url-input"
          type="text"
          value={tradeUrl}
          onChange={(e) => {
            setTypedTradeUrl(e.target.value);
            setFieldErrors((f) => ({ ...f, tradeUrl: undefined }));
          }}
          disabled={fieldsDisabled}
          autoComplete="off"
          spellCheck={false}
          placeholder="https://steamcommunity.com/tradeoffer/new/?partner=...&token=..."
          aria-describedby={cn(
            "steam-trade-url-hint",
            fieldErrors.tradeUrl && "steam-trade-url-error",
          )}
          aria-invalid={fieldErrors.tradeUrl ? true : undefined}
          className={inputClass(Boolean(fieldErrors.tradeUrl))}
        />
        <FieldError id="steam-trade-url-error" message={fieldErrors.tradeUrl} />
        {defaultSteamTradeUrl && !fieldErrors.tradeUrl && (
          <p className="text-xs text-fg-subtle">{t("tradeUrlUsingProfile")}</p>
        )}
      </div>

      {error && (
        <div
          className="space-y-1 rounded-[var(--radius-control)] border border-danger/30 bg-danger-soft p-3 text-sm text-danger-text"
          role="alert"
        >
          <p>{error}</p>
          {errorCode === "MOBILE_AUTHENTICATOR_REQUIRED" && (
            <Link
              href={`/${locale}/auth/mobile-authenticator`}
              data-testid="accept-ma-setup-link"
              className="inline-block font-medium underline"
            >
              {t("maSetupLink")}
            </Link>
          )}
        </div>
      )}
      {disabled && disabledReason && (
        <p className="rounded-[var(--radius-control)] border border-line bg-surface-2 p-3 text-sm text-fg">
          {disabledReason}
        </p>
      )}
      {/* T167 — before committing: the payment window is far shorter than a
          Turkish exchange's 48/72-hour withdrawal wait (MASAK Tebliğ 29 m. 4/3). */}
      <BuyerExchangeNotice variant="short" />

      {/* Orta 24 — "Kabul Ediyorum" neyi kabul ettiğini söylemiyordu. */}
      <div className="space-y-3 border-t border-line pt-4">
        <p className="text-xs leading-relaxed text-fg-muted" data-testid="accept-consequence">
          {chosenQuote
            ? t("consequence", {
                amount: formatStablecoin(chosenQuote.totalAmount, stablecoin),
                network: networkLabel(network!),
              })
            : t("consequenceNoNetwork")}
        </p>
        <button
          type="submit"
          data-track="TX_ACCEPT_SUBMIT"
          data-testid="accept-submit"
          disabled={fieldsDisabled}
          className={buttonClasses({ variant: "primary", size: "lg", className: "w-full" })}
        >
          {submitting ? t("submitting") : t("submitAction")}
        </button>
      </div>
    </form>
  );
}

interface FieldErrors {
  network?: string;
  address?: string;
  checksum?: string;
  tradeUrl?: string;
}

function FieldError({ id, message }: { id: string; message?: string }) {
  if (!message) return null;
  return (
    <p
      id={id}
      role="alert"
      className="flex items-start gap-1.5 text-xs font-medium text-danger-text"
    >
      <CircleAlert className="mt-px h-3.5 w-3.5 flex-none" aria-hidden="true" />
      {message}
    </p>
  );
}
