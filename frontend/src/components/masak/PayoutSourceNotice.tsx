"use client";

import { useTranslations } from "next-intl";
import { ChevronDown, Landmark } from "lucide-react";
import { CopyButton } from "@/components/common";
import { useOperatorValues } from "@/components/legal/useOperatorValues";
import { payoutSourceFor, usePayoutSources } from "@/lib/hooks/usePayoutSources";
import { ALL_NETWORKS, networkLabel } from "@/lib/utils/blockchain";
import type { BlockchainNetwork } from "@/types/enums";

export interface PayoutSourceNoticeProps {
  /**
   * The network the payout moves on. Given (transaction screens) → only that
   * network's sender. Omitted (profile, help page) → every configured network.
   */
  network?: BlockchainNetwork | null;
  /** `compact` drops the title — for use inside an existing panel. */
  compact?: boolean;
  /** T172i — başlık tıklanınca açılır (profil: uzun metin kartı ezmesin). */
  collapsible?: boolean;
}

/**
 * T167 — the seller's side of MASAK (Tedbirler Yönetmeliği m. 24/A-6): a
 * Turkish exchange asks its customer to declare the sender of a deposit that
 * comes from a wallet not registered with any crypto-asset service provider.
 * Every Skinora payout on a network leaves from that network's one hot wallet
 * (05 §3.3; measured in T167 — the payout endpoint takes no deposit index and
 * signs with the hot key only), so the seller can declare one address once.
 * The address comes from P3 (07 §10.3); while it is unknown the notice still
 * explains the declaration and says where the sender can be seen.
 */
export function PayoutSourceNotice({ network, compact, collapsible }: PayoutSourceNoticeProps) {
  const t = useTranslations("masak.seller");
  const tMasak = useTranslations("masak");
  const operator = useOperatorValues();
  const { data, isError } = usePayoutSources();
  const networks = network ? [network] : ALL_NETWORKS;
  const rows = networks
    .map((n) => ({ network: n, address: payoutSourceFor(data, n) }))
    .filter((r): r is { network: BlockchainNetwork; address: string } => r.address !== null);
  const unavailable = isError || (data !== undefined && rows.length === 0);

  const body = (
    <>
      <p>{t("declare")}</p>
      {/* T168 — Yönetmelik 24/A-6 trade name + address of the sender. */}
      {operator.operatorMode !== "unnamed" && (
        <p data-testid="masak-seller-entity">{tMasak("entityDetails", operator)}</p>
      )}
      {rows.map((row) => (
        <div key={row.network} className="space-y-1" data-testid={`payout-source-${row.network}`}>
          <p className="text-xs font-medium text-fg-subtle">
            {t("addressLabel", { network: networkLabel(row.network) })}
          </p>
          <div className="flex items-center gap-2 rounded-[var(--radius-control)] border border-line bg-surface px-3 py-2 font-mono text-xs text-fg break-all">
            <span className="flex-1">{row.address}</span>
            <CopyButton value={row.address} />
          </div>
        </div>
      ))}
      {unavailable && <p data-testid="payout-source-unavailable">{t("addressUnavailable")}</p>}
      {rows.length > 0 && <p className="text-xs text-fg-subtle">{t("changeNote")}</p>}
    </>
  );

  if (collapsible) {
    return (
      <details
        className="group rounded-[var(--radius-control)] border border-line bg-surface-2 text-sm text-fg-muted"
        role="note"
        data-testid="masak-seller"
      >
        <summary className="flex cursor-pointer list-none items-center gap-2 px-4 py-3 font-medium text-fg [&::-webkit-details-marker]:hidden">
          <Landmark className="h-4 w-4 flex-none text-accent-text" aria-hidden="true" />
          <span className="flex-1">{t("title")}</span>
          <ChevronDown
            className="h-4 w-4 flex-none text-fg-subtle transition-transform group-open:rotate-180"
            aria-hidden="true"
          />
        </summary>
        <div className="space-y-2 border-t border-line px-4 pb-4 pt-3">{body}</div>
      </details>
    );
  }

  return (
    <div
      className="space-y-2 rounded-[var(--radius-control)] border border-line bg-surface-2 p-4 text-sm text-fg-muted"
      role="note"
      data-testid="masak-seller"
    >
      {!compact && <p className="font-medium text-fg">{t("title")}</p>}
      {body}
    </div>
  );
}
