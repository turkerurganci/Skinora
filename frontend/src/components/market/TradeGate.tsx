"use client";

import { useEffect, useRef, useSyncExternalStore, type ReactNode } from "react";
import { useTranslations } from "next-intl";
import { SuspendedScreen } from "@/components/auth/SuspendedScreen";
import { Skeleton } from "@/components/common/LoadingState";
import { SignInRequired } from "@/components/common/SignInRequired";
import { SlowLoadingHint } from "@/components/common/SlowLoadingHint";
import { fetchMarketAccess } from "@/lib/api/market";
import { userIdOf } from "@/lib/auth/accessToken";
import type { MarketAccess, MarketStatus } from "@/lib/market/types";
import { useOwnAnswer } from "@/lib/market/useOwnAnswer";
import { useAuthStore } from "@/lib/stores/auth-store";
import { MarketBlocked, MarketClosed, MarketFailed } from "./MarketAccessScreens";
import { MarketShell } from "./MarketShell";
import { LoadingArea } from "./lists";

/**
 * T210 — S27 ve S28'in ortak kapısı: ülke, kapalı pazar yeri, giriş ve askı
 * (04 §7.8). Sunucu oturumu bilmez; ilk HTML'de yalnız iskelet vardır.
 */
export function TradeGate({
  access: server,
  children,
}: {
  access: MarketAccess;
  children: (status: MarketStatus, userId: string) => ReactNode;
}) {
  const t = useTranslations("marketCommon.signIn");
  const isAuthenticated = useAuthStore((s) => s.isAuthenticated);
  const isSuspended = useAuthStore((s) => s.isSuspended);
  const userId = userIdOf(useAuthStore((s) => s.accessToken));
  const own = useOwnAnswer<MarketAccess>({
    server,
    queryKey: ["status"],
    ask: fetchMarketAccess,
  });
  const { access } = own;
  if (access?.kind === "blocked") return <MarketBlocked />;
  return (
    <MarketShell>
      {access === null && <PageSkeleton />}
      {access?.kind === "closed" && <MarketClosed />}
      {access?.kind === "failed" && <MarketFailed reason={access.reason} onRetry={own.retry} />}
      {access?.kind === "open" &&
        (!isAuthenticated ? (
          <SignInRequired title={t("title")} message={t("message")} />
        ) : isSuspended ? (
          <SuspendedScreen />
        ) : (
          // Klavyeyle gelinen öğeye yapışkan başlık ve alt çubuk kadar yer bırakılır.
          <div className="focus-room">{children(access.status, userId ?? "")}</div>
        ))}
    </MarketShell>
  );
}

export function PageSkeleton({ hint }: { hint?: string }) {
  return (
    <LoadingArea>
      <div className="grid gap-6 lg:grid-cols-[minmax(0,1fr)_22rem]">
        <div className="space-y-4">
          <Skeleton className="h-9 w-56" />
          <Skeleton className="h-40 rounded-[var(--radius-card)]" />
          <Skeleton className="h-40 rounded-[var(--radius-card)]" />
        </div>
        <Skeleton className="h-64 rounded-[var(--radius-card)]" />
      </div>
      <SlowLoadingHint className="mt-4" text={hint} />
    </LoadingArea>
  );
}

// ---------------- süre ----------------

function subscribeToSeconds(onChange: () => void): () => void {
  const id = window.setInterval(onChange, 1000);
  return () => window.clearInterval(id);
}
const noTicks = () => () => {};

/** `until` anına kalan saniye; geçtiyse ya da yoksa 0. */
export function useSecondsLeft(until: number | null): number {
  return useSyncExternalStore(
    until === null ? noTicks : subscribeToSeconds,
    () => (until === null ? 0 : Math.max(0, Math.ceil((until - Date.now()) / 1000))),
    () => 0,
  );
}

/** "2 gün 3 saat", "3 saat 12 dk", "12 dk", "45 sn": en çok iki birim, yukarı yuvarlanır. */
export function useDuration(): (seconds: number) => string {
  const t = useTranslations("marketCommon.duration");
  return (seconds) => {
    if (seconds < 60) return t("seconds", { count: Math.max(0, seconds) });
    const all = Math.ceil(seconds / 60);
    const [days, hours, minutes] =
      all >= 48 * 60
        ? [Math.floor(all / 1440), Math.floor((all % 1440) / 60), 0]
        : [0, Math.floor(all / 60), all % 60];
    return [
      days > 0 && t("days", { count: days }),
      hours > 0 && t("hours", { count: hours }),
      minutes > 0 && t("minutes", { count: minutes }),
    ]
      .filter(Boolean)
      .join(" ");
  };
}

/** Kalan süre. `timer` rolü değişen sayının ekran okuyucuya her saniye okunmasını önler. */
export function TimeLeft({ until }: { until: number | null }) {
  const t = useTranslations("marketCommon.duration");
  const left = useSecondsLeft(until);
  const duration = useDuration();
  return (
    <span role="timer" className="num whitespace-nowrap font-medium">
      {left > 0 ? duration(left) : t("soon")}
    </span>
  );
}

/** "40 sn sonra yeniden deneyebilirsin."; bekleme yoksa hiçbir şey. */
export function WaitNote({ until }: { until: number | null }) {
  const t = useTranslations("marketCommon.duration");
  if (useSecondsLeft(until) === 0) return null;
  return (
    <p className="text-sm text-fg-muted" data-testid="wait-note">
      {t.rich("waitNote", { time: () => <TimeLeft until={until} /> })}
    </p>
  );
}

/** Süre dolunca `over` bir kez çalışır: engel kalkmış mı diye yeniden sorulur. */
export function useWhenOver(until: number | null, over: () => void): void {
  const isOver = useSecondsLeft(until) === 0;
  const latest = useRef(over);
  useEffect(() => {
    latest.current = over;
  });
  const waited = useRef<number | null>(null);
  useEffect(() => {
    if (until === null) return;
    if (!isOver) waited.current = until;
    else if (waited.current === until) {
      waited.current = null;
      latest.current();
    }
  }, [until, isOver]);
}
