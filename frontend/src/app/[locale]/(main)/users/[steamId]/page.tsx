"use client";

import { use } from "react";
import Link from "next/link";
import { useLocale, useTranslations } from "next-intl";
import { ShieldCheck } from "lucide-react";
import { ApiError } from "@/lib/api/client";
import { usePublicUserProfile } from "@/lib/hooks/usePublicUserProfile";
import { ErrorState, Skeleton } from "@/components/common";
import { ProfileHeader, ReputationCard } from "@/components/profile";

interface PublicProfilePageProps {
  params: Promise<{ steamId: string }>;
}

/**
 * S09 — Profil (Başkası — Public) (04 §7.5). Herkese açık (giriş zorunlu
 * değil). Backend `GetPublic` AllowAnonymous + `public` rate-limit bucket
 * ile servis eder.
 *
 * Gösterilmeyenler (04 §7.5):
 *   - Cüzdan adresi
 *   - İptal oranı detayı
 *   - Steam ID (tam)
 *   - Ayarlar veya düzenleme butonları
 *
 * Bu kısıtlar backend DTO seviyesinde uygulanır (`PublicUserProfileDto`
 * — T33). UI ek bir filtreleme yapmaz, sadece S09 variant'ını seçer.
 *
 * 404 USER_NOT_FOUND → ErrorState; diğer hatalar generic.
 */
export default function PublicProfilePage({ params }: PublicProfilePageProps) {
  const { steamId } = use(params);
  const t = useTranslations("publicProfile");
  const profile = usePublicUserProfile(steamId);

  if (profile.isLoading) {
    return (
      <div className="mx-auto w-full max-w-3xl space-y-5 px-4 py-8 sm:py-10">
        <Skeleton className="h-32 w-full" />
        <Skeleton className="h-24 w-full" />
      </div>
    );
  }

  if (profile.error instanceof ApiError && profile.error.status === 404) {
    return (
      <div className="px-4 py-12">
        <ErrorState
          kind="notFound"
          title={t("errors.notFound.title")}
          message={t("errors.notFound.message")}
        />
      </div>
    );
  }

  if (profile.isError || !profile.data) {
    return (
      <ErrorState
        className="my-12"
        error={profile.error ?? undefined}
        onRetry={() => profile.refetch()}
      />
    );
  }

  const data = profile.data;

  return (
    <div className="mx-auto w-full max-w-3xl space-y-5 px-4 py-8 sm:py-10">
      <ProfileHeader
        displayName={data.displayName}
        avatarUrl={data.avatarUrl}
        steamId={null}
        accountAge={data.accountAge}
        variant="public"
        isNewUser={data.completedTransactionCount === 0}
      />

      <ReputationCard
        variant="public"
        reputationScore={data.reputationScore}
        completedTransactionCount={data.completedTransactionCount}
        successfulTransactionRate={data.successfulTransactionRate}
      />

      <PaymentProtectionNote />
    </div>
  );
}

/**
 * T172i doğrulama S4-6 — bir profili açan kişi genelde "bu kişiyle işlem
 * yapmalı mıyım?" diye bakar. Yeni kullanıcıda puan boştur; kart, ödemenin
 * kişiye değil emanete gittiğini söyleyerek sayfanın asıl sorusunu cevaplar.
 */
function PaymentProtectionNote() {
  const t = useTranslations("publicProfile.protection");
  const locale = useLocale();
  return (
    <section
      className="surface-card flex items-start gap-4 p-5 sm:p-6"
      aria-labelledby="public-profile-protection"
    >
      <span
        aria-hidden="true"
        className="flex h-10 w-10 flex-none items-center justify-center rounded-xl bg-accent-soft text-accent-text"
      >
        <ShieldCheck className="h-5 w-5" />
      </span>
      <div className="min-w-0 space-y-1.5">
        <h2 id="public-profile-protection" className="text-base font-semibold text-fg">
          {t("title")}
        </h2>
        <p className="text-sm leading-relaxed text-fg-muted">{t("body")}</p>
        <Link
          href={`/${locale}#how-it-works`}
          className="inline-block text-sm font-medium text-accent-text hover:underline"
        >
          {t("link")}
        </Link>
      </div>
    </section>
  );
}
