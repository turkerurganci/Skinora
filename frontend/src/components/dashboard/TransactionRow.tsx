"use client";

import Link from "next/link";
import { useLocale, useTranslations } from "next-intl";
import { ChevronRight, Hourglass, TriangleAlert } from "lucide-react";
import { CountdownTimer, StatusBadge } from "@/components/common";
import { ItemImage } from "@/components/ui/ItemImage";
import { Badge } from "@/components/ui/Badge";
import { isDeadlinePassed, isViewerTurn } from "@/lib/transactions/roleStatus";
import { useNow } from "@/lib/hooks/useNow";
import { cn } from "@/lib/utils/cn";
import { formatDateTime, formatStablecoin } from "@/lib/utils/format";
import type { TransactionListItem } from "@/lib/api/transactions";

function shortenId(id: string): string {
  return `#${id.slice(0, 8)}`;
}

function paymentIssueText(
  issue: string,
  t: ReturnType<typeof useTranslations<"dashboard.row">>,
): string {
  if (issue === "INCORRECT_AMOUNT") return t("paymentIssue.INCORRECT_AMOUNT");
  if (issue === "WRONG_TOKEN") return t("paymentIssue.WRONG_TOKEN");
  return t("paymentIssue.other");
}

export interface TransactionRowProps {
  item: TransactionListItem;
  /** Read-only rows (suspended account) render without a link. */
  readOnly?: boolean;
  className?: string;
}

/**
 * C-list satırı (04 §7.1 + T172i). Eşya adı başlık, kimlik ikincil (Düşük 16);
 * rol rozeti ("Satıcısınız / Alıcısınız") ve rol bilen durum (Orta 11/12);
 * sıra kullanıcıdaysa vurgu şeridi. Görsel yoksa siluet (Orta 25).
 */
export function TransactionRow({ item, readOnly, className }: TransactionRowProps) {
  const t = useTranslations("dashboard.row");
  const locale = useLocale();
  const detailHref = `/${locale}/transactions/${item.id}`;
  const now = useNow();
  const frozen = item.status === "EMERGENCY_HOLD";
  // Süre dolmuş, kapanış bekleniyor: hamle değil, eylemsiz gösterilir.
  const lapsed = !frozen && isDeadlinePassed(item.activeTimeout, now);
  const yourTurn = !lapsed && isViewerTurn(item.status, item.userRole);

  const counterparty = item.counterparty;
  const warningSeconds = item.activeTimeout
    ? Math.max(
        60,
        Math.round(
          (item.activeTimeout.remainingSeconds * item.activeTimeout.warningThresholdPercent) / 100,
        ),
      )
    : 0;

  const timeLeft = !item.activeTimeout ? null : lapsed ? (
    <span
      className="inline-flex items-center gap-1 text-xs font-medium text-fg-subtle"
      data-testid="transaction-row-lapsed"
    >
      <Hourglass className="h-3.5 w-3.5" aria-hidden="true" />
      {t("lapsed")}
    </span>
  ) : (
    <CountdownTimer
      deadline={item.activeTimeout.expiresAt}
      warningThresholdSeconds={warningSeconds}
      frozen={frozen}
      format="verbose"
      className="text-xs"
    />
  );

  const rowClasses = cn(
    "group relative flex items-start gap-3 rounded-[var(--radius-card)] border bg-surface p-3.5 transition-[border-color,background-color] duration-150 sm:items-center sm:gap-4 sm:p-4",
    yourTurn ? "border-accent/40" : "border-line",
    !readOnly && "hover:border-line-strong hover:bg-raised",
    className,
  );

  const content = (
    <>
      {yourTurn && (
        <span
          aria-hidden="true"
          className="absolute inset-y-3 left-0 w-[3px] rounded-r-full bg-accent"
        />
      )}
      <ItemImage
        src={item.itemImageUrl}
        name={item.itemName}
        size="sm"
        className="hidden sm:flex"
      />
      <ItemImage src={item.itemImageUrl} name={item.itemName} size="xs" className="sm:hidden" />

      <div className="min-w-0 flex-1">
        <p className="line-clamp-2 text-[15px] font-semibold leading-snug text-fg sm:line-clamp-1">
          {item.itemName}
        </p>
        <div className="mt-1.5 flex flex-wrap items-center gap-1.5">
          <Badge tone={item.userRole === "seller" ? "accent" : "neutral"} className="ring-0">
            {t(item.userRole === "seller" ? "roleSeller" : "roleBuyer")}
          </Badge>
          <StatusBadge status={item.status} role={item.userRole} expired={lapsed} />
        </div>
        <div className="mt-2 flex flex-wrap items-center gap-x-3 gap-y-1 text-xs text-fg-subtle">
          {counterparty ? (
            <span className="inline-flex max-w-[14rem] items-center gap-1.5 truncate">
              {counterparty.avatarUrl ? (
                // eslint-disable-next-line @next/next/no-img-element
                <img src={counterparty.avatarUrl} alt="" className="h-4 w-4 rounded-full" />
              ) : null}
              <span className="truncate">{counterparty.displayName}</span>
            </span>
          ) : (
            <span>{t("noCounterparty")}</span>
          )}
          <span aria-hidden="true">·</span>
          <span>{formatDateTime(item.createdAt, locale)}</span>
          <span aria-hidden="true" className="hidden sm:inline">
            ·
          </span>
          <span className="num hidden sm:inline">{shortenId(item.id)}</span>
        </div>
        {/* Mobilde fiyat ve süre başlığın altında, tam genişlikte (dar ekranda rozetle çakışmasın). */}
        <div className="mt-2.5 flex items-center justify-between gap-3 border-t border-line pt-2.5 sm:hidden">
          <span className="num text-[15px] font-semibold text-fg">
            {formatStablecoin(item.price, item.stablecoin)}
          </span>
          {timeLeft}
        </div>

        {/* T172i K2 — "ödeme bekleniyor" satırında reddedilip iade edilen bir
            ödeme varsa düz bekleme gibi görünmesin: ikincil satır. */}
        {item.paymentIssue && (
          <p
            className="mt-2 flex items-start gap-1.5 text-xs font-medium text-warning-text"
            data-testid="transaction-row-payment-issue"
          >
            <TriangleAlert className="mt-px h-3.5 w-3.5 flex-none" aria-hidden="true" />
            {paymentIssueText(item.paymentIssue, t)}
          </p>
        )}
      </div>

      <div className="hidden flex-none flex-col items-end gap-1.5 text-right sm:flex">
        <span className="num text-[15px] font-semibold text-fg">
          {formatStablecoin(item.price, item.stablecoin)}
        </span>
        {timeLeft}
      </div>
      {!readOnly && (
        <ChevronRight
          className="hidden h-4 w-4 flex-none text-fg-subtle transition-transform group-hover:translate-x-0.5 sm:block"
          aria-hidden="true"
        />
      )}
    </>
  );

  if (readOnly) {
    return (
      <div className={rowClasses} aria-disabled="true">
        {content}
      </div>
    );
  }

  return (
    <Link
      href={detailHref}
      className={rowClasses}
      data-your-turn={yourTurn ? "true" : undefined}
      aria-label={t("rowAriaLabel", { id: shortenId(item.id), itemName: item.itemName })}
    >
      {content}
    </Link>
  );
}
