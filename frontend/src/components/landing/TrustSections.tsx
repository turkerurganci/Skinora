"use client";

import Link from "next/link";
import { useLocale, useTranslations } from "next-intl";
import {
  CircleDollarSign,
  Fingerprint,
  Hourglass,
  Landmark,
  RotateCcw,
  ScanSearch,
  Wallet,
} from "lucide-react";
import { buttonClasses } from "@/components/ui/Button";
import { SectionHeading } from "./HowItWorks";
import { SteamGlyph } from "./HeroSection";

/**
 * T172i — açılışın güven bölümleri: paran nerede (#security), ücretler (#fees),
 * ödeme ön koşulu (K3: USDT önceden hazır olmalı — kabulden önce söylenir) ve
 * kapanış çağrısı. Eski "Tamamlanan işlem 0" sayacı kaldırıldı (tur Orta 2).
 */
export function SecuritySection() {
  const t = useTranslations("landing.security");
  const items = [
    { icon: Wallet, key: "address" },
    { icon: ScanSearch, key: "verify" },
    { icon: Hourglass, key: "protection" },
    { icon: RotateCcw, key: "refund" },
  ] as const;
  return (
    <section
      id="security"
      className="scroll-mt-20 border-t border-line bg-surface/40 px-4 py-20 sm:px-6"
      aria-labelledby="security-title"
    >
      <div className="mx-auto max-w-6xl">
        <SectionHeading
          id="security-title"
          eyebrow={t("eyebrow")}
          title={t("title")}
          lead={t("lead")}
        />
        <div className="mt-12 grid gap-4 md:grid-cols-2">
          {items.map(({ icon: Icon, key }) => (
            <div key={key} className="surface-card flex gap-4 p-6">
              <span className="inline-flex h-10 w-10 shrink-0 items-center justify-center rounded-xl bg-surface-2 text-accent-text">
                <Icon className="h-5 w-5" aria-hidden="true" />
              </span>
              <div>
                <h3 className="text-base font-semibold text-fg">{t(`items.${key}.title`)}</h3>
                <p className="mt-1.5 text-sm leading-relaxed text-fg-muted">
                  {t(`items.${key}.body`)}
                </p>
              </div>
            </div>
          ))}
        </div>
      </div>
    </section>
  );
}

export function FeesSection() {
  const t = useTranslations("landing.fees");
  const rows = ["buyer", "seller", "refund"] as const;
  return (
    <section
      id="fees"
      className="scroll-mt-20 border-t border-line px-4 py-20 sm:px-6"
      aria-labelledby="fees-title"
    >
      <div className="mx-auto grid max-w-6xl gap-10 lg:grid-cols-[1fr_1.2fr] lg:items-start">
        <SectionHeading
          id="fees-title"
          eyebrow={t("eyebrow")}
          title={t("title")}
          lead={t("lead")}
          center={false}
        />
        <div className="surface-card divide-y divide-line">
          {rows.map((r) => (
            <div key={r} className="flex gap-4 p-5 sm:p-6">
              <CircleDollarSign
                className="mt-0.5 h-5 w-5 shrink-0 text-accent-text"
                aria-hidden="true"
              />
              <div>
                <h3 className="text-sm font-semibold text-fg">{t(`rows.${r}.title`)}</h3>
                <p className="mt-1 text-sm leading-relaxed text-fg-muted">{t(`rows.${r}.body`)}</p>
              </div>
            </div>
          ))}
        </div>
      </div>
    </section>
  );
}

/**
 * K3 — USDT ön koşul kartı. Açılışta bölüm olarak, davet sayfasında kabul
 * formundan önce tek başına kullanılır (alıcı bunu kabul ekranında öğrenmesin).
 */
export function PrerequisiteCard({
  headingId,
  as: Heading = "h2",
}: {
  headingId: string;
  as?: "h2" | "h3";
}) {
  const t = useTranslations("landing.prerequisite");
  return (
    <div
      className="surface-card flex flex-col gap-5 border-warning/30 p-6 sm:flex-row sm:items-start sm:p-8"
      data-testid="usdt-prerequisite"
    >
      <span className="inline-flex h-11 w-11 shrink-0 items-center justify-center rounded-xl bg-warning-soft text-warning-text">
        <Landmark className="h-5 w-5" aria-hidden="true" />
      </span>
      <div>
        <Heading id={headingId} className="text-lg font-semibold text-fg">
          {t("title")}
        </Heading>
        <p className="mt-2 max-w-3xl text-sm leading-relaxed text-fg-muted">{t("body")}</p>
        <p className="mt-2 max-w-3xl text-sm leading-relaxed text-fg-muted">{t("turkey")}</p>
      </div>
    </div>
  );
}

export function PrerequisiteSection() {
  return (
    <section className="border-t border-line px-4 py-16 sm:px-6" aria-labelledby="prereq-title">
      <div className="mx-auto max-w-6xl">
        <PrerequisiteCard headingId="prereq-title" />
      </div>
    </section>
  );
}

export function FinalCta({ ctaDisabled }: { ctaDisabled: boolean }) {
  const t = useTranslations("landing.final");
  const locale = useLocale();
  return (
    <section className="relative overflow-hidden border-t border-line px-4 py-20 sm:px-6">
      <div aria-hidden="true" className="hero-glow pointer-events-none absolute inset-0" />
      <div className="relative mx-auto flex max-w-3xl flex-col items-center text-center">
        <Fingerprint className="h-8 w-8 text-accent-text" aria-hidden="true" />
        <h2 className="mt-4 text-2xl font-semibold tracking-[-0.02em] text-fg sm:text-[2rem]">
          {t("title")}
        </h2>
        <p className="mt-3 text-base text-fg-muted">{t("body")}</p>
        {!ctaDisabled && (
          <Link
            href={`/${locale}/auth/login`}
            className={buttonClasses({ size: "lg", className: "mt-8" })}
          >
            <SteamGlyph />
            {t("cta")}
          </Link>
        )}
      </div>
    </section>
  );
}
