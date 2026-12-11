"use client";

import { FormEvent, useState } from "react";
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
  const [tradeUrl, setTradeUrl] = useState(defaultSteamTradeUrl ?? "");
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  // T119a doğrulaması — 03 §3.2 adım 7, MA reddinde kurulum rehberine yönlendirme.
  const [errorCode, setErrorCode] = useState<string | null>(null);

  const profileAddress = network ? findWallet(profileWallets, network, "REFUND") : null;
  const hasDefault = profileAddress !== null;
  const address = hasDefault ? profileAddress : typedAddress;
  const shape = network && address ? checkAddressShape(network, address) : null;
  const needsChecksumConfirm = shape === "NO_CHECKSUM" || serverWantsConfirm;

  function chooseNetwork(next: BlockchainNetwork) {
    if (next === network) return;
    setNetwork(next);
    // An address typed for one network is never carried over to another —
    // the same `0x` string would be accepted on Ethereum for a TRON choice
    // only by accident, and a TRON address is never valid on Ethereum.
    setTypedAddress("");
    setChecksumConfirmed(false);
    setServerWantsConfirm(false);
    setError(null);
    setErrorCode(null);
  }

  async function handleSubmit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    if (disabled) return;
    setErrorCode(null);
    if (!network) {
      setError(t("errors.NETWORK_REQUIRED"));
      return;
    }
    if (!address.trim()) {
      setError(t("errors.REFUND_ADDRESS_REQUIRED"));
      return;
    }
    if (!hasDefault && checkAddressShape(network, address.trim()) === "INVALID_FORMAT") {
      setError(t("errors.addressFormat", { network: networkLabel(network) }));
      return;
    }
    if (needsChecksumConfirm && !checksumConfirmed) {
      setError(t("errors.CHECKSUM_CONFIRMATION_REQUIRED"));
      return;
    }
    if (!tradeUrl.trim()) {
      setError(t("errors.INVALID_TRADE_URL"));
      return;
    }
    setSubmitting(true);
    setError(null);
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
          setError(t("errors.CHECKSUM_CONFIRMATION_REQUIRED"));
          return;
        }
        setErrorCode(code ?? null);
        setError(
          tDynamic(t, `errors.${code}`, t("errors.generic"), { network: networkLabel(network) }),
        );
      } else {
        setError(t("errors.generic"));
      }
    } finally {
      setSubmitting(false);
    }
  }

  const fieldsDisabled = submitting || disabled;

  return (
    <form
      onSubmit={handleSubmit}
      className="space-y-3 rounded-[var(--radius-card)] border border-accent/30 bg-accent-soft p-4"
    >
      <fieldset className="space-y-2" aria-describedby="accept-network-hint">
        <legend className="text-sm font-medium text-fg">{t("networkLabel")}</legend>
        <p id="accept-network-hint" className="text-xs text-fg-muted">
          {t("networkHint")}
        </p>
        <div className="space-y-2">
          {options.map((option) => {
            const id = `accept-network-${option.network}`;
            const checked = option.network === network;
            const quote = option.quote;
            return (
              <label
                key={option.network}
                htmlFor={id}
                className={`flex cursor-pointer items-start gap-3 rounded-[var(--radius-control)] border bg-surface p-3 ${
                  checked ? "border-accent ring-2 ring-accent/30" : "border-line-strong"
                }`}
              >
                <input
                  id={id}
                  type="radio"
                  name="accept-network"
                  value={option.network}
                  checked={checked}
                  disabled={fieldsDisabled || Boolean(option.belowMinPrice)}
                  onChange={() => chooseNetwork(option.network)}
                  className="mt-1"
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
                    <span className="block text-fg" data-testid={`accept-quote-${option.network}`}>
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
      </fieldset>

      {network && (
        <div className="space-y-1">
          <label htmlFor="refund-address" className="text-sm font-medium text-fg">
            {t("addressLabel", { network: networkLabel(network) })}
          </label>
          <p id="refund-address-hint" className="text-xs text-fg-muted">
            {t("addressHint", { network: networkLabel(network) })}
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
            }}
            disabled={hasDefault || fieldsDisabled}
            autoComplete="off"
            spellCheck={false}
            placeholder={networkMeta(network).addressPlaceholder}
            aria-describedby="refund-address-hint"
            required
            className="w-full rounded-[var(--radius-control)] border border-line-strong bg-surface px-3 py-2 font-mono text-sm text-fg focus:outline-none focus:ring-2 focus:ring-accent/25 disabled:bg-surface-2"
          />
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
          {needsChecksumConfirm && (
            <label className="flex items-start gap-2 rounded-[var(--radius-control)] border border-warning/30 bg-warning-soft p-2 text-xs text-warning-text">
              <input
                type="checkbox"
                checked={checksumConfirmed}
                onChange={(e) => setChecksumConfirmed(e.target.checked)}
                disabled={fieldsDisabled}
                className="mt-0.5"
                data-testid="accept-checksum-confirm"
              />
              <span>{t("noChecksumConfirm")}</span>
            </label>
          )}
        </div>
      )}

      <div className="space-y-1">
        <label htmlFor="steam-trade-url" className="text-sm font-medium text-fg">
          {t("tradeUrlLabel")}
        </label>
        <p className="text-xs text-fg-muted">{t("tradeUrlHint")}</p>
        <input
          id="steam-trade-url"
          data-testid="accept-trade-url-input"
          type="text"
          value={tradeUrl}
          onChange={(e) => setTradeUrl(e.target.value)}
          disabled={fieldsDisabled}
          autoComplete="off"
          placeholder="https://steamcommunity.com/tradeoffer/new/?partner=...&token=..."
          required
          className="w-full rounded-[var(--radius-control)] border border-line-strong bg-surface px-3 py-2 font-mono text-sm text-fg focus:outline-none focus:ring-2 focus:ring-accent/25 disabled:bg-surface-2"
        />
        {defaultSteamTradeUrl && (
          <p className="text-xs text-fg-muted">{t("tradeUrlUsingProfile")}</p>
        )}
      </div>
      {error && (
        <div
          className="space-y-1 rounded-[var(--radius-control)] border border-danger/30 bg-danger-soft p-2 text-sm text-danger-text"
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
        <p className="rounded-[var(--radius-control)] border border-line bg-surface-2 p-2 text-sm text-fg">
          {disabledReason}
        </p>
      )}
      {/* T167 — before committing: the payment window is far shorter than a
          Turkish exchange's 48/72-hour withdrawal wait (MASAK Tebliğ 29 m. 4/3). */}
      <BuyerExchangeNotice variant="short" />
      <button
        type="submit"
        data-testid="accept-submit"
        disabled={fieldsDisabled || network === null}
        className="w-full rounded-[var(--radius-control)] bg-accent px-4 h-10 text-sm font-medium text-accent-fg transition-colors hover:bg-accent-hover disabled:cursor-not-allowed disabled:opacity-45"
      >
        {submitting ? t("submitting") : t("submit")}
      </button>
    </form>
  );
}
