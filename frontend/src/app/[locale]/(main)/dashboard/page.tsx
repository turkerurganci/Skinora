"use client";

import { pageCountOf } from "@/types/api";
import { useCallback, useMemo } from "react";
import { usePathname, useRouter, useSearchParams } from "next/navigation";
import { useTranslations } from "next-intl";
import { ApiError } from "@/lib/api/client";
import { useAuthStore } from "@/lib/stores/auth-store";
import { useUserStats } from "@/lib/hooks/useUserStats";
import { useTransactionList } from "@/lib/hooks/useTransactionList";
import {
  StatsCards,
  SuspendedBanner,
  TransactionList,
  TransactionTabs,
} from "@/components/dashboard";
import type { TransactionListTab } from "@/lib/api/transactions";
import { SignInRequired } from "@/components/common";
import { YourMoveStrip } from "@/components/dashboard/YourMoveStrip";

const PAGE_SIZE = 20;

const TAB_VALUES: readonly TransactionListTab[] = ["active", "completed", "cancelled"];

export default function DashboardPage() {
  const t = useTranslations("dashboard");
  const router = useRouter();
  const pathname = usePathname();
  const searchParams = useSearchParams();

  const isAuthenticated = useAuthStore((s) => s.isAuthenticated);
  const isSuspended = useAuthStore((s) => s.isSuspended);
  const displayName = useAuthStore((s) => s.displayName);

  // T1 list state is synced to the URL (WP13 url-state-sync) so a tab/page view
  // is shareable, survives refresh, and consumes deep-links (e.g. ?tab=completed).
  const tabParam = searchParams.get("tab");
  const tab: TransactionListTab = (TAB_VALUES as readonly string[]).includes(tabParam ?? "")
    ? (tabParam as TransactionListTab)
    : "active";
  const pageParam = Number(searchParams.get("page"));
  const page = Number.isFinite(pageParam) && pageParam > 0 ? pageParam : 1;

  const statsQuery = useUserStats(isAuthenticated);
  const listQuery = useTransactionList({ tab, page, pageSize: PAGE_SIZE }, isAuthenticated);

  const pushParams = useCallback(
    (next: Record<string, string | undefined>) => {
      const params = new URLSearchParams(searchParams.toString());
      for (const [k, v] of Object.entries(next)) {
        if (v && v.length > 0) params.set(k, v);
        else params.delete(k);
      }
      const qs = params.toString();
      router.replace(qs ? `${pathname}?${qs}` : pathname);
    },
    [router, pathname, searchParams],
  );

  const onTabChange = (next: TransactionListTab) => {
    // Tab change resets to page 1; "active" is the canonical default (drop param).
    pushParams({ tab: next === "active" ? undefined : next, page: undefined });
  };

  const onPageChange = (next: number) => {
    pushParams({ page: next > 1 ? String(next) : undefined });
  };

  const statsIsAuthError = useMemo(
    () => statsQuery.error instanceof ApiError && statsQuery.error.status === 401,
    [statsQuery.error],
  );
  const listIsAuthError = useMemo(
    () => listQuery.error instanceof ApiError && listQuery.error.status === 401,
    [listQuery.error],
  );

  // Both endpoints are Authenticated; if the client has no token or the
  // server rejects it, surface a single login CTA instead of two error
  // panels stacked on top of each other.
  if (!isAuthenticated || statsIsAuthError || listIsAuthError) {
    return (
      <SignInRequired title={t("authRequired.title")} message={t("authRequired.description")} />
    );
  }

  const totalPages = pageCountOf(listQuery.data);

  return (
    <div className="mx-auto w-full max-w-6xl px-4 py-8 sm:px-6 sm:py-10">
      {isSuspended && (
        <div className="mb-6">
          <SuspendedBanner />
        </div>
      )}

      <div className="mb-8 flex flex-col items-start justify-between gap-4 sm:flex-row sm:items-end">
        <div>
          <h1 className="text-2xl font-semibold tracking-[-0.02em] text-fg sm:text-3xl">
            {displayName ? t("greeting", { name: displayName }) : t("title")}
          </h1>
          <p className="mt-1 text-sm text-fg-muted">{t("subtitle")}</p>
        </div>
      </div>

      {tab === "active" && !isSuspended && <YourMoveStrip items={listQuery.data?.items} />}

      <div className="grid grid-cols-1 gap-6 lg:grid-cols-[1fr_17rem]">
        <div>
          <TransactionTabs active={tab} onChange={onTabChange} className="mb-4" />
          <TransactionList
            tab={tab}
            items={listQuery.data?.items}
            page={page}
            totalPages={totalPages}
            isLoading={listQuery.isLoading || listQuery.isFetching}
            isError={listQuery.isError}
            error={listQuery.error}
            readOnly={isSuspended}
            onPageChange={onPageChange}
            onRetry={() => listQuery.refetch()}
          />
        </div>

        {/* Masaüstünde sağ kenarda, mobilde listenin ALTINDA (tur Orta 11). */}
        <aside>
          <StatsCards
            stats={statsQuery.data}
            isLoading={statsQuery.isLoading}
            isError={statsQuery.isError}
            className="lg:sticky lg:top-24"
          />
        </aside>
      </div>
    </div>
  );
}
