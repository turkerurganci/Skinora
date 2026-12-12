"use client";

import { pageCountOf } from "@/types/api";
import { useSearchParams } from "next/navigation";
import { usePathname, useRouter } from "next/navigation";
import { useTranslations } from "next-intl";
import { Bell } from "lucide-react";
import { ApiError } from "@/lib/api/client";
import { useAuthStore } from "@/lib/stores/auth-store";
import { useNotificationList } from "@/lib/hooks/useNotificationList";
import { useUnreadCount } from "@/lib/hooks/useUnreadCount";
import { EmptyState, ErrorState, Pagination, Skeleton, SignInRequired } from "@/components/common";
import { MarkAllReadButton, NotificationList } from "@/components/notifications";

const PAGE_SIZE = 20;

/**
 * Parses `?page=N` into a positive integer; falls back to 1 for missing /
 * invalid / non-positive values so deep links always resolve to a valid
 * pagination state.
 */
function parsePage(raw: string | null): number {
  if (!raw) return 1;
  const parsed = Number.parseInt(raw, 10);
  if (!Number.isFinite(parsed) || parsed < 1) return 1;
  return parsed;
}

/**
 * S11 — Bildirimler (04 §7.7). Authenticated kullanıcının tüm in-app
 * bildirimlerini paginated olarak listeler ve "Tümünü okundu işaretle"
 * aksiyonunu sunar (07 §8.1, §8.3, §8.4 — N1/N3/N4 client-side wiring).
 *
 * Pagination state URL'de `?page=N` query'si olarak tutulur — refresh ve
 * browser back/forward'ı koruyan deep-link friendly davranış.
 *
 * Known limitations (T-future devir):
 *   K1 — SignalR realtime push yok; yeni bildirim sayfada otomatik gözükmez
 *        → T96 devir (manuel refresh / React Query invalidate ile gelir).
 *   K2 — Backend `message` Türkçe verbatim; locale-aware mesajlar T97 devir.
 *   K3 — Göreli zaman `useFormatter().relativeTime` ile lokal hesaplanır
 *        (i18n-friendly).
 */
export default function NotificationsPage() {
  const t = useTranslations("notificationsInbox");
  const router = useRouter();
  const pathname = usePathname();
  const searchParams = useSearchParams();

  const isAuthenticated = useAuthStore((s) => s.isAuthenticated);
  const currentPage = parsePage(searchParams.get("page"));
  const list = useNotificationList({ page: currentPage, pageSize: PAGE_SIZE }, isAuthenticated);
  // Zil rozetiyle aynı sayı: yalnız bu sayfadaki değil, bütün okunmamış bildirimler.
  const unreadTotal = useUnreadCount(isAuthenticated);

  function handlePageChange(nextPage: number) {
    const params = new URLSearchParams(searchParams.toString());
    if (nextPage === 1) {
      params.delete("page");
    } else {
      params.set("page", String(nextPage));
    }
    const query = params.toString();
    router.push(query ? `${pathname}?${query}` : pathname);
  }

  if (!isAuthenticated) {
    return <SignInRequired />;
  }

  // Skeleton (C14): initial load only — `keepPreviousData` keeps the rows
  // visible across page changes, so subsequent fetches don't flash.
  if (list.isLoading) {
    return (
      <div className="mx-auto w-full max-w-3xl space-y-5 px-4 py-8 sm:py-10">
        <div className="flex items-center justify-between">
          <Skeleton className="h-7 w-40" />
          <Skeleton className="h-5 w-32" />
        </div>
        <div className="space-y-2">
          {Array.from({ length: 5 }).map((_, i) => (
            <Skeleton key={i} className="h-16 w-full" />
          ))}
        </div>
      </div>
    );
  }

  if (list.error instanceof ApiError && list.error.status === 401) {
    return (
      <div className="mx-auto w-full max-w-3xl px-4 py-6">
        <SignInRequired className="w-full" />
      </div>
    );
  }

  if (list.isError || !list.data) {
    return (
      <div className="mx-auto w-full max-w-3xl px-4 py-6">
        <ErrorState error={list.error ?? undefined} onRetry={() => list.refetch()} />
      </div>
    );
  }

  const { items, totalCount } = list.data;
  const totalPages = pageCountOf(list.data);
  const unreadOnPage = items.filter((item) => !item.isRead).length;
  const unreadCount = Math.max(unreadTotal.data?.unreadCount ?? 0, unreadOnPage);
  const hasUnread = unreadCount > 0;

  return (
    <div className="mx-auto w-full max-w-3xl space-y-5 px-4 py-8 sm:py-10">
      <div className="flex flex-wrap items-end justify-between gap-4">
        <div>
          <h1 className="text-2xl font-semibold tracking-tight text-fg sm:text-[28px]">
            {t("title")}
          </h1>
          <p className="mt-1 text-sm text-fg-muted">
            {hasUnread ? t("subtitleUnread", { count: unreadCount }) : t("subtitle")}
          </p>
        </div>
        <MarkAllReadButton enabled={hasUnread} />
      </div>

      {totalCount === 0 ? (
        <EmptyState
          icon={<Bell className="h-8 w-8" aria-hidden="true" />}
          title={t("empty.title")}
          description={t("empty.description")}
        />
      ) : (
        <>
          <NotificationList items={items} />
          <Pagination
            currentPage={currentPage}
            totalPages={totalPages}
            onPageChange={handlePageChange}
            className="justify-center pt-2"
          />
        </>
      )}
    </div>
  );
}
