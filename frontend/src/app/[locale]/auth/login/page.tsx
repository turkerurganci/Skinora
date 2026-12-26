"use client";

import { useEffect, useMemo, useState } from "react";
import Link from "next/link";
import { useSearchParams } from "next/navigation";
import { useLocale, useTranslations } from "next-intl";
import { Clock3, KeyRound, LogIn, UserCheck } from "lucide-react";
import { sanitizeReturnUrl } from "@/lib/auth/returnUrl";
import { LogoMark } from "@/components/brand/Logo";
import { SteamGlyph } from "@/components/landing/HeroSection";
import { cn } from "@/lib/utils/cn";

const API_BASE_URL = process.env.NEXT_PUBLIC_API_URL ?? "/api/v1";

/**
 * S01 Steam girişi. A1 (`/auth/steam?returnUrl=…`) Steam OpenID'ye yönlendirir;
 * dönüş adresi `sanitizeReturnUrl` ile yerel ayarlı ve uygulama içi tutulur
 * (F4a/F4b). T172i: markalı kart, Steam düğmesi, oturum düşünce gelen
 * kullanıcıya "oturumun sona erdi" notu (tur Orta 26 — `reason=expired`).
 */
export default function SteamLoginPage() {
  const t = useTranslations("auth.login");
  const tAuth = useTranslations("auth");
  const locale = useLocale();
  const searchParams = useSearchParams();
  const [redirecting, setRedirecting] = useState(false);
  const expired = searchParams.get("reason") === "expired";

  const returnUrl = sanitizeReturnUrl(searchParams.get("returnUrl"), locale);
  const steamLoginHref = useMemo(() => {
    const query = new URLSearchParams({ returnUrl });
    return `${API_BASE_URL}/auth/steam?${query.toString()}`;
  }, [returnUrl]);

  useEffect(() => {
    if (!redirecting) return;
    window.location.assign(steamLoginHref);
  }, [redirecting, steamLoginHref]);

  const benefits = [
    { icon: KeyRound, text: t("benefitSecurity") },
    { icon: LogIn, text: t("benefitNoPassword") },
    { icon: UserCheck, text: t("benefitNoRegistration") },
  ];

  return (
    <section
      role="region"
      aria-labelledby="steam-login-title"
      className="surface-card relative mx-auto w-full max-w-md overflow-hidden p-7 shadow-raised sm:p-9"
    >
      <div aria-hidden="true" className="absolute inset-x-0 top-0 h-0.5 bg-accent" />
      <LogoMark className="h-10 w-10" />
      <h1 id="steam-login-title" className="mt-5 text-2xl font-semibold tracking-[-0.02em] text-fg">
        {t("title")}
      </h1>
      <p className="mt-2 text-sm leading-relaxed text-fg-muted">{t("subtitle")}</p>

      {expired && (
        <p
          className="mt-5 flex items-start gap-2 rounded-[10px] bg-warning-soft px-3.5 py-3 text-sm text-warning-text"
          role="status"
          data-testid="session-expired"
        >
          <Clock3 className="mt-0.5 h-4 w-4 shrink-0" aria-hidden="true" />
          {t("sessionExpired")}
        </p>
      )}

      <div className="mt-7 space-y-3">
        <button
          type="button"
          data-testid={redirecting ? "steam-login-loading" : "steam-login-button"}
          disabled={redirecting}
          aria-disabled={redirecting || undefined}
          aria-busy={redirecting || undefined}
          data-track="SIGN_IN_STEAM"
          onClick={() => setRedirecting(true)}
          className={cn(
            "inline-flex h-12 w-full items-center justify-center gap-2.5 rounded-[var(--radius-control)] text-[15px] font-semibold text-[#ffffff] transition-[filter,transform] active:scale-[0.99]",
            "bg-[linear-gradient(180deg,#2a475e,#1b2838)] shadow-[0_1px_0_0_rgb(255_255_255/0.12)_inset] ring-1 ring-[#66c0f4]/30 hover:brightness-110",
            redirecting && "cursor-wait opacity-70",
          )}
        >
          <SteamGlyph className="h-5 w-5" />
          <span>{redirecting ? tAuth("authenticating") : tAuth("loginWithSteam")}</span>
        </button>
        {redirecting && (
          <p className="text-center text-xs text-fg-subtle" role="status">
            {t("redirecting")}
          </p>
        )}
      </div>

      <ul className="mt-7 space-y-3 border-t border-line pt-6 text-sm text-fg-muted">
        {benefits.map((b) => (
          <li key={b.text} className="flex items-start gap-3">
            <b.icon className="mt-0.5 h-4 w-4 shrink-0 text-accent-text" aria-hidden="true" />
            <span>{b.text}</span>
          </li>
        ))}
      </ul>

      <div className="mt-6 text-center">
        <Link
          href={`/${locale}`}
          className="text-sm text-fg-subtle transition-colors hover:text-fg"
        >
          {t("backToHome")}
        </Link>
      </div>
    </section>
  );
}
