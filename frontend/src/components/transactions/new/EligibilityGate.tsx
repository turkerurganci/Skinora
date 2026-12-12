"use client";

import { useLocale, useTranslations } from "next-intl";
import Link from "next/link";
import { buttonClasses } from "@/components/ui/Button";
import { CountdownTimer } from "@/components/common";
import type { EligibilityResponse } from "@/lib/api/transactions";
import type { NetworkGateReason } from "@/lib/transactions/networkChoice";
import { networkLabel } from "@/lib/utils/blockchain";
import type { BlockchainNetwork } from "@/types/enums";

/**
 * Reason codes emitted by `GET /transactions/eligibility` mapped from the
 * backend `TransactionErrorCodes.EligibilityReasons` static class. Kept inline
 * (rather than imported from a shared barrel) to make the mapping table
 * legible from the gate UI in isolation.
 */
const REASON = {
  MA: "MOBILE_AUTHENTICATOR_REQUIRED",
  FLAGGED: "ACCOUNT_FLAGGED",
  CANCEL_COOLDOWN: "CANCEL_COOLDOWN_ACTIVE",
  CONCURRENT: "CONCURRENT_LIMIT_REACHED",
  NEW_ACCOUNT: "NEW_ACCOUNT_LIMIT_REACHED",
  PAYOUT_COOLDOWN: "PAYOUT_ADDRESS_COOLDOWN_ACTIVE",
  WALLET_MISSING: "SELLER_WALLET_ADDRESS_MISSING",
  // 08 §2.2a — Steam'in kendi takas kısıtları. MA ile karıştırılmamalı: kısıtlı
  // hesap da "bekletme 0 saniye" döndürüyor, yani MA rozeti yeşilken bu iki
  // engel sessizce duruyordu.
  STEAM_LIMITED: "STEAM_ACCOUNT_LIMITED",
  STEAM_TOO_NEW: "STEAM_ACCOUNT_TOO_NEW",
  // Bu listedeki TEK geçici sebep: "Steam'e sorulamadı". Kalıcı bir ret gibi
  // gösterilmemeli, yoksa kullanıcı düzeltemeyeceği bir şeyin peşine düşer.
  STEAM_UNAVAILABLE: "STEAM_UNAVAILABLE",
} as const;

export interface EligibilityGateProps {
  eligibility: EligibilityResponse;
}

/**
 * Computes the effective gating reasons — every reason blocks.
 *
 * `SELLER_WALLET_ADDRESS_MISSING` used to be filtered out here, on the premise
 * that 04 §7.2 step 3 let the seller type the address inline. That premise was
 * never true in practice: the wizard put the typed address in the request body,
 * but the backend gate read the PROFILE, so the seller filled four steps and hit
 * a 422 dead end (`Prova-InlineSellerWalletUnreachable`). The payout address is
 * now read from the profile only, so the inline field is gone and this reason is
 * a real gate — surfaced up front with a link to the profile page.
 */
export function getBlockingReasons(eligibility: EligibilityResponse): string[] {
  if (eligibility.eligible) return [];
  return eligibility.reasons ?? [];
}

export function EligibilityGate({ eligibility }: EligibilityGateProps) {
  const t = useTranslations("newTransaction.gate");
  const locale = useLocale();
  const reasons = getBlockingReasons(eligibility);
  if (reasons.length === 0) return null;

  return (
    <div className="space-y-3" role="region" aria-label={t("regionLabel")}>
      {reasons.map((reason) => (
        <ReasonBanner
          key={reason}
          reason={reason}
          eligibility={eligibility}
          locale={locale}
          t={t}
        />
      ))}
    </div>
  );
}

interface ReasonBannerProps {
  reason: string;
  eligibility: EligibilityResponse;
  locale: string;
  t: ReturnType<typeof useTranslations<"newTransaction.gate">>;
}

function ReasonBanner({ reason, eligibility, locale, t }: ReasonBannerProps) {
  switch (reason) {
    case REASON.MA:
      return (
        <Banner tone="setup" title={t("ma.title")} description={t("ma.description")}>
          <Link
            href={`/${locale}/auth/mobile-authenticator`}
            className={buttonClasses({ variant: "primary", size: "sm" })}
          >
            {t("ma.cta")}
          </Link>
        </Banner>
      );
    case REASON.FLAGGED:
      return (
        <Banner tone="orange" title={t("flagged.title")} description={t("flagged.description")} />
      );
    case REASON.CONCURRENT: {
      const { current, max } = eligibility.concurrentLimit;
      return (
        <Banner
          tone="amber"
          title={t("concurrent.title")}
          description={t("concurrent.description", { current, max })}
        />
      );
    }
    case REASON.NEW_ACCOUNT: {
      const current = eligibility.newAccountLimit.current ?? 0;
      const max = eligibility.newAccountLimit.max ?? 0;
      return (
        <Banner
          tone="amber"
          title={t("newAccount.title")}
          description={t("newAccount.description", { current, max })}
        />
      );
    }
    case REASON.CANCEL_COOLDOWN: {
      const expiresAt = eligibility.cancelCooldown.expiresAt;
      return (
        <Banner tone="amber" title={t("cancelCooldown.title")}>
          <p className="text-sm text-warning-text">{t("cancelCooldown.description")}</p>
          {expiresAt && (
            <div className="mt-2">
              <CountdownTimer deadline={expiresAt} warningThresholdSeconds={300} format="verbose" />
            </div>
          )}
        </Banner>
      );
    }
    case REASON.PAYOUT_COOLDOWN:
      return (
        <Banner
          tone="amber"
          title={t("payoutCooldown.title")}
          description={t("payoutCooldown.description")}
        />
      );
    case REASON.WALLET_MISSING:
      return (
        <Banner
          tone="setup"
          title={t("walletMissing.title")}
          description={t("walletMissing.description")}
        >
          <Link
            href={`/${locale}/profile`}
            className={buttonClasses({ variant: "primary", size: "sm" })}
          >
            {t("walletMissing.cta")}
          </Link>
        </Banner>
      );
    case REASON.STEAM_LIMITED:
      return (
        <Banner
          tone="red"
          title={t("steamLimited.title")}
          description={t("steamLimited.description")}
        />
      );
    case REASON.STEAM_TOO_NEW: {
      // Bu listedeki tek "beklemekle geçen" engel, ve bitiş tarihini satıcı
      // hiçbir yerden göremiyor — sayıyı sunucu hesaplıyor ve bu tura kadar
      // sınırda atılıyordu. Sayı yoksa metin sayısız hâline düşer: eski
      // sunucuya konuşan bir istemci "kalan: gün" gibi yarım bir cümle
      // görmemeli.
      const days = eligibility.steamAccountRemainingDays;
      return (
        <Banner
          tone="amber"
          title={t("steamTooNew.title")}
          description={
            typeof days === "number"
              ? t("steamTooNew.descriptionWithDays", { days })
              : t("steamTooNew.description")
          }
        />
      );
    }
    case REASON.STEAM_UNAVAILABLE:
      // Amber, kırmızı değil: engel kullanıcıda değil, geçici bir arızada.
      return (
        <Banner
          tone="amber"
          title={t("steamUnavailable.title")}
          description={t("steamUnavailable.description")}
        />
      );
    default:
      return <Banner tone="red" title={t("unknown.title")} description={reason} />;
  }
}

export interface NetworkGateProps {
  reason: NetworkGateReason;
  /** `supportedNetworks` of `GET /transactions/params` — the networks open now. */
  openNetworks: readonly BlockchainNetwork[];
}

/**
 * T156 (11 T156, from the T147 validation) — the form-level gate the
 * eligibility endpoint cannot raise: eligibility asks "does the seller have a
 * payout address on ANY network" and ignores which networks are open (T147
 * decision iv), so a seller whose only address is on a closed network passes
 * it. Same banner language as the reasons above, with the open networks named
 * so the seller knows which address to add.
 */
export function NetworkGate({ reason, openNetworks }: NetworkGateProps) {
  const t = useTranslations("newTransaction.gate");
  const locale = useLocale();
  return (
    <div className="space-y-3" role="region" aria-label={t("regionLabel")}>
      {reason === "NO_OPEN_NETWORK" ? (
        <Banner
          tone="amber"
          title={t("noOpenNetwork.title")}
          description={t("noOpenNetwork.description")}
        />
      ) : (
        <Banner
          tone="setup"
          title={t("noPayoutOnOpenNetwork.title")}
          description={t("noPayoutOnOpenNetwork.description", {
            networks: openNetworks.map(networkLabel).join(", "),
          })}
        >
          <Link
            href={`/${locale}/profile`}
            className={buttonClasses({ variant: "primary", size: "sm" })}
          >
            {t("walletMissing.cta")}
          </Link>
        </Banner>
      )}
    </div>
  );
}

// Orta 16 — kurulum adımı (MA, ödeme adresi) hata değildir: nötr kart + vurgu.
type BannerTone = "setup" | "red" | "orange" | "amber";

const TONE_STYLES: Record<BannerTone, string> = {
  setup: "surface-card border-accent/30 text-fg [&_p]:text-fg-muted",
  red: "border-danger/30 bg-danger-soft text-danger-text",
  orange: "border-warning/30 bg-warning-soft text-warning-text",
  amber: "border-warning/30 bg-warning-soft text-warning-text",
};

interface BannerProps {
  tone: BannerTone;
  title: string;
  description?: string;
  children?: React.ReactNode;
}

function Banner({ tone, title, description, children }: BannerProps) {
  return (
    <div
      role={tone === "setup" ? "note" : "alert"}
      className={`rounded-[var(--radius-card)] border p-4 ${TONE_STYLES[tone]}`}
      data-tone={tone}
    >
      <h3 className="text-sm font-semibold">{title}</h3>
      {description && <p className="mt-1 text-sm">{description}</p>}
      {children && <div className="mt-3">{children}</div>}
    </div>
  );
}
