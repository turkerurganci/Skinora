"use client";

import { use, useEffect } from "react";
import { useRouter } from "next/navigation";
import { useLocale, useTranslations } from "next-intl";
import { MailOpen } from "lucide-react";
import { PrerequisiteCard } from "@/components/landing";
import { ApiError } from "@/lib/api/client";
import { useAuthStore } from "@/lib/stores/auth-store";
import { useTransactionByInvite } from "@/lib/hooks/useTransactionByInvite";
import { useMyProfile } from "@/lib/hooks/useMyProfile";
import { ErrorState, ItemCard, Skeleton } from "@/components/common";
import {
  DetailHeader,
  PartiesPanel,
  StateActionPanel,
  TransactionInfoPanel,
} from "@/components/transactions/detail";
import { TransactionStatus } from "@/types/enums";

interface InviteConsumePageProps {
  params: Promise<{ token: string }>;
}

/**
 * S07 public-invite consume surface (04 §7.3 public variant, 07 §7.5a) —
 * F-INVITE-01. Resolves the OPEN_LINK opaque token (the seller-shared
 * `/invite/:token` link, enumeration-safe) to the CREATED acceptance surface:
 *
 *   • Unauthenticated → trimmed public info + "Giriş Yap ve Kabul Et" CTA that
 *     returns to this same `/invite/:token` after Steam auth.
 *   • Authenticated prospective buyer → full acceptance surface (AcceptForm);
 *     accept stays id-based, the backend enforces the 02 §6.2 first-comer guard.
 *   • Seller opening their own link → seller "waiting" view.
 *
 * Once a party reaches a non-CREATED state (accepted / progressed) we hand off
 * to the canonical `/transactions/:id` detail page; a spent invite for a
 * non-party shows an "unavailable" notice. The route lives under `(main)`
 * (MainShell is unauth-safe — header only, no auth gate).
 */
export default function InviteConsumePage({ params }: InviteConsumePageProps) {
  const { token } = use(params);
  const t = useTranslations("invitePage");
  const locale = useLocale();
  const router = useRouter();

  const isAuthenticated = useAuthStore((s) => s.isAuthenticated);
  const isSuspended = useAuthStore((s) => s.isSuspended);

  const invite = useTransactionByInvite(token);
  const profile = useMyProfile(isAuthenticated);

  const data = invite.data;
  const isParty = data?.userRole != null;
  const isCreated = data?.status === TransactionStatus.CREATED;

  // A party (seller, or the buyer who already accepted) on a non-CREATED
  // invite belongs on the canonical detail page with the full surface.
  useEffect(() => {
    if (data && isParty && !isCreated) {
      router.replace(`/${locale}/transactions/${data.id}`);
    }
  }, [data, isParty, isCreated, locale, router]);

  if (invite.isLoading) {
    return (
      <div className="mx-auto w-full max-w-5xl space-y-4 px-4 py-6">
        <Skeleton className="h-10 w-2/3" />
        <Skeleton className="h-12 w-full" />
        <Skeleton className="h-64 w-full" />
        <Skeleton className="h-32 w-full" />
      </div>
    );
  }

  if (invite.error instanceof ApiError && invite.error.status === 404) {
    return (
      <ErrorState
        className="my-12"
        kind="notFound"
        title={t("errors.notFound.title")}
        message={t("errors.notFound.message")}
      />
    );
  }

  // T172i S3-2 — 500 / çevrimdışı / 401 / 429 ayrı metin: tür hatadan çıkar.
  if (invite.isError || !data) {
    return (
      <ErrorState
        className="my-12"
        error={invite.error ?? undefined}
        onRetry={() => invite.refetch()}
      />
    );
  }

  // Spent / progressed invite reached by a non-party visitor — 03 §3.2 step 3
  // "başka bir kullanıcı tarafından kabul edildi".
  if (!isParty && !isCreated) {
    return (
      <ErrorState
        className="my-12"
        title={t("unavailable.title")}
        message={t("unavailable.message")}
      />
    );
  }

  // Party on a non-CREATED invite — the redirect effect is in flight.
  if (isParty && !isCreated) {
    return (
      <div className="mx-auto w-full max-w-5xl px-4 py-6">
        <Skeleton className="h-32 w-full" />
      </div>
    );
  }

  return (
    <div className="mx-auto w-full max-w-5xl space-y-5 px-4 py-8 sm:py-10">
      <div
        className="surface-card relative flex items-start gap-4 overflow-hidden border-accent/30 p-5 sm:p-6"
        role="note"
        aria-label={t("title")}
      >
        <div
          aria-hidden="true"
          className="pointer-events-none absolute inset-0 bg-gradient-to-r from-accent/10 to-transparent"
        />
        <span
          aria-hidden="true"
          className="relative flex h-11 w-11 flex-none items-center justify-center rounded-xl bg-accent-soft text-accent-text"
        >
          <MailOpen className="h-5 w-5" />
        </span>
        <div className="relative">
          <p className="text-lg font-semibold text-fg">{t("title")}</p>
          <p className="mt-1 text-sm text-fg-muted">
            {isAuthenticated ? t("subtitleSignedIn") : t("subtitle")}
          </p>
        </div>
      </div>

      {/* T172i S4-5 — başlık eşya adı; kimlik yalnız alttaki satırda, bir kez. */}
      <DetailHeader id={data.id} status={data.status} itemName={data.item.name} />

      <div className="grid grid-cols-1 gap-4 md:grid-cols-[2fr_1fr]">
        <ItemCard
          item={{
            steamItemId: data.item.assetId ?? "",
            name: data.item.name,
            type: data.item.type,
            wear: data.item.wear,
            imageUrl: data.item.imageUrl,
            tradeable: true,
          }}
          variant="detailed"
        />
        <TransactionInfoPanel detail={data} />
      </div>

      <PartiesPanel seller={data.seller} buyer={data.buyer} />

      {/* K3 — USDT'nin önceden hazır olması gerektiği kabulden ÖNCE söylenir.
          Girişli kullanıcıda kabul formu aynı uyarıyı (masak.buyer.short) alanların
          hemen altında veriyor; iki kez söylememek için kart yalnız anonime. */}
      {!isAuthenticated && <PrerequisiteCard headingId="invite-prereq-title" as="h2" />}

      <StateActionPanel
        detail={data}
        profileWallets={profile.data?.wallets ?? []}
        defaultSteamTradeUrl={profile.data?.steamTradeUrl ?? null}
        viewerSteamId={profile.data?.steamId ?? null}
        isAuthenticated={isAuthenticated}
        isSuspended={isSuspended}
        onRefetch={() => router.replace(`/${locale}/transactions/${data.id}`)}
        loginReturnTo={`/invite/${token}`}
      />
    </div>
  );
}
