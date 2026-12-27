"use client";

import Link from "next/link";
import { useLocale, useTranslations } from "next-intl";
import { ItemCard, type ItemCardItem } from "@/components/common";
import { BlockchainNetwork, StablecoinType } from "@/types/enums";
import type { SellerNetworkOption } from "@/lib/transactions/networkChoice";
import { networkLabel } from "@/lib/utils/blockchain";
import { maskAddress } from "@/components/transactions/detail/helpers";
import type { TransactionParamsResponse } from "@/lib/api/transactions";
import type { SteamInventoryItem } from "@/lib/api/steam";
import { cn } from "@/lib/utils/cn";
import { formatStablecoin } from "@/lib/utils/format";
import { calculateCommission } from "@/lib/utils/money";

export interface Step2DetailsProps {
  item: SteamInventoryItem;
  params: TransactionParamsResponse;
  stablecoin: StablecoinType;
  price: string;
  paymentTimeoutHours: number;
  priceError: string | null;
  /**
   * T156 — the networks on offer (`supportedNetworks` only — a closed network
   * is not in the list) and whether each can be ticked (payout address saved).
   */
  networkOptions: readonly SellerNetworkOption[];
  acceptedNetworks: readonly BlockchainNetwork[];
  onToggleNetwork: (network: BlockchainNetwork) => void;
  onChangeItem: () => void;
  onChangePrice: (value: string) => void;
  onChangeTimeout: (value: number) => void;
}

function toCardItem(item: SteamInventoryItem): ItemCardItem {
  return {
    steamItemId: item.assetId,
    name: item.name,
    type: item.type,
    wear: item.wear,
    imageUrl: item.imageUrl,
    tradeable: item.tradeable,
  };
}

// T144 — same rule as the backend (truncated to the cent), so the preview
// is the commission the transaction will actually carry.
function commissionPreview(price: string, rate: number, stablecoin: StablecoinType): string | null {
  const commission = calculateCommission(price, rate);
  return commission === null ? null : formatStablecoin(commission, stablecoin);
}

export function Step2Details({
  item,
  params,
  stablecoin,
  price,
  paymentTimeoutHours,
  priceError,
  networkOptions,
  acceptedNetworks,
  onToggleNetwork,
  onChangeItem,
  onChangePrice,
  onChangeTimeout,
}: Step2DetailsProps) {
  const t = useTranslations("newTransaction.step2");
  const locale = useLocale();
  const commission = commissionPreview(price, params.commissionRate, stablecoin);
  const commissionPercent = (params.commissionRate * 100).toFixed(0);

  const timeoutOptions: number[] = [];
  for (let h = params.paymentTimeout.minHours; h <= params.paymentTimeout.maxHours; h += 1) {
    timeoutOptions.push(h);
  }

  return (
    <div className="space-y-5">
      <h2 className="text-lg font-semibold text-fg">{t("title")}</h2>

      <div className="space-y-2">
        <p className="text-sm font-medium text-fg">{t("selectedItem")}</p>
        <div className="flex items-center gap-3">
          <div className="min-w-0 flex-1">
            <ItemCard variant="compact" item={toCardItem(item)} />
          </div>
          <button
            type="button"
            onClick={onChangeItem}
            className="rounded-[var(--radius-control)] border border-line bg-surface-2 px-4 h-10 text-sm font-medium text-fg transition-colors hover:border-line-strong hover:bg-raised disabled:cursor-not-allowed disabled:opacity-45"
          >
            {t("changeItem")}
          </button>
        </div>
      </div>

      {/* T166 (11 §F8 K2, 04 §6.2) — no stablecoin toggle: the token is
          always USDT; the price suffix below names it. */}

      <fieldset className="space-y-2" aria-describedby="networks-hint">
        <legend className="text-sm font-medium text-fg">{t("networks.label")}</legend>
        <p id="networks-hint" className="text-xs text-fg-subtle">
          {t("networks.hint")}
        </p>
        <ul className="space-y-2">
          {networkOptions.map((option) => {
            const id = `network-${option.network}`;
            const checked = option.selectable && acceptedNetworks.includes(option.network);
            return (
              <li
                key={option.network}
                className={cn(
                  "rounded-[var(--radius-control)] border p-3",
                  checked ? "border-accent bg-accent-soft" : "border-line-strong bg-surface",
                  !option.selectable && "bg-surface-2",
                )}
              >
                <div className="flex items-start gap-3">
                  <input
                    id={id}
                    type="checkbox"
                    checked={checked}
                    disabled={!option.selectable}
                    data-track="TX_CREATE_NETWORK_TOGGLE"
                    data-track-detail={option.network}
                    onChange={() => onToggleNetwork(option.network)}
                    aria-describedby={`${id}-note`}
                    className="mt-1"
                    data-testid={`network-option-${option.network}`}
                  />
                  <div className="min-w-0 flex-1">
                    <label htmlFor={id} className="text-sm font-semibold text-fg">
                      {networkLabel(option.network)}
                    </label>
                    <div id={`${id}-note`} className="space-y-0.5 text-xs text-fg-muted">
                      {option.payoutAddress ? (
                        <p>
                          {t("networks.payoutAddress")}:{" "}
                          <span className="font-mono" title={option.payoutAddress}>
                            {maskAddress(option.payoutAddress)}
                          </span>
                        </p>
                      ) : (
                        <p className="text-danger-text">
                          {t("networks.noPayoutAddress")}{" "}
                          <Link href={`/${locale}/profile`} className="underline">
                            {t("networks.addInProfile")}
                          </Link>
                        </p>
                      )}
                      {option.belowMinPrice && (
                        <p
                          className="text-warning-text"
                          data-testid={`network-below-min-${option.network}`}
                        >
                          {t("networks.belowNetworkMin", {
                            network: networkLabel(option.network),
                            min: option.belowMinPrice,
                          })}
                        </p>
                      )}
                      <p>
                        {option.network === BlockchainNetwork.TRON
                          ? t("networks.tronFeeNote")
                          : t("networks.ethereumFeeNote")}
                      </p>
                    </div>
                  </div>
                </div>
              </li>
            );
          })}
        </ul>
        {acceptedNetworks.length === 0 && (
          <p role="alert" className="text-xs text-danger-text">
            {t("networks.noneSelected")}
          </p>
        )}
      </fieldset>

      <div className="space-y-1">
        <label htmlFor="price" className="text-sm font-medium text-fg">
          {t("price.label")}
        </label>
        <div className="flex items-stretch gap-0 overflow-hidden rounded-[var(--radius-control)] border border-line-strong focus-within:border-accent focus-within:ring-2 focus-within:ring-accent/30">
          <input
            id="price"
            type="number"
            inputMode="decimal"
            min={params.minPrice}
            max={params.maxPrice}
            step="0.01"
            value={price}
            onChange={(e) => onChangePrice(e.target.value)}
            className="min-w-0 flex-1 px-3 py-2 text-sm focus:outline-none"
            aria-describedby="price-hint"
            aria-invalid={priceError ? "true" : undefined}
          />
          <span className="flex items-center bg-surface-2 px-3 text-sm font-semibold text-fg">
            {stablecoin}
          </span>
        </div>
        <p id="price-hint" className="text-xs text-fg-subtle">
          {t("price.range", { min: params.minPrice, max: params.maxPrice })}
        </p>
        {priceError && <p className="text-xs text-danger-text">{priceError}</p>}
      </div>

      <div className="space-y-1">
        <label htmlFor="paymentTimeout" className="text-sm font-medium text-fg">
          {t("timeout.label")}
        </label>
        <select
          id="paymentTimeout"
          value={paymentTimeoutHours}
          onChange={(e) => onChangeTimeout(Number(e.target.value))}
          className="w-full rounded-[var(--radius-control)] border border-line-strong bg-surface px-3 py-2 text-sm focus:border-accent focus:outline-none focus:ring-2 focus:ring-accent/25"
        >
          {timeoutOptions.map((h) => (
            <option key={h} value={h}>
              {t("timeout.hours", { hours: h })}
            </option>
          ))}
        </select>
        <p className="text-xs text-fg-subtle">{t("timeout.hint")}</p>
      </div>

      <div className="rounded-[var(--radius-control)] border border-line bg-surface-2 p-3">
        <p className="text-xs font-medium text-fg">{t("commission.label")}</p>
        <p className="mt-1 text-sm text-fg">
          {commission
            ? t("commission.value", { percent: commissionPercent, amount: commission })
            : t("commission.placeholder", { percent: commissionPercent })}
        </p>
      </div>
    </div>
  );
}
