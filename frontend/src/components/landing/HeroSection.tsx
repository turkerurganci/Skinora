"use client";

import Link from "next/link";
import { useLocale, useTranslations } from "next-intl";
import { ArrowRight, KeyRound, PackageCheck, ShieldCheck } from "lucide-react";
import { buttonClasses } from "@/components/ui/Button";
import { cn } from "@/lib/utils/cn";
import { EscrowVisual } from "./EscrowVisual";

export interface HeroSectionProps {
  ctaDisabled?: boolean;
  className?: string;
}

/**
 * T172i — açılış kahramanı: solda vaat + iki eylem + üç güven maddesi, sağda
 * paranın yolunu gösteren emanet görseli. Ürünün yapmadığı bir şey vaat
 * edilmez (ör. "insan eli değmez" — test boyunca ödemeler admin onaylı, T169).
 */
export function HeroSection({ ctaDisabled = false, className }: HeroSectionProps) {
  const t = useTranslations("landing.hero");
  const locale = useLocale();

  const points = [
    { icon: KeyRound, text: t("points.password") },
    { icon: PackageCheck, text: t("points.direct") },
    { icon: ShieldCheck, text: t("points.escrow") },
  ];

  return (
    <section className={cn("relative overflow-hidden", className)}>
      <div aria-hidden="true" className="hero-glow pointer-events-none absolute inset-0" />
      <div aria-hidden="true" className="grid-bg pointer-events-none absolute inset-0 opacity-50" />
      <div className="relative mx-auto grid max-w-6xl items-center gap-12 px-4 pb-20 pt-14 sm:px-6 lg:grid-cols-[1.05fr_1fr] lg:pb-28 lg:pt-20">
        <div>
          <span className="inline-flex items-center gap-2 rounded-full border border-line bg-surface/70 px-3 py-1 text-xs font-medium text-fg-muted">
            <span className="h-1.5 w-1.5 rounded-full bg-accent" aria-hidden="true" />
            {t("eyebrow")}
          </span>
          <h1 className="mt-5 text-[2.25rem] font-semibold leading-[1.08] tracking-[-0.03em] text-fg sm:text-display lg:text-[3.25rem]">
            {t("title")}
          </h1>
          <p className="mt-5 max-w-xl text-base leading-relaxed text-fg-muted sm:text-lg">
            {t("subtitle")}
          </p>
          <div className="mt-8 flex flex-wrap items-center gap-3">
            {ctaDisabled ? (
              <button
                type="button"
                disabled
                aria-disabled="true"
                className={buttonClasses({ size: "lg" })}
              >
                {t("cta")}
              </button>
            ) : (
              <Link href={`/${locale}/auth/login`} className={buttonClasses({ size: "lg" })}>
                <SteamGlyph />
                {t("cta")}
              </Link>
            )}
            <a href="#how-it-works" className={buttonClasses({ variant: "secondary", size: "lg" })}>
              {t("secondaryCta")}
              <ArrowRight className="h-4 w-4" aria-hidden="true" />
            </a>
          </div>
          {ctaDisabled && (
            <p className="mt-3 text-sm text-warning-text" role="status">
              {t("ctaDisabledHint")}
            </p>
          )}
          <ul className="mt-10 grid gap-3 sm:grid-cols-3">
            {points.map((p) => (
              <li key={p.text} className="flex items-start gap-2.5 text-sm text-fg-muted">
                <p.icon className="mt-0.5 h-4 w-4 shrink-0 text-accent-text" aria-hidden="true" />
                <span>{p.text}</span>
              </li>
            ))}
          </ul>
        </div>
        <EscrowVisual />
      </div>
    </section>
  );
}

/** Steam'in tanınır işareti (sadeleştirilmiş, tek renk). */
export function SteamGlyph({ className }: { className?: string }) {
  return (
    <svg viewBox="0 0 24 24" className={cn("h-[18px] w-[18px]", className)} aria-hidden="true">
      <path
        fill="currentColor"
        d="M12 2a10 10 0 0 0-9.96 9.04l5.35 2.21a2.83 2.83 0 0 1 1.6-.49l2.39-3.46v-.05a3.78 3.78 0 1 1 3.78 3.78h-.09l-3.4 2.43v.13a2.84 2.84 0 0 1-5.62.56L2.2 15.1A10 10 0 1 0 12 2Zm-4.72 15.18-1.23-.5a2.13 2.13 0 1 0 1.17-2.9l1.27.52a1.57 1.57 0 1 1-1.2 2.9Zm9.53-7.86a2.52 2.52 0 1 0-2.52 2.52 2.52 2.52 0 0 0 2.52-2.52Zm-4.4 0a1.89 1.89 0 1 1 1.89 1.89 1.89 1.89 0 0 1-1.9-1.89Z"
      />
    </svg>
  );
}
