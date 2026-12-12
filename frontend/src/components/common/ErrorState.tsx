"use client";

import { useEffect, useState, type ReactNode } from "react";
import Link from "next/link";
import { usePathname } from "next/navigation";
import { useLocale, useTranslations } from "next-intl";
import {
  CircleAlert,
  Clock,
  FileQuestion,
  LockKeyhole,
  ServerCrash,
  ShieldX,
  WifiOff,
} from "lucide-react";
import { ApiError } from "@/lib/api/client";
import { useAuthStore } from "@/lib/stores/auth-store";
import { buttonClasses } from "@/components/ui/Button";
import { cn } from "@/lib/utils/cn";

/**
 * T172i kriter 2 — hata hâli. Her zaman bir dönüş yolu var (panel ya da ana
 * sayfa + destek); 500 / çevrimdışı / 401 / 429 / bulunamadı / erişim yok ayrı
 * metin (tur Orta 4 ve 5). 429'da `Retry-After` kadar sayıp kendiliğinden
 * yeniden dener.
 */
export type ErrorKind =
  | "generic"
  | "server"
  | "offline"
  | "unauthorized"
  | "rateLimited"
  | "notFound"
  | "forbidden";

export function errorKindOf(error: unknown): ErrorKind {
  if (error instanceof ApiError) {
    if (error.status === 401) return "unauthorized";
    if (error.status === 403) return "forbidden";
    if (error.status === 404) return "notFound";
    if (error.status === 429) return "rateLimited";
    if (error.status >= 500) return "server";
    return "generic";
  }
  if (error instanceof TypeError) return "offline";
  if (typeof navigator !== "undefined" && navigator.onLine === false) return "offline";
  return "server";
}

const ICON: Record<ErrorKind, ReactNode> = {
  generic: <CircleAlert className="h-6 w-6" />,
  server: <ServerCrash className="h-6 w-6" />,
  offline: <WifiOff className="h-6 w-6" />,
  unauthorized: <LockKeyhole className="h-6 w-6" />,
  rateLimited: <Clock className="h-6 w-6" />,
  notFound: <FileQuestion className="h-6 w-6" />,
  forbidden: <ShieldX className="h-6 w-6" />,
};

export interface ErrorStateProps {
  title?: string;
  message?: string;
  /** Başlık/mesaj verilmezse türe göre metin seçilir. */
  kind?: ErrorKind;
  /** Hata nesnesi verilirse tür ve 429 bekleme süresi buradan çıkarılır. */
  error?: unknown;
  onRetry?: () => void;
  /** Panel/ana sayfa ve destek bağlantılarını gizler (sayfa zaten bir çıkış veriyorsa). */
  hideNavigation?: boolean;
  className?: string;
}

export function ErrorState({
  title,
  message,
  kind,
  error,
  onRetry,
  hideNavigation = false,
  className,
}: ErrorStateProps) {
  const t = useTranslations("errorState");
  const tCommon = useTranslations("common");
  const locale = useLocale();
  const pathname = usePathname();
  const isAuthenticated = useAuthStore((s) => s.isAuthenticated);
  const resolved: ErrorKind = kind ?? (error !== undefined ? errorKindOf(error) : "generic");
  const retryAfter =
    error instanceof ApiError && error.status === 429 ? (error.retryAfterSeconds ?? 10) : null;
  const [remaining, setRemaining] = useState<number | null>(retryAfter);

  useEffect(() => {
    if (remaining === null || !onRetry) return;
    if (remaining <= 0) {
      onRetry();
      return;
    }
    const id = window.setTimeout(() => setRemaining((r) => (r === null ? r : r - 1)), 1000);
    return () => window.clearTimeout(id);
  }, [remaining, onRetry]);

  const tone =
    resolved === "rateLimited" || resolved === "offline"
      ? "text-warning-text bg-warning-soft"
      : resolved === "notFound" || resolved === "unauthorized"
        ? "text-accent-text bg-accent-soft"
        : "text-danger-text bg-danger-soft";

  // usePathname SSR ve istemcide aynı değeri verir (window okumak hidrasyon uyuşmazlığı yapıyordu).
  const loginHref = `/${locale}/auth/login?returnUrl=${encodeURIComponent(pathname ?? `/${locale}`)}`;

  return (
    <div
      className={cn(
        "surface-card mx-auto flex w-full max-w-lg flex-col items-center px-6 py-10 text-center",
        className,
      )}
      role="alert"
      data-error-kind={resolved}
    >
      <span
        className={cn("inline-flex h-12 w-12 items-center justify-center rounded-full", tone)}
        aria-hidden="true"
      >
        {ICON[resolved]}
      </span>
      <h3 className="mt-4 text-base font-semibold text-fg">{title ?? t(`${resolved}.title`)}</h3>
      <p className="mt-1.5 max-w-md text-sm leading-relaxed text-fg-muted">
        {message ?? t(`${resolved}.message`)}
      </p>
      {remaining !== null && onRetry && remaining > 0 && (
        <p className="num mt-2 text-sm text-warning-text" aria-live="polite">
          {t("retryIn", { seconds: remaining })}
        </p>
      )}
      <div className="mt-6 flex flex-wrap items-center justify-center gap-2">
        {resolved === "unauthorized" ? (
          <a href={loginHref} className={buttonClasses({ variant: "primary" })}>
            {t("actions.signIn")}
          </a>
        ) : (
          onRetry && (
            <button
              type="button"
              onClick={onRetry}
              className={buttonClasses({ variant: "primary" })}
            >
              {tCommon("retry")}
            </button>
          )
        )}
        {!hideNavigation && (
          <>
            <Link
              href={isAuthenticated ? `/${locale}/dashboard` : `/${locale}`}
              className={buttonClasses({ variant: "secondary" })}
            >
              {isAuthenticated ? t("actions.dashboard") : t("actions.home")}
            </Link>
            <Link href={`/${locale}/support`} className={buttonClasses({ variant: "ghost" })}>
              {t("actions.support")}
            </Link>
          </>
        )}
      </div>
    </div>
  );
}
