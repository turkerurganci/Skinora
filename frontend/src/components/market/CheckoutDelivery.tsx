"use client";

import { useId, useState, type FormEvent, type ReactNode, type Ref } from "react";
import Link from "next/link";
import { useLocale, useTranslations } from "next-intl";
import {
  WalletAddressInput,
  type WalletAddressConfirmation,
} from "@/components/common/WalletAddressInput";
import { Skeleton } from "@/components/common/LoadingState";
import { maskWalletAddress } from "@/components/profile/helpers";
import { Button } from "@/components/ui/Button";
import { initiateSteamReVerify } from "@/lib/api/auth";
import { ApiError } from "@/lib/api/client";
import {
  findWallet,
  updateRefundWallet,
  updateSteamTradeUrl,
  walletChangeNeedsReAuth,
  type UserProfile,
} from "@/lib/api/users";
import { MARKET_PATHS } from "@/lib/market/catalog";
import type { CheckoutQuote } from "@/lib/market/checkout";
import { parseNetwork } from "@/lib/utils/blockchain";
import { cn } from "@/lib/utils/cn";
import { checkTradeUrl } from "@/lib/utils/tradeUrl";
import { marketNetworkLabel } from "./NetworkChoice";
import { TimeLeft } from "./TradeGate";

const STEAM_TRADE_SETTINGS = "https://steamcommunity.com/my/tradeoffers/privacy";

/** Steam onayından bu sayfaya dönen tek kullanımlık izin ve hangi ağ için istendiği. */
export interface ReturnedApproval {
  network: string;
  token: string;
}

/** Takas bağlantısı ve token'ı maskeler; partner de yazılmaz (ekran görüntüsünde kimliktir). */
export function maskTradeUrl(url: string): string {
  const token = /[?&]token=([^&]+)/.exec(url)?.[1] ?? "";
  return `steamcommunity.com/tradeoffer/…${token.slice(-3)}`;
}

function FieldError({ id, children }: { id?: string; children: ReactNode }) {
  return (
    <p id={id} role="alert" className="text-sm text-danger-text">
      {children}
    </p>
  );
}

function Row({
  title,
  children,
  boxRef,
}: {
  title: string;
  children: ReactNode;
  boxRef?: Ref<HTMLDivElement>;
}) {
  const id = useId();
  return (
    <div
      ref={boxRef}
      role="group"
      aria-labelledby={id}
      tabIndex={-1}
      className="min-w-0 space-y-2 py-4 first:pt-0 last:pb-0"
    >
      <h3 id={id} className="text-sm font-medium text-fg">
        {title}
      </h3>
      {children}
    </div>
  );
}

/**
 * Cevap gelmedi ya da sunucu hata verdi: kayıt yapılmış olabilir, "kaydedilemedi"
 * denmez.
 */
function isAnswerLost(failure: unknown): boolean {
  return !(failure instanceof ApiError) || failure.status >= 500;
}

function Saved({
  value,
  href,
  note,
  isLocked,
}: {
  value: string;
  href: string;
  note: string;
  isLocked: boolean;
}) {
  const t = useTranslations("marketCheckout.delivery");
  return (
    <>
      <p className="flex flex-wrap items-center gap-x-3 gap-y-1">
        <code className="num min-w-0 break-all font-mono text-sm text-fg">{value}</code>
        {!isLocked && (
          <Link
            href={href}
            className="inline-flex min-h-11 items-center text-sm font-medium text-accent-text hover:underline lg:min-h-8"
          >
            {t("change")}
          </Link>
        )}
      </p>
      <p className="text-xs text-fg-muted">{note}</p>
    </>
  );
}

export interface CheckoutDeliveryProps {
  listingId: string;
  /** Undefined: yükleniyor ya da yüklenemedi. */
  profile: UserProfile | undefined;
  hasTradeUrl: boolean;
  /** Seçili ağın satırı; ağ seçilmediyse null. */
  quote: CheckoutQuote | null;
  approval: ReturnedApproval | null;
  onApprovalUsed: () => void;
  onSaved: () => Promise<unknown>;
  tradeUrlError: string | null;
  refundError: ReactNode;
  tradeUrlRef: Ref<HTMLDivElement>;
  refundRef: Ref<HTMLDivElement>;
  /** Sonucu bilinmeyen bir sipariş isteği var: teslim bilgileri değiştirilemez. */
  isLocked: boolean;
}

/**
 * S28 "Teslim ve iade" (04 §7.13): takas bağlantısı ve seçilen ağın iade adresi.
 * İkisi de profildedir (U17, U4); bu siparişe özel adres yoktur.
 */
export function CheckoutDelivery({
  listingId,
  profile,
  hasTradeUrl,
  quote,
  approval,
  onApprovalUsed,
  onSaved,
  tradeUrlError,
  refundError,
  tradeUrlRef,
  refundRef,
  isLocked,
}: CheckoutDeliveryProps) {
  const t = useTranslations("marketCheckout.delivery");
  const locale = useLocale();
  const network = parseNetwork(quote?.network);
  const address = network && findWallet(profile?.wallets, network, "REFUND");
  const needsLink = !hasTradeUrl || tradeUrlError !== null;

  return (
    // Kapalı `fieldset` içindeki her alanı ve düğmeyi kapatır.
    <fieldset disabled={isLocked} className="min-w-0 divide-y divide-line">
      <Row title={t("tradeUrl")} boxRef={tradeUrlRef}>
        {needsLink ? (
          <TradeUrlForm steamId={profile?.steamId} error={tradeUrlError} onSaved={onSaved} />
        ) : (
          <Saved
            value={profile?.steamTradeUrl ? maskTradeUrl(profile.steamTradeUrl) : t("saved")}
            href={`/${locale}/settings`}
            note={t("tradeUrlNote")}
            isLocked={isLocked}
          />
        )}
      </Row>
      <Row
        title={quote ? t("refundOn", { network: marketNetworkLabel(quote.network) }) : t("refund")}
        boxRef={refundRef}
      >
        {!quote ? (
          <p className="text-sm text-fg-muted">{t(isLocked ? "saved" : "chooseNetworkFirst")}</p>
        ) : quote.hasRefundAddress ? (
          <>
            <Saved
              value={address ? maskWalletAddress(address) : t("saved")}
              href={`/${locale}/profile`}
              note={t("changeWaits")}
              isLocked={isLocked}
            />
            {quote.refundCooldownEndsAt !== null && (
              <p className="text-sm text-warning-text" data-testid="refund-cooldown">
                {t.rich("cooldown", {
                  time: () => <TimeLeft until={quote.refundCooldownEndsAt} />,
                })}
              </p>
            )}
          </>
        ) : network === null ? (
          <p className="text-sm text-warning-text">{t("unknownNetwork")}</p>
        ) : !profile ? (
          <Skeleton className="h-10 w-full" />
        ) : (
          <RefundForm
            key={network}
            listingId={listingId}
            network={network}
            waitHours={quote.newAddressCooldownHours}
            needsApproval={
              quote.newAddressCooldownHours !== null ||
              walletChangeNeedsReAuth(profile.wallets, "REFUND")
            }
            token={approval?.network === network ? approval.token : null}
            onApprovalUsed={onApprovalUsed}
            onSaved={onSaved}
          />
        )}
        {refundError && <FieldError>{refundError}</FieldError>}
      </Row>
    </fieldset>
  );
}

function TradeUrlForm({
  steamId,
  error,
  onSaved,
}: {
  steamId: string | undefined;
  error: string | null;
  onSaved: () => Promise<unknown>;
}) {
  const t = useTranslations("marketCheckout.delivery");
  const id = useId();
  const [value, setValue] = useState("");
  const [saving, setSaving] = useState(false);
  const [problem, setProblem] = useState<string | null>(null);
  const shown = problem ?? error;

  async function save(event: FormEvent) {
    event.preventDefault();
    if (saving) return;
    const wrong = checkTradeUrl(value, steamId);
    if (wrong) return setProblem(t(`tradeUrlProblem.${wrong}`));
    setSaving(true);
    setProblem(null);
    try {
      await updateSteamTradeUrl(value.trim());
      await onSaved();
    } catch (failure) {
      const isLost = isAnswerLost(failure);
      if (isLost) await onSaved();
      setProblem(
        t(
          isLost
            ? "saveUnknown"
            : (failure as ApiError).code === "INVALID_TRADE_URL"
              ? "tradeUrlProblem.FORMAT"
              : "saveFailed",
        ),
      );
    } finally {
      setSaving(false);
    }
  }

  return (
    <form onSubmit={(event) => void save(event)} noValidate className="space-y-2">
      <label htmlFor={id} className="block text-sm text-fg-muted">
        {t("tradeUrlLabel")}
      </label>
      <input
        id={id}
        type="url"
        value={value}
        onChange={(event) => setValue(event.target.value)}
        autoComplete="off"
        spellCheck={false}
        disabled={saving}
        placeholder="https://steamcommunity.com/tradeoffer/new/?partner=…"
        aria-invalid={shown ? true : undefined}
        aria-describedby={shown ? `${id}-hint ${id}-error` : `${id}-hint`}
        className={cn(
          "h-11 w-full min-w-0 rounded-[var(--radius-control)] border bg-surface px-3 text-sm text-fg",
          shown ? "border-danger" : "border-line-strong",
        )}
      />
      {shown && <FieldError id={`${id}-error`}>{shown}</FieldError>}
      <p id={`${id}-hint`} className="text-xs text-fg-muted">
        {t("savedToProfile")}{" "}
        <a
          href={STEAM_TRADE_SETTINGS}
          target="_blank"
          rel="noopener noreferrer"
          className="font-medium text-accent-text underline"
        >
          {t("whereIsTradeUrl")}
        </a>
      </p>
      <Button
        type="submit"
        variant="secondary"
        disabled={saving}
        aria-busy={saving || undefined}
        className="max-lg:h-11"
        data-track="TRADE_URL_SAVE"
      >
        {t(saving ? "saving" : "save")}
      </Button>
    </form>
  );
}

function RefundForm({
  listingId,
  network,
  waitHours,
  needsApproval,
  token,
  onApprovalUsed,
  onSaved,
}: {
  listingId: string;
  network: NonNullable<ReturnType<typeof parseNetwork>>;
  waitHours: number | null;
  needsApproval: boolean;
  token: string | null;
  onApprovalUsed: () => void;
  onSaved: () => Promise<unknown>;
}) {
  const t = useTranslations("marketCheckout.delivery");
  const locale = useLocale();
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<string | null>(null);

  async function askSteam() {
    setBusy(true);
    setProblem(null);
    try {
      const back = `/${locale}${MARKET_PATHS.checkout(listingId)}?walletNetwork=${network}`;
      const { steamAuthUrl } = await initiateSteamReVerify("wallet_change", back);
      window.location.href = steamAuthUrl;
    } catch {
      setBusy(false);
      setProblem(t("saveFailed"));
    }
  }

  async function save(address: string, { confirmLowercase }: WalletAddressConfirmation) {
    if (busy) return;
    setBusy(true);
    setProblem(null);
    try {
      await updateRefundWallet(
        { walletAddress: address, network, ...(confirmLowercase ? { confirmLowercase } : {}) },
        needsApproval ? token : null,
      );
      await onSaved();
      onApprovalUsed();
    } catch (failure) {
      const code = failure instanceof ApiError ? failure.code : "";
      if (code === "RE_AUTH_REQUIRED" || code === "RE_AUTH_TOKEN_INVALID") onApprovalUsed();
      const isLost = isAnswerLost(failure);
      // Kaydedildiyse yeniden okuma adresi getirir ve bu alan kapanır.
      if (isLost) await onSaved();
      setProblem(
        t(
          isLost
            ? "saveUnknown"
            : code === "INVALID_WALLET_ADDRESS"
              ? "addressInvalid"
              : code === "SANCTIONS_MATCH"
                ? "addressRefused"
                : code.startsWith("RE_AUTH")
                  ? "approvalOver"
                  : "saveFailed",
        ),
      );
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="space-y-3">
      {waitHours !== null && (
        <p className="text-sm text-warning-text" data-testid="new-address-wait">
          {t("newAddressWait", { hours: waitHours })}
        </p>
      )}
      {needsApproval && token === null ? (
        <>
          <p className="text-sm text-fg-muted">{t("approvalNeeded")}</p>
          <Button
            variant="secondary"
            onClick={() => void askSteam()}
            disabled={busy}
            className="h-auto min-h-11 whitespace-normal py-2"
            data-track="WALLET_CHANGE_START"
          >
            {t(busy ? "goingToSteam" : "approveOnSteam")}
          </Button>
        </>
      ) : (
        <>
          <WalletAddressInput
            network={network}
            onConfirm={(address, confirmation) => void save(address, confirmation)}
          />
          <p className="text-xs text-fg-muted">{t(busy ? "saving" : "savedToProfile")}</p>
        </>
      )}
      {problem && <FieldError>{problem}</FieldError>}
    </div>
  );
}
