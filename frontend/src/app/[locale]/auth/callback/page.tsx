"use client";

import { useEffect, useMemo, useState } from "react";
import { useRouter, useSearchParams } from "next/navigation";
import Link from "next/link";
import { useLocale, useTranslations } from "next-intl";
import { InfoScreen, TosModal } from "@/components/auth";
import { TriangleAlert } from "lucide-react";
import { AccountManagementSection } from "@/components/settings/AccountManagementSection";
import { ApiError, refreshAccessToken } from "@/lib/api/client";
import { acceptTos } from "@/lib/api/auth";
import { sanitizeReturnUrl } from "@/lib/auth/returnUrl";
import { useAuthStore } from "@/lib/stores/auth-store";
import { trackError } from "@/lib/telemetry/tracker";

type CallbackStatus = "loading" | "success" | "new_user" | "error";
type CallbackErrorCode =
  | "auth_failed"
  | "steam_unavailable"
  | "temporarily_locked"
  | "account_banned"
  | "unknown";

const ERROR_CODES: CallbackErrorCode[] = [
  "auth_failed",
  "steam_unavailable",
  "temporarily_locked",
  "account_banned",
];

function asErrorCode(raw: string | null): CallbackErrorCode {
  if (raw && (ERROR_CODES as string[]).includes(raw)) {
    return raw as CallbackErrorCode;
  }
  return "unknown";
}

/**
 * F4c — kalıcı, politika gereği retlerin kendi ekranı var; giriş akışından
 * oraya yönlendiren kod yoktu.
 *
 * Backend bu uçtan beş kod gönderiyor (`AuthController.cs:118-127`) ve
 * `ERROR_CODES` bunlardan yalnız ikisini tanıyordu; kalan üçü `unknown`'a
 * düşüp *"Giriş sırasında bir hata oluştu, lütfen tekrar deneyin"* kartını
 * ve altında hiçbir zaman işe yaramayacak bir **Tekrar Dene** düğmesini
 * çiziyordu. Üçü de geçici değil: 30 günden yeni hesap, engelli ülke,
 * yaptırım eşleşmesi. Üçünün de hazır InfoScreen sayfası vardı
 * (`/auth/age-gate`, `/auth/geo-block`, `/auth/sanctions`) ve hiçbirine
 * giriş akışından gelinmiyordu.
 *
 * Gerçek bir girişte ölçüldü: 0 günlük Steam hesabı → backend
 * `Age gate blocked login: 0d below threshold 30d` → `?error=age_blocked`
 * → jenerik hata kartı.
 */
const POLICY_BLOCK_ROUTES: Record<string, string> = {
  age_blocked: "/auth/age-gate",
  geo_blocked: "/auth/geo-block",
  sanctions_match: "/auth/sanctions",
};

const DEFAULT_TOS_VERSION = process.env.NEXT_PUBLIC_TOS_VERSION ?? "1.0";

export default function SteamCallbackPage() {
  const router = useRouter();
  const searchParams = useSearchParams();
  const locale = useLocale();
  const t = useTranslations("auth.callback");
  const tCommon = useTranslations("common");
  const tTos = useTranslations("auth.tos");
  const setAccessToken = useAuthStore((s) => s.setAccessToken);
  const accessToken = useAuthStore((s) => s.accessToken);

  const rawStatus = searchParams.get("status");
  const rawError = searchParams.get("error");
  const retryAfterRaw = searchParams.get("retryAfter");
  // F4b — dönen değer ZATEN locale önekli; localePath ile tekrar öneklenmemeli.
  // Öyleydi ve Türkçe giriş /tr/tr/dashboard'a (404) düşüyordu.
  const returnUrl = sanitizeReturnUrl(searchParams.get("returnUrl"), locale);

  const localePath = (path: string) => `/${locale}${path.startsWith("/") ? path : `/${path}`}`;

  const status: CallbackStatus = useMemo(() => {
    if (rawError) return "error";
    if (rawStatus === "new_user") return "new_user";
    if (rawStatus === "success") return "success";
    // T172i (tur Düşük 1): parametresiz açılışta sonsuz dönme yerine hata ekranı.
    if (!rawStatus) return "error";
    return "loading";
  }, [rawStatus, rawError]);

  const [tokenReady, setTokenReady] = useState(false);
  const [refreshFailed, setRefreshFailed] = useState(false);
  const [tosSubmitting, setTosSubmitting] = useState(false);
  const [tosError, setTosError] = useState<string | null>(null);

  // T172s — the refused sign-in arrives as a query parameter, not as an API error.
  // Anyone can type into the address bar, so only the known codes are recorded.
  useEffect(() => {
    if (!rawError) return;
    const isKnown =
      Object.hasOwn(POLICY_BLOCK_ROUTES, rawError) || asErrorCode(rawError) !== "unknown";
    trackError(isKnown ? rawError.toUpperCase() : "UNKNOWN");
  }, [rawError]);

  // success / new_user → exchange the HttpOnly refresh cookie (set by the
  // backend on the Steam callback) for an access token and store it (WP11,
  // 07 §4.3). Without this the token was never written and isAuthenticated
  // stayed false forever.
  useEffect(() => {
    if (status !== "success" && status !== "new_user") return;
    let cancelled = false;
    void (async () => {
      const token = await refreshAccessToken();
      if (cancelled) return;
      if (!token) {
        setRefreshFailed(true);
        return;
      }
      setAccessToken(token);
      setTokenReady(true);
    })();
    return () => {
      cancelled = true;
    };
  }, [status, setAccessToken]);

  // F4c — politika reddi kendi ekranına gider. Jenerik hata kartı bu üç kod
  // için hiç çizilmez: `policyBlockRoute` render dalını da kapatıyor.
  const policyBlockRoute = rawError ? (POLICY_BLOCK_ROUTES[rawError] ?? null) : null;

  // AgeGateMessageDescribesWrongRule — /auth/age-gate'e iki alakasiz sebepten
  // gelinir: Steam HESABININ 30 gunden genc olmasi, ve kullanicinin 18+ kutusunu
  // reddetmesi. Sayfa ikisini ancak bu iki sayi kendisine ulasirsa ayirt edebilir;
  // ulasmadigi surece herkese "en az 18 yasinda olmalisiniz" diyordu.
  const accountAgeDays = searchParams.get("accountAgeDays");
  const requiredDays = searchParams.get("requiredDays");
  const policyBlockQuery =
    accountAgeDays && requiredDays
      ? `?accountAgeDays=${encodeURIComponent(accountAgeDays)}&requiredDays=${encodeURIComponent(requiredDays)}`
      : "";

  useEffect(() => {
    if (!policyBlockRoute) return;
    router.replace(`/${locale}${policyBlockRoute}${policyBlockQuery}`);
  }, [policyBlockRoute, policyBlockQuery, router, locale]);

  // success → once the token is stored, redirect into the app's return URL.
  useEffect(() => {
    if (status !== "success" || !tokenReady) return;
    router.replace(returnUrl);
  }, [status, tokenReady, returnUrl, router]);

  const handleAcceptTos = async (tosVersion: string) => {
    setTosSubmitting(true);
    setTosError(null);
    try {
      await acceptTos(tosVersion);
      router.replace(returnUrl);
    } catch (err) {
      // Already accepted this version (e.g. double-submit) → treat as done.
      if (err instanceof ApiError && err.code === "TOS_ALREADY_ACCEPTED") {
        router.replace(returnUrl);
        return;
      }
      setTosError(tTos("acceptError"));
      setTosSubmitting(false);
    }
  };

  // Loading spinner while completing sign-in OR exchanging the refresh cookie.
  const exchangingToken =
    (status === "success" || status === "new_user") && !tokenReady && !refreshFailed;

  if (policyBlockRoute || status === "loading" || (status === "success" && exchangingToken)) {
    return (
      <div
        role="status"
        aria-live="polite"
        className="mx-auto flex w-full max-w-md flex-col items-center gap-4 rounded-xl bg-surface p-8 text-center shadow-sm ring-1 ring-gray-100"
      >
        <div
          aria-hidden="true"
          className="h-10 w-10 animate-spin rounded-full border-4 border-accent/30 border-t-blue-600"
        />
        <p className="text-sm text-fg-muted">{t("loading")}</p>
      </div>
    );
  }

  if (status === "success" && tokenReady) {
    return (
      <div
        role="status"
        aria-live="polite"
        className="mx-auto flex w-full max-w-md flex-col items-center gap-4 rounded-xl bg-surface p-8 text-center shadow-sm ring-1 ring-green-100"
      >
        <div
          aria-hidden="true"
          className="h-10 w-10 animate-spin rounded-full border-4 border-success/30 border-t-green-600"
        />
        <p className="text-sm text-fg-muted">{t("redirecting")}</p>
      </div>
    );
  }

  if (status === "new_user" && !refreshFailed) {
    return (
      <>
        <div
          aria-hidden="true"
          className="mx-auto flex w-full max-w-md flex-col items-center gap-4 rounded-xl bg-surface p-8 text-center shadow-sm ring-1 ring-blue-100"
        >
          <div className="h-10 w-10 animate-pulse rounded-full bg-accent-soft" />
          <p className="text-sm text-fg-subtle">{t("preparing")}</p>
        </div>
        {/* T168 B5 — closed with the session: declining → close/delete →
            signOut must take the modal down even if this page is still mounted. */}
        {tokenReady && accessToken && (
          <TosModal
            open
            tosVersion={DEFAULT_TOS_VERSION}
            tosHref={localePath("/terms")}
            submitting={tosSubmitting}
            errorMessage={tosError}
            onAccept={({ tosVersion }) => void handleAcceptTos(tosVersion)}
            onAgeRejected={() => router.replace(localePath("/auth/age-gate"))}
            declineSlot={<AccountManagementSection />}
          />
        )}
      </>
    );
  }

  // status === "error" OR the refresh-cookie exchange failed.
  const code = asErrorCode(refreshFailed ? "auth_failed" : rawError);
  const errorTitle = t(`error.${code}.title`);
  const retryAfterMinutes = (() => {
    if (code !== "temporarily_locked") return null;
    const sec = Number(retryAfterRaw);
    if (!Number.isFinite(sec) || sec <= 0) return null;
    return Math.ceil(sec / 60);
  })();

  const errorBody =
    code === "temporarily_locked" && retryAfterMinutes !== null
      ? t("error.temporarily_locked.bodyWithMinutes", { minutes: retryAfterMinutes })
      : t(`error.${code}.body`);

  return (
    <InfoScreen
      tone="danger"
      icon={<TriangleAlert />}
      title={errorTitle}
      description={errorBody}
      actions={
        <>
          <Link
            href={localePath("/auth/login")}
            className="inline-flex flex-1 items-center justify-center rounded-[var(--radius-control)] bg-accent px-4 h-10 text-sm font-medium text-accent-fg transition-colors hover:bg-accent-hover disabled:cursor-not-allowed disabled:opacity-45"
          >
            {tCommon("retry")}
          </Link>
          <Link
            href={localePath("/")}
            className="inline-flex flex-1 items-center justify-center rounded-[var(--radius-control)] border border-line bg-surface-2 px-4 h-10 text-sm font-medium text-fg transition-colors hover:border-line-strong hover:bg-raised disabled:cursor-not-allowed disabled:opacity-45"
          >
            {t("backToHome")}
          </Link>
        </>
      }
    />
  );
}
