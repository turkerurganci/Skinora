"use client";

import { Fragment, useEffect, useMemo, useRef, useState } from "react";
import { useTranslations } from "next-intl";
import {
  EmptyState,
  ErrorState,
  ItemCard,
  Skeleton,
  errorKindOf,
  type ItemCardItem,
} from "@/components/common";
import type { SteamInventoryItem } from "@/lib/api/steam";
import { Badge } from "@/components/ui/Badge";

const INITIAL_VISIBLE = 50;
const PAGE_INCREMENT = 50;

export interface Step1ItemSelectionProps {
  inventory: SteamInventoryItem[] | undefined;
  totalCount: number | undefined;
  tradeableCount: number | undefined;
  isLoading: boolean;
  isError: boolean;
  errorCode: string | null;
  /** T172i S3-2 — hata nesnesi; çevrimdışı / 401 / 429 / 403'te genel tür metni gösterilir. */
  error?: unknown;
  selectedAssetId: string | null;
  /** T172i Orta 14 — satıcının açık ilanlarındaki eşyalar; seçilemez gösterilir. */
  listedAssetIds?: ReadonlySet<string>;
  onSelect: (item: SteamInventoryItem) => void;
  onRetry: () => void;
}

function toCardItem(item: SteamInventoryItem): ItemCardItem {
  return {
    steamItemId: item.assetId,
    name: item.name,
    type: item.type,
    wear: item.wear,
    imageUrl: item.imageUrl,
    tradeable: item.tradeable,
  };
}

export function Step1ItemSelection({
  inventory,
  totalCount,
  tradeableCount,
  isLoading,
  isError,
  errorCode,
  error,
  selectedAssetId,
  listedAssetIds,
  onSelect,
  onRetry,
}: Step1ItemSelectionProps) {
  const t = useTranslations("newTransaction.step1");
  const [query, setQuery] = useState("");
  const [visibleCount, setVisibleCount] = useState(INITIAL_VISIBLE);
  const [prevQuery, setPrevQuery] = useState(query);
  const sentinelRef = useRef<HTMLDivElement | null>(null);

  // Reset the pagination window inline (React's "store the previous prop"
  // pattern) so the user lands at the top of the new view whenever the
  // search filter changes. Replaces an effect-with-setState that ESLint
  // (react-hooks/set-state-in-effect) flags as a cascading render.
  if (query !== prevQuery) {
    setPrevQuery(query);
    setVisibleCount(INITIAL_VISIBLE);
  }

  // Filter by case-insensitive name match.
  const filtered = useMemo(() => {
    if (!inventory) return [];
    const trimmed = query.trim().toLowerCase();
    const matches = trimmed
      ? inventory.filter((item) => item.name.toLowerCase().includes(trimmed))
      : inventory;
    // T172i doğrulama S4-6 — seçilebilir eşyalar önce; açık ilandaki ve takas
    // edilemeyenler sona (sıralama kararlı, Steam sırası grup içinde korunur).
    const rank = (item: SteamInventoryItem) =>
      !item.tradeable ? 2 : listedAssetIds?.has(item.assetId) ? 1 : 0;
    return [...matches].sort((a, b) => rank(a) - rank(b));
  }, [inventory, query, listedAssetIds]);

  const listedCount = useMemo(
    () =>
      inventory && listedAssetIds
        ? inventory.filter((i) => listedAssetIds.has(i.assetId)).length
        : 0,
    [inventory, listedAssetIds],
  );

  useEffect(() => {
    const sentinel = sentinelRef.current;
    if (!sentinel) return;
    if (visibleCount >= filtered.length) return;
    const observer = new IntersectionObserver(
      (entries) => {
        if (entries.some((e) => e.isIntersecting)) {
          setVisibleCount((c) => Math.min(c + PAGE_INCREMENT, filtered.length));
        }
      },
      { rootMargin: "120px" },
    );
    observer.observe(sentinel);
    return () => observer.disconnect();
  }, [visibleCount, filtered.length]);

  if (isLoading) {
    return (
      <div className="space-y-4">
        <Skeleton className="h-10 w-full" />
        <div className="grid grid-cols-2 gap-3 sm:grid-cols-3 lg:grid-cols-4">
          {Array.from({ length: 8 }).map((_, i) => (
            <Skeleton key={i} className="h-44" />
          ))}
        </div>
      </div>
    );
  }

  if (isError) {
    const isPrivate = errorCode === "INVENTORY_PRIVATE";
    // P2P-InventoryUnauthorizedMapping — Steam's 401: the account has no CS2
    // inventory at all. Permanent like a private profile, so no retry button.
    const isNotFound = errorCode === "INVENTORY_NOT_FOUND";
    // T228 — Steam answered but left items out of the list; retrying may help.
    const isIncomplete = errorCode === "INVENTORY_INCOMPLETE";
    // T172i S3-2 — envanter metni yalnız sunucu/Steam hatasında doğru; bağlantı,
    // oturum, hız sınırı ve erişim hatası kendi metnini alır.
    const kind = error !== undefined && error !== null ? errorKindOf(error) : null;
    if (
      !isPrivate &&
      !isNotFound &&
      !isIncomplete &&
      kind !== null &&
      kind !== "server" &&
      kind !== "generic" &&
      kind !== "notFound"
    ) {
      return <ErrorState error={error} onRetry={onRetry} />;
    }
    const titleKey = isPrivate
      ? "error.privateTitle"
      : isNotFound
        ? "error.notFoundTitle"
        : isIncomplete
          ? "error.incompleteTitle"
          : "error.title";
    const messageKey = isPrivate
      ? "error.privateMessage"
      : isNotFound
        ? "error.notFoundMessage"
        : isIncomplete
          ? "error.incompleteMessage"
          : "error.message";
    return (
      <ErrorState
        title={t(titleKey)}
        message={t(messageKey)}
        onRetry={isPrivate || isNotFound ? undefined : onRetry}
      />
    );
  }

  if (!inventory || inventory.length === 0) {
    return <EmptyState title={t("empty.title")} description={t("empty.description")} />;
  }

  const visible = filtered.slice(0, visibleCount);
  const hasMore = visibleCount < filtered.length;

  return (
    <div className="space-y-4">
      <div className="flex flex-col gap-2 sm:flex-row sm:items-center sm:justify-between">
        <h2 className="text-lg font-semibold text-fg">{t("title")}</h2>
        {typeof tradeableCount === "number" && (
          <p className="text-sm text-fg-muted">
            {listedCount > 0
              ? t("countsWithListed", {
                  selectable: Math.max(tradeableCount - listedCount, 0),
                  listed: listedCount,
                  total: totalCount ?? 0,
                })
              : t("counts", { tradeable: tradeableCount, total: totalCount ?? 0 })}
          </p>
        )}
      </div>

      <input
        type="search"
        value={query}
        onChange={(e) => setQuery(e.target.value)}
        placeholder={t("searchPlaceholder")}
        className="w-full rounded-[var(--radius-control)] border border-line-strong bg-surface px-3 py-2 text-sm focus:border-accent focus:outline-none focus:ring-2 focus:ring-accent/25"
        aria-label={t("searchPlaceholder")}
      />

      {filtered.length === 0 ? (
        <EmptyState title={t("noMatch.title")} description={t("noMatch.description", { query })} />
      ) : (
        <>
          <div
            role="radiogroup"
            aria-label={t("title")}
            className="grid grid-cols-2 gap-3 sm:grid-cols-3 lg:grid-cols-4"
          >
            {visible.map((item, index) => {
              const isSelected = selectedAssetId === item.assetId;
              const listed = listedAssetIds?.has(item.assetId) ?? false;
              const disabled = !item.tradeable || listed;
              const prev = index > 0 ? visible[index - 1] : undefined;
              const prevDisabled =
                prev !== undefined &&
                (!prev.tradeable || (listedAssetIds?.has(prev.assetId) ?? false));
              // Seçilemeyen grubun başı: seçilebilenlerden ayrı bir başlık altında.
              const startsUnavailable = disabled && index > 0 && !prevDisabled;
              return (
                <Fragment key={item.assetId}>
                  {startsUnavailable && (
                    <p
                      className="col-span-full mt-3 border-t border-line pt-4 text-xs font-medium uppercase tracking-wide text-fg-subtle"
                      data-testid="unavailable-heading"
                    >
                      {t("unavailableHeading")}
                    </p>
                  )}
                  <div
                    title={
                      listed
                        ? t("listedTooltip")
                        : !item.tradeable
                          ? t("nonTradeableTooltip")
                          : undefined
                    }
                    data-listed={listed ? "true" : undefined}
                    className="h-full"
                  >
                    <ItemCard
                      variant="selectable"
                      item={toCardItem(item)}
                      selected={isSelected && !disabled}
                      disabled={disabled}
                      note={
                        listed ? (
                          <Badge tone="warning" dot>
                            {t("listedBadge")}
                          </Badge>
                        ) : undefined
                      }
                      onSelect={disabled ? undefined : () => onSelect(item)}
                    />
                  </div>
                </Fragment>
              );
            })}
          </div>
          {hasMore && (
            <div ref={sentinelRef} className="flex justify-center py-4" aria-hidden="true">
              <Skeleton className="h-8 w-32" />
            </div>
          )}
        </>
      )}
    </div>
  );
}
