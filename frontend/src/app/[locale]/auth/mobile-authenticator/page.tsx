"use client";

import { useState } from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { useLocale, useTranslations } from "next-intl";
import { useQuery } from "@tanstack/react-query";
import { getMe } from "@/lib/api/auth";
import { useAuthStore } from "@/lib/stores/auth-store";
import { SteamTradeUrlSection } from "@/components/settings";
import { Smartphone } from "lucide-react";

export default function MobileAuthenticatorPage() {
  const t = useTranslations("auth.mobileAuthenticator");
  const locale = useLocale();
  const router = useRouter();
  const accessToken = useAuthStore((s) => s.accessToken);
  const [rechecked, setRechecked] = useState(false);

  const localePath = (path: string) => `/${locale}${path.startsWith("/") ? path : `/${path}`}`;

  // MA verification itself runs at trade-URL save (U17 → A7, 03 §2.1 / 07 §4.8),
  // not at login — so "recheck" just re-reads the latest verified state from
  // /auth/me (WP11 decision). Shared ["auth","me"] query (no extra request).
  //
  // F1 — bu sayfaya `SteamTradeUrlSection` eklendi ve sebebi tam olarak bu
  // yorumdur: doğrulamayı yapan U17 idi ve onu çağıran hiçbir UI yoktu, yani
  // "yeniden kontrol et" kimsenin yazmadığı bir bayrağı okuyordu. Kullanıcı
  // engellendiğinde buraya yönlendirildiği için çözümün de burada olması
  // gerekiyor (`UITour-NoUiPathToVerifyMobileAuthenticator`).
  const { data, refetch, isFetching } = useQuery({
    queryKey: ["auth", "me"],
    queryFn: getMe,
    enabled: !!accessToken,
    staleTime: 60_000,
  });

  const active = data?.mobileAuthenticatorActive ?? false;
  const stillInactive = rechecked && !active;

  const handleRecheck = async () => {
    setRechecked(false);
    const result = await refetch();
    if (result.data?.mobileAuthenticatorActive) {
      // Active now → forward to the app (S03 → continue, 04 §6.3).
      router.replace(localePath("/dashboard"));
    } else {
      setRechecked(true);
    }
  };

  return (
    <section
      role="region"
      aria-labelledby="ma-title"
      className="mx-auto w-full max-w-xl surface-card p-6 shadow-raised"
    >
      <div
        aria-hidden="true"
        className="mb-4 inline-flex h-12 w-12 items-center justify-center rounded-full bg-warning-soft text-2xl text-warning-text"
      >
        <Smartphone className="h-6 w-6" />
      </div>
      <h1 id="ma-title" className="text-xl font-semibold text-fg">
        {t("title")}
      </h1>
      <p className="mt-2 text-sm text-fg-muted">{t("description")}</p>

      <div className="mt-5 rounded-[var(--radius-control)] bg-surface-2 p-4">
        <p className="text-xs font-semibold uppercase tracking-wide text-fg-subtle">
          {t("stepsTitle")}
        </p>
        <ol className="mt-3 list-decimal space-y-2 pl-5 text-sm text-fg">
          <li>{t("step1")}</li>
          <li>{t("step2")}</li>
          <li>{t("step3")}</li>
          <li>{t("step4")}</li>
        </ol>
        <a
          href="https://store.steampowered.com/mobile"
          target="_blank"
          rel="noopener noreferrer"
          className="mt-3 inline-flex items-center gap-1 text-sm font-medium text-accent-text hover:underline"
        >
          {t("steamMobileLink")}
          <span aria-hidden="true">↗</span>
        </a>
      </div>

      <SteamTradeUrlSection className="mt-5" />

      <div className="mt-6 flex flex-col gap-2 sm:flex-row">
        <button
          type="button"
          onClick={() => void handleRecheck()}
          disabled={isFetching}
          aria-busy={isFetching || undefined}
          data-track="AUTHENTICATOR_RECHECK"
          data-testid="ma-recheck"
          className="inline-flex flex-1 items-center justify-center rounded-[var(--radius-control)] bg-accent px-4 h-10 text-sm font-medium text-accent-fg transition-colors hover:bg-accent-hover disabled:cursor-not-allowed disabled:opacity-45"
        >
          {isFetching ? t("rechecking") : t("recheck")}
        </button>
        <button
          type="button"
          onClick={() => router.replace(localePath("/dashboard"))}
          className="inline-flex flex-1 items-center justify-center rounded-[var(--radius-control)] border border-line bg-surface-2 px-4 h-10 text-sm font-medium text-fg transition-colors hover:border-line-strong hover:bg-raised disabled:cursor-not-allowed disabled:opacity-45"
        >
          {t("goToDashboard")}
        </button>
      </div>

      {stillInactive && (
        <p className="mt-4 text-sm text-warning-text" role="status" aria-live="polite">
          {t("stillInactive")}
        </p>
      )}

      <p className="mt-4 text-xs text-fg-subtle">{t("dashboardNote")}</p>

      <div className="mt-6 border-t border-line pt-4 text-center">
        <Link
          href={localePath("/")}
          className="text-xs text-fg-subtle hover:text-fg hover:underline"
        >
          {t("backToHome")}
        </Link>
      </div>
    </section>
  );
}
