"use client";

import { useEffect, useRef } from "react";
import { useTranslations } from "next-intl";
import { Clock } from "lucide-react";
import { ItemImage } from "@/components/ui/ItemImage";
import { buttonClasses } from "@/components/ui/Button";
import { Spinner } from "@/components/common/LoadingState";
import { BlockchainNetwork, BuyerIdentificationMethod, StablecoinType } from "@/types/enums";
import { networkLabel } from "@/lib/utils/blockchain";
import type { SellerNetworkOption } from "@/lib/transactions/networkChoice";
import { formatStablecoin } from "@/lib/utils/format";
import { calculateCommission } from "@/lib/utils/money";
import type { SteamInventoryItem } from "@/lib/api/steam";

export interface Step4SummaryProps {
  item: SteamInventoryItem;
  stablecoin: StablecoinType;
  price: string;
  commissionRate: number;
  paymentTimeoutHours: number;
  buyerMethod: BuyerIdentificationMethod;
  buyerSteamId: string;
  /** T156 — the networks the listing is created with (step 2). */
  acceptedNetworks: readonly BlockchainNetwork[];
  /** Carries each network's payout address (06 §3.5b snapshot source). */
  networkOptions: readonly SellerNetworkOption[];
  /** Error panel; `network` is the label of `error.details.network` when present. */
  submitError: { message: string; network?: string } | null;
  isSubmitting: boolean;
  onBack: () => void;
  onSubmit: () => void;
}

function maskAddress(address: string): string {
  if (address.length <= 12) return address;
  return `${address.slice(0, 6)}…${address.slice(-4)}`;
}

export function Step4Summary({
  item,
  stablecoin,
  price,
  commissionRate,
  paymentTimeoutHours,
  buyerMethod,
  buyerSteamId,
  acceptedNetworks,
  networkOptions,
  submitError,
  isSubmitting,
  onBack,
  onSubmit,
}: Step4SummaryProps) {
  const t = useTranslations("newTransaction.step4");
  // T144 — same rule as the backend (truncated to the cent), so the preview
  // is the commission the transaction will actually carry.
  const commission = calculateCommission(price, commissionRate);
  const commissionDisplay =
    commission !== null ? formatStablecoin(commission, stablecoin) : `— ${stablecoin}`;

  // Düşük 5 — çift tık iki POST gönderiyordu: isSubmitting bir sonraki
  // boyamada gelir, kilit aynı tıklama turunda kapanır.
  const submitLock = useRef(false);
  useEffect(() => {
    if (!isSubmitting) submitLock.current = false;
  }, [isSubmitting]);
  const handleSubmit = () => {
    if (submitLock.current || isSubmitting) return;
    submitLock.current = true;
    onSubmit();
  };
  const hasTron = acceptedNetworks.includes(BlockchainNetwork.TRON);

  return (
    <div className="space-y-5">
      <h2 className="text-lg font-semibold text-fg">{t("title")}</h2>

      {/* Orta 15 — karar anında satıcının eline geçecek tutar ve ne zaman. */}
      <div className="surface-card flex flex-col gap-4 p-5 sm:flex-row sm:items-center">
        <ItemImage src={item.imageUrl} name={item.name} type={item.type} size="md" />
        <div className="min-w-0 flex-1">
          <p className="line-clamp-2 text-[15px] font-semibold text-fg">{item.name}</p>
          {item.wear && <p className="mt-0.5 text-xs text-fg-subtle">{item.wear}</p>}
        </div>
        <div className="sm:text-right" data-testid="summary-you-receive">
          <p className="text-xs font-medium uppercase tracking-wide text-fg-subtle">
            {t("youReceive")}
          </p>
          <p className="num mt-1 text-2xl font-semibold text-fg">
            {formatStablecoin(price, stablecoin)}
          </p>
          <p className="mt-1 text-xs text-fg-muted">{t("youReceiveHint")}</p>
        </div>
      </div>

      <div className="flex gap-3 rounded-[var(--radius-control)] border border-info/30 bg-info-soft px-4 py-3 text-sm text-fg">
        <Clock className="mt-0.5 h-4 w-4 flex-none text-info-text" aria-hidden="true" />
        <div className="space-y-1">
          <p>{t("payoutTiming")}</p>
          {hasTron && <p className="text-xs text-fg-muted">{t("tronFeeNote")}</p>}
        </div>
      </div>

      <section aria-label={t("details")}>
        <dl className="divide-y divide-line rounded-[var(--radius-card)] border border-line bg-surface">
          <Row label={t("rows.price")}>
            <span className="num text-sm text-fg">{formatStablecoin(price, stablecoin)}</span>
          </Row>
          <Row label={t("rows.commission")}>
            <span className="num text-sm text-fg-muted">
              {commissionDisplay} <span className="text-xs">({t("rows.commissionPayer")})</span>
            </span>
          </Row>
          <Row label={t("rows.networks")}>
            <ul className="space-y-0.5 text-sm text-fg" data-testid="summary-networks">
              {acceptedNetworks.map((network) => (
                <li key={network}>
                  {stablecoin} · {networkLabel(network)}
                </li>
              ))}
            </ul>
          </Row>
          <Row label={t("rows.timeout")}>
            <span className="text-sm text-fg">
              {t("rows.timeoutValue", { hours: paymentTimeoutHours })}
            </span>
          </Row>
          <Row label={t("rows.buyer")}>
            {buyerMethod === BuyerIdentificationMethod.STEAM_ID ? (
              <span className="num text-sm text-fg">
                {t("rows.buyerSteamId", { steamId: buyerSteamId })}
              </span>
            ) : (
              <span className="text-sm text-fg">{t("rows.buyerOpenLink")}</span>
            )}
          </Row>
          <Row label={t("rows.wallet")}>
            <ul className="space-y-0.5 text-sm text-fg">
              {acceptedNetworks.map((network) => {
                const address =
                  networkOptions.find((o) => o.network === network)?.payoutAddress ?? "";
                return (
                  <li key={network}>
                    <span className="text-xs text-fg-subtle">{networkLabel(network)}:</span>{" "}
                    <span className="font-mono" title={address}>
                      {maskAddress(address)}
                    </span>
                  </li>
                );
              })}
            </ul>
          </Row>
        </dl>
      </section>

      {submitError && (
        <div
          role="alert"
          className="rounded-[var(--radius-control)] border border-danger/30 bg-danger-soft p-3 text-sm text-danger-text"
        >
          <p>{submitError.message}</p>
          {submitError.network && (
            <p className="mt-1 text-xs">{t("errorNetwork", { network: submitError.network })}</p>
          )}
        </div>
      )}

      <div className="flex flex-col-reverse gap-2 sm:flex-row sm:justify-between">
        <button
          type="button"
          data-track="TX_CREATE_BACK"
          onClick={onBack}
          disabled={isSubmitting}
          className={buttonClasses({ variant: "secondary" })}
        >
          {t("back")}
        </button>
        <button
          type="button"
          data-track="TX_CREATE_SUBMIT"
          onClick={handleSubmit}
          disabled={isSubmitting}
          aria-busy={isSubmitting || undefined}
          className={buttonClasses({ size: "lg" })}
        >
          {isSubmitting && <Spinner size="sm" />}
          {isSubmitting ? t("submitting") : t("submit")}
        </button>
      </div>
    </div>
  );
}

function Row({ label, children }: { label: string; children: React.ReactNode }) {
  return (
    <div className="flex flex-col gap-1 px-4 py-3 sm:flex-row sm:items-center sm:gap-6">
      <dt className="w-36 flex-shrink-0 text-xs font-medium text-fg-subtle">{label}</dt>
      <dd className="min-w-0 flex-1">{children}</dd>
    </div>
  );
}
