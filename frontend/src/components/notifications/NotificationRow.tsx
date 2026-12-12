"use client";

import { useRouter } from "next/navigation";
import { useFormatter, useLocale, useTranslations } from "next-intl";
import { ChevronRight } from "lucide-react";
import { cn } from "@/lib/utils/cn";
import {
  categoryForType,
  visualForType,
  type NotificationTone,
} from "@/lib/utils/notification-icons";
import { useMarkRead } from "@/lib/hooks/useNotificationMutations";
import type { NotificationListItem } from "@/lib/api/notifications";

export interface NotificationRowProps {
  notification: NotificationListItem;
}

const TILE: Record<NotificationTone, string> = {
  accent: "bg-accent-soft text-accent-text",
  success: "bg-success-soft text-success-text",
  warning: "bg-warning-soft text-warning-text",
  danger: "bg-danger-soft text-danger-text",
  neutral: "bg-surface-2 text-fg-muted",
};

/**
 * Maps `targetType` + `targetId` to the in-app route segment for S11 → S07
 * navigation (04 §7.7). `null` targets render as non-clickable info rows.
 */
function targetHref(locale: string, notification: NotificationListItem): string | null {
  if (!notification.targetId || !notification.targetType) return null;
  switch (notification.targetType) {
    case "transaction":
      return `/${locale}/transactions/${notification.targetId}`;
    case "flag":
      return `/${locale}/admin/flags/${notification.targetId}`;
    default:
      return null;
  }
}

/**
 * S11 satırı (T172i): anlam tonlu ikon kutusu (emoji yok — Düşük 13), üstte
 * kategori + göreli zaman, altında mesaj; okunmamışta vurgu noktası ve
 * kalın metin, tıklanabilirde sağda ok.
 */
export function NotificationRow({ notification }: NotificationRowProps) {
  const t = useTranslations("notificationsInbox");
  const router = useRouter();
  const locale = useLocale();
  const format = useFormatter();
  const markRead = useMarkRead();

  const href = targetHref(locale, notification);
  const interactive = Boolean(href);
  const { icon: Icon, tone } = visualForType(notification.type);
  const category = categoryForType(notification.type);
  const createdAt = new Date(notification.createdAt);

  function handleClick() {
    // Optimistic: fire mark-read, navigate in parallel. Endpoint is
    // idempotent and the React Query invalidation reconciles the badge
    // when the mutation settles.
    if (!notification.isRead) {
      markRead.mutate(notification.id);
    }
    if (href) {
      router.push(href);
    }
  }

  function handleKeyDown(event: React.KeyboardEvent<HTMLDivElement>) {
    if (!interactive) return;
    if (event.key === "Enter" || event.key === " ") {
      event.preventDefault();
      handleClick();
    }
  }

  return (
    <div
      role={interactive ? "button" : undefined}
      tabIndex={interactive ? 0 : undefined}
      onClick={interactive ? handleClick : undefined}
      onKeyDown={interactive ? handleKeyDown : undefined}
      data-unread={notification.isRead ? undefined : "true"}
      className={cn(
        "group relative flex items-start gap-3.5 px-4 py-4 transition-colors duration-150 sm:px-5",
        !notification.isRead && "bg-accent-soft/30",
        interactive && "cursor-pointer hover:bg-surface-2 focus-visible:bg-surface-2",
      )}
      aria-label={
        notification.isRead
          ? notification.message
          : `${t("row.unreadAriaPrefix")} — ${notification.message}`
      }
    >
      {!notification.isRead && (
        <span
          aria-hidden="true"
          className="absolute inset-y-4 left-0 w-[3px] rounded-r-full bg-accent"
        />
      )}
      <span
        aria-hidden="true"
        className={cn(
          "flex h-10 w-10 flex-none items-center justify-center rounded-[var(--radius-control)]",
          TILE[tone],
        )}
      >
        <Icon className="h-[18px] w-[18px]" />
      </span>

      <div className="min-w-0 flex-1">
        <p className="flex flex-wrap items-center gap-x-2 text-xs text-fg-subtle">
          <span className="font-medium text-fg-muted">{t(`category.${category}`)}</span>
          <span aria-hidden="true">·</span>
          <time
            dateTime={notification.createdAt}
            title={format.dateTime(createdAt, { dateStyle: "medium", timeStyle: "short" })}
          >
            {format.relativeTime(createdAt, new Date())}
          </time>
          {!notification.isRead && (
            <span className="inline-flex items-center gap-1 font-medium text-accent-text">
              <span aria-hidden="true" className="h-1.5 w-1.5 rounded-full bg-accent" />
              {t("row.new")}
            </span>
          )}
        </p>
        <p
          className={cn(
            "mt-1 text-[15px] leading-snug",
            notification.isRead ? "text-fg-muted" : "font-medium text-fg",
          )}
        >
          {notification.message}
        </p>
        {notification.detail && (
          <p className="mt-1 line-clamp-2 text-sm leading-snug text-fg-subtle">
            {notification.detail}
          </p>
        )}
      </div>

      {interactive && (
        <ChevronRight
          aria-hidden="true"
          className="mt-3 h-4 w-4 flex-none text-fg-subtle transition-transform group-hover:translate-x-0.5"
        />
      )}
      {!notification.isRead && <span className="sr-only">{t("row.unreadAriaPrefix")}</span>}
    </div>
  );
}
