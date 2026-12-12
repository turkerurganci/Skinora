"use client";

import { useState } from "react";
import Link from "next/link";
import { useLocale, useTranslations } from "next-intl";
import { Star, UserRound } from "lucide-react";
import type { TransactionDetailParty } from "@/lib/api/transactions";
import { Badge } from "@/components/ui/Badge";

export interface PartiesPanelProps {
  seller: TransactionDetailParty;
  buyer?: TransactionDetailParty | null;
  /** The viewer's side, to mark their own card ("Sen"). */
  viewerRole?: "seller" | "buyer" | null;
  /**
   * T172i (Orta 17) — the seller named the buyer by Steam ID: before
   * acceptance the buyer slot says that person is expected, not "anyone".
   */
  buyerTargeted?: boolean;
}

/**
 * 04 §7.3 sabit layout — "Satıcı ←──→ Alıcı".
 *
 * T172i (Orta 10): the detail DTO carries no account age, so no empty
 * "Hesap yaşı:" row; a party with no rating yet reads "Yeni kullanıcı" instead
 * of five grey stars that look like a zero score. The rows are compact so the
 * panel fits the side column on wide screens.
 */
export function PartiesPanel({ seller, buyer, viewerRole, buyerTargeted }: PartiesPanelProps) {
  const t = useTranslations("transactionDetail.parties");
  return (
    <section className="surface-card divide-y divide-line" aria-label={t("title")}>
      <PartyRow party={seller} label={t("seller")} isViewer={viewerRole === "seller"} />
      {buyer ? (
        <PartyRow party={buyer} label={t("buyer")} isViewer={viewerRole === "buyer"} />
      ) : (
        <div className="flex items-center gap-3 p-4" data-testid="parties-buyer-pending">
          <span className="flex h-10 w-10 shrink-0 items-center justify-center rounded-full border border-dashed border-line-strong text-fg-subtle">
            <UserRound className="h-5 w-5" aria-hidden="true" />
          </span>
          <div className="min-w-0">
            <p className="text-xs font-medium uppercase tracking-wide text-fg-subtle">
              {t("buyer")}
            </p>
            <p className="text-sm text-fg-muted">
              {viewerRole === "buyer"
                ? t("buyerPendingYou")
                : buyerTargeted
                  ? t("buyerTargeted")
                  : t("buyerPending")}
            </p>
          </div>
        </div>
      )}
    </section>
  );
}

function PartyRow({
  party,
  label,
  isViewer,
}: {
  party: TransactionDetailParty;
  label: string;
  isViewer: boolean;
}) {
  const t = useTranslations("transactionDetail.parties");
  const locale = useLocale();
  const [avatarFailed, setAvatarFailed] = useState(false);
  const completed = party.completedTransactionCount ?? 0;
  const score = party.reputationScore ?? null;
  const rated = score !== null && score > 0 && completed > 0;

  const name = party.steamId ? (
    <Link
      href={`/${locale}/users/${party.steamId}`}
      className="truncate font-semibold text-fg hover:text-accent"
    >
      {party.displayName}
    </Link>
  ) : (
    <span className="truncate font-semibold text-fg">{party.displayName}</span>
  );

  return (
    <div className="flex items-center gap-3 p-4" data-testid="party-row">
      {party.avatarUrl && !avatarFailed ? (
        // eslint-disable-next-line @next/next/no-img-element
        <img
          src={party.avatarUrl}
          alt=""
          onError={() => setAvatarFailed(true)}
          className="h-10 w-10 shrink-0 rounded-full"
        />
      ) : (
        <span className="flex h-10 w-10 shrink-0 items-center justify-center rounded-full bg-surface-2 text-fg-subtle">
          <UserRound className="h-5 w-5" aria-hidden="true" />
        </span>
      )}
      <div className="min-w-0 flex-1">
        <p className="text-xs font-medium uppercase tracking-wide text-fg-subtle">{label}</p>
        <div className="flex min-w-0 items-center gap-2">
          {name}
          {isViewer && <Badge tone="accent">{t("you")}</Badge>}
        </div>
        <div className="mt-0.5 flex flex-wrap items-center gap-x-2 gap-y-1 text-xs text-fg-muted">
          {rated ? (
            <span className="inline-flex items-center gap-1" aria-label={`${score}/5`}>
              <Star className="h-3.5 w-3.5 fill-warning text-warning" aria-hidden="true" />
              <span className="num font-medium text-fg">{score!.toFixed(1)}</span>
            </span>
          ) : (
            <Badge tone="neutral" data-testid="party-new-user">
              {t("newUser")}
            </Badge>
          )}
          <span>{t("completed", { count: completed })}</span>
        </div>
      </div>
    </div>
  );
}
