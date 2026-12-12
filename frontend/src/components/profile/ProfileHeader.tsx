"use client";

import { useTranslations } from "next-intl";
import { CalendarDays, ShieldCheck, Sparkles } from "lucide-react";
import { CopyButton } from "@/components/common";
import { Badge } from "@/components/ui/Badge";
import { parseAccountAge } from "./helpers";

export interface ProfileHeaderProps {
  displayName: string;
  avatarUrl: string | null;
  steamId: string | null;
  accountAge: string;
  variant: "own" | "public";
  /** Tamamlanan işlem yoksa "Yeni kullanıcı" rozeti (Orta 10 — boş yıldız yerine). */
  isNewUser?: boolean;
}

/**
 * 04 §7.4 / §7.5 başlık bloğu (T172i). Üstte ince vurgu ışığı, büyük avatar,
 * ad, Steam ile doğrulanmış rozeti, hesap yaşı (yerelleştirilmiş — Düşük 10);
 * `variant=own` Steam ID + kopyala, `variant=public` Steam ID'yi gizler
 * (S09 "Gösterilmeyenler" — 04 §7.5).
 */
export function ProfileHeader({
  displayName,
  avatarUrl,
  steamId,
  accountAge,
  variant,
  isNewUser,
}: ProfileHeaderProps) {
  const t = useTranslations("profile.header");
  const initials = displayName.slice(0, 2).toUpperCase();
  const age = parseAccountAge(accountAge);
  const ageText = age ? t(`age.${age.unit}`, { count: age.count }) : accountAge;

  return (
    <section className="surface-card relative overflow-hidden">
      <div
        aria-hidden="true"
        className="pointer-events-none absolute inset-x-0 top-0 h-28 bg-gradient-to-b from-accent/15 to-transparent"
      />
      <div className="relative flex flex-col items-center gap-5 p-6 text-center sm:flex-row sm:items-center sm:gap-6 sm:p-8 sm:text-left">
        <div className="h-24 w-24 shrink-0 overflow-hidden rounded-full bg-surface-2 ring-4 ring-surface outline outline-1 outline-line-strong sm:h-28 sm:w-28">
          {avatarUrl ? (
            // eslint-disable-next-line @next/next/no-img-element
            <img src={avatarUrl} alt={displayName} className="h-full w-full object-cover" />
          ) : (
            <div className="flex h-full w-full items-center justify-center text-2xl font-semibold text-fg-muted">
              {initials}
            </div>
          )}
        </div>
        <div className="flex min-w-0 flex-1 flex-col gap-3">
          <div className="flex flex-col items-center gap-2 sm:flex-row sm:flex-wrap sm:items-center">
            <h1 className="truncate text-2xl font-semibold tracking-tight text-fg sm:text-[28px]">
              {displayName}
            </h1>
            <div className="flex flex-wrap justify-center gap-1.5">
              <Badge
                tone="accent"
                icon={<ShieldCheck className="h-3.5 w-3.5" aria-hidden="true" />}
              >
                {t("steamVerified")}
              </Badge>
              {isNewUser && (
                <Badge
                  tone="neutral"
                  icon={<Sparkles className="h-3.5 w-3.5" aria-hidden="true" />}
                >
                  {t("newUser")}
                </Badge>
              )}
            </div>
          </div>
          <div className="flex flex-col items-center gap-2 text-sm text-fg-muted sm:flex-row sm:flex-wrap sm:gap-x-5">
            <span className="inline-flex items-center gap-1.5">
              <CalendarDays className="h-4 w-4 text-fg-subtle" aria-hidden="true" />
              {t("accountAge", { age: ageText })}
            </span>
            {variant === "own" && steamId && (
              <span className="inline-flex items-center gap-1.5">
                <span className="text-fg-subtle">{t("steamIdLabel")}</span>
                <code className="num rounded-md bg-surface-2 px-2 py-0.5 font-mono text-xs text-fg">
                  {steamId}
                </code>
                <CopyButton value={steamId} label={t("copySteamId")} />
              </span>
            )}
          </div>
        </div>
      </div>
    </section>
  );
}
