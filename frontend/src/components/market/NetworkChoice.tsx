"use client";

import { useId, type ReactNode } from "react";
import { useTranslations } from "next-intl";
import type { MarketNetworkStatus } from "@/lib/market/types";
import { networkLabel, parseNetwork } from "@/lib/utils/blockchain";
import { cn } from "@/lib/utils/cn";

/** Bilinen ağ adıyla, bilinmeyen gelen değerle yazılır; başka bir ağa benzetilmez. */
export function marketNetworkLabel(value: string): string {
  const network = parseNetwork(value);
  return network ? networkLabel(network) : value;
}

export interface NetworkChoiceProps {
  /** Pazar yerinde açık ağlar (MK1) ya da ilanın satılabilir ağları. */
  networks: MarketNetworkStatus[];
  value: string | null;
  onChange: (network: string) => void;
  /** T210: ağın yanında yazan (S28'de o ağdaki toplam). */
  detail?: (network: string) => ReactNode;
  /** T210: adı üstündeki başlık yazıyor; yalnız ekran okuyucuya kalır. */
  isLabelHidden?: boolean;
  /** T210: tek ağ kalsa da düz metne dönmez; onu kişi kendisi seçer. */
  mustChoose?: boolean;
  className?: string;
}

/**
 * T208 kriter 8 — ağ adları açık ağların listesinden gelir; ekranda sabit ağ
 * yoktur. Tek ağ açıkken seçim yerine düz metin durur. Seçilen değer her iki
 * hâlde de çağıranındır: tek ağda da ağı o gönderir.
 */
export function NetworkChoice({
  networks,
  value,
  onChange,
  detail,
  isLabelHidden = false,
  mustChoose = false,
  className,
}: NetworkChoiceProps) {
  const t = useTranslations("marketCommon.network");
  const name = useId();

  if (networks.length === 0 || (networks.length === 1 && !mustChoose)) {
    const only = networks[0];
    return (
      <p className={cn("text-sm text-fg", className)} data-testid="network-text">
        <span className="text-fg-muted">{t("label")}: </span>
        {only ? marketNetworkLabel(only.network) : t("none")}
        {only && detail?.(only.network)}
        {only && !only.acceptsNewOrders && (
          <span className="block text-xs text-warning-text">{t("paused")}</span>
        )}
      </p>
    );
  }

  return (
    <fieldset className={cn("min-w-0", className)}>
      <legend className={isLabelHidden ? "sr-only" : "text-sm text-fg-muted"}>{t("label")}</legend>
      <div className="mt-2 flex flex-wrap gap-2">
        {networks.map((option) => (
          <label
            key={option.network}
            className={cn(
              "inline-flex min-h-11 items-center gap-2 rounded-[var(--radius-control)] border px-3 text-sm text-fg has-[:focus-visible]:outline-2 has-[:focus-visible]:outline-offset-2 has-[:focus-visible]:outline-accent",
              value === option.network ? "border-accent bg-accent-soft" : "border-line-strong",
              option.acceptsNewOrders ? "cursor-pointer" : "cursor-not-allowed text-fg-muted",
            )}
          >
            <input
              type="radio"
              name={name}
              value={option.network}
              checked={value === option.network}
              disabled={!option.acceptsNewOrders}
              onChange={() => onChange(option.network)}
              className="accent-accent"
            />
            <span>
              {marketNetworkLabel(option.network)}
              {detail?.(option.network)}
              {!option.acceptsNewOrders && (
                <span className="block text-xs text-warning-text">{t("paused")}</span>
              )}
            </span>
          </label>
        ))}
      </div>
    </fieldset>
  );
}
