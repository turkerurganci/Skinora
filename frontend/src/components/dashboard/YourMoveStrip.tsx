"use client";

import Link from "next/link";
import { useLocale, useTranslations } from "next-intl";
import { ArrowRight, Zap } from "lucide-react";
import { CountdownTimer } from "@/components/common";
import { ItemImage } from "@/components/ui/ItemImage";
import { isActionableForViewer } from "@/lib/transactions/roleStatus";
import { useNow } from "@/lib/hooks/useNow";
import { formatStablecoin } from "@/lib/utils/format";
import type { TransactionListItem } from "@/lib/api/transactions";

/**
 * "Senin hamlen" şeridi (T172i, tur Orta 11): sıranın kullanıcıda olduğu aktif
 * işlemler büyük kartlarla en üstte; her kartta ne yapılacağı tek cümle ve
 * geri sayım. Hiç yoksa şerit görünmez.
 */
export function YourMoveStrip({ items }: { items: TransactionListItem[] | undefined }) {
  const t = useTranslations("dashboard.yourMove");
  const locale = useLocale();
  const now = useNow();
  // Süresi dolan işlem kimsenin hamlesi değildir (yönetici notu 2026-12-12).
  const mine = (items ?? []).filter((i) => isActionableForViewer(i, now));
  if (mine.length === 0) return null;

  return (
    <section aria-labelledby="your-move-title" className="mb-8">
      <div className="mb-3 flex items-center gap-2">
        <span className="inline-flex h-6 w-6 items-center justify-center rounded-full bg-accent text-accent-fg">
          <Zap className="h-3.5 w-3.5" aria-hidden="true" />
        </span>
        <h2 id="your-move-title" className="text-base font-semibold text-fg">
          {t("title", { count: mine.length })}
        </h2>
      </div>
      <div className="-mx-4 flex snap-x snap-mandatory gap-3 overflow-x-auto px-4 pb-1 sm:mx-0 sm:grid sm:grid-cols-2 sm:overflow-visible sm:px-0 sm:pb-0 xl:grid-cols-3">
        {mine.slice(0, 6).map((item) => (
          <Link
            key={item.id}
            href={`/${locale}/transactions/${item.id}`}
            data-testid="your-move-card"
            className="surface-card group flex w-[82%] flex-none snap-start flex-col gap-4 border-accent/35 p-4 shadow-glow transition-colors hover:border-accent/60 sm:w-auto"
          >
            <div className="flex items-center gap-3">
              <ItemImage src={item.itemImageUrl} name={item.itemName} size="xs" />
              <div className="min-w-0">
                <p className="truncate text-sm font-semibold text-fg">{item.itemName}</p>
                <p className="num text-xs text-fg-muted">
                  {formatStablecoin(item.price, item.stablecoin)}
                </p>
              </div>
            </div>
            <div className="flex items-end justify-between gap-3">
              <div>
                <p className="text-sm font-medium text-accent-text">
                  {t(`action.${item.userRole}.${item.status}` as "action.buyer.CREATED")}
                </p>
                {item.activeTimeout && (
                  <CountdownTimer
                    deadline={item.activeTimeout.expiresAt}
                    warningThresholdSeconds={Math.max(
                      60,
                      Math.round(
                        (item.activeTimeout.remainingSeconds *
                          item.activeTimeout.warningThresholdPercent) /
                          100,
                      ),
                    )}
                    className="mt-1 text-xs"
                  />
                )}
              </div>
              <ArrowRight
                className="h-4 w-4 text-accent-text transition-transform group-hover:translate-x-0.5"
                aria-hidden="true"
              />
            </div>
          </Link>
        ))}
      </div>
    </section>
  );
}
