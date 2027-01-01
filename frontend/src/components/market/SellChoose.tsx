"use client";

import { useId, useState } from "react";
import { useTranslations } from "next-intl";
import { EmptyState } from "@/components/common/EmptyState";
import { ItemCard } from "@/components/common/ItemCard";
import { Button } from "@/components/ui/Button";
import { tDynamic } from "@/lib/i18n/dynamicKey";
import { asItemExterior } from "@/lib/market/catalog";
import { foldForSearch, type SellInventory, type SellItem } from "@/lib/market/sell";
import { CardGrid } from "./lists";
import { StatusBox } from "./parts";

const PAGE = 48;

/** S27, adım 1: çoklu seçim. Seçilemeyen eşya sonda durur, nedeni altında yazar. */
export function SellChoose({
  inventory,
  chosen,
  limit,
  refreshing,
  onToggle,
  onContinue,
  onRefresh,
}: {
  inventory: SellInventory;
  chosen: string[];
  limit: number;
  refreshing: boolean;
  onToggle: (assetId: string) => void;
  onContinue: () => void;
  onRefresh: () => void;
}) {
  const t = useTranslations("marketSell.choose");
  const tReason = useTranslations("marketSell.unsellable");
  const tExterior = useTranslations("marketCommon.exterior");
  const searchId = useId();
  const [search, setSearch] = useState("");
  const [shown, setShown] = useState(PAGE);

  const reasonText = (reason: string) => tDynamic(tReason, reason, tReason("other"));
  const refreshButton = (
    <Button
      variant="secondary"
      onClick={onRefresh}
      disabled={refreshing}
      aria-busy={refreshing || undefined}
      className="max-lg:h-11"
      data-track="MARKET_INVENTORY_REFRESH"
    >
      {t("refresh")}
    </Button>
  );
  const incomplete = !inventory.inventoryComplete && (
    <StatusBox action={refreshButton}>{t("incomplete")}</StatusBox>
  );
  const sellable = inventory.items.filter((item) => item.unsellableReason === null);
  const reasons = [
    ...new Set(
      inventory.items.flatMap((i) => (i.unsellableReason ? reasonText(i.unsellableReason) : [])),
    ),
  ].map((text) => ({
    text,
    count: inventory.items.filter(
      (i) => i.unsellableReason && reasonText(i.unsellableReason) === text,
    ).length,
  }));

  if (sellable.length === 0) {
    // Eksik listede "satılacak eşyan yok" denmez: görünmeyen eşya olabilir (07 MK6).
    return (
      <div className="space-y-5" data-testid="nothing-to-sell">
        {incomplete || <EmptyState title={t("empty")} action={refreshButton} />}
        {reasons.length > 0 && (
          <ul className="mx-auto max-w-lg space-y-1 text-sm text-fg-muted">
            {reasons.map(({ text, count }) => (
              <li key={text} className="flex justify-between gap-4">
                <span>{text}</span>
                <span className="num">{t("count", { count })}</span>
              </li>
            ))}
          </ul>
        )}
      </div>
    );
  }

  const wanted = foldForSearch(search.trim());
  const found = [
    ...sellable,
    ...inventory.items.filter((item) => item.unsellableReason !== null),
  ].filter((item) => foldForSearch(item.name).includes(wanted));
  const isFull = chosen.length >= limit;

  const card = (item: SellItem) => {
    const exterior = asItemExterior(item.exterior);
    const selected = chosen.includes(item.assetId);
    return (
      <li key={item.assetId} className="flex min-w-0 flex-col gap-1.5">
        <ItemCard
          variant="selectable"
          item={{
            steamItemId: item.assetId,
            name: item.name,
            wear: exterior ? tExterior(exterior) : undefined,
            imageUrl: item.imageUrl ?? undefined,
            tradeable: true,
          }}
          selected={selected}
          disabled={item.unsellableReason !== null || (isFull && !selected)}
          onSelect={() => onToggle(item.assetId)}
          track="MARKET_SELL_ITEM_TOGGLE"
        />
        {item.unsellableReason && (
          <p className="text-xs text-fg-muted" data-testid="unsellable-reason">
            {reasonText(item.unsellableReason)}
          </p>
        )}
      </li>
    );
  };

  return (
    <div className="space-y-4">
      <h2 className="sr-only">{t("title")}</h2>
      {incomplete}
      <div className="flex flex-wrap items-end gap-3">
        <div className="min-w-0 flex-1 basis-56">
          <label htmlFor={searchId} className="mb-1 block text-sm text-fg-muted">
            {t("search")}
          </label>
          <input
            id={searchId}
            type="search"
            value={search}
            onChange={(event) => {
              setSearch(event.target.value);
              setShown(PAGE);
            }}
            autoComplete="off"
            className="h-11 w-full rounded-[var(--radius-control)] border border-line-strong bg-surface px-3 text-sm text-fg lg:max-w-sm"
          />
        </div>
        <p role="status" className="num py-3 text-sm text-fg-muted">
          {t("count", { count: found.length })}
        </p>
        {inventory.inventoryComplete && refreshButton}
      </div>
      {found.length === 0 ? (
        <p className="py-8 text-center text-sm text-fg-muted">{t("notFound")}</p>
      ) : (
        <CardGrid>{found.slice(0, shown).map(card)}</CardGrid>
      )}
      {found.length > shown && (
        <div className="flex justify-center">
          <Button
            variant="secondary"
            className="max-lg:h-11"
            onClick={() => setShown(shown + PAGE)}
          >
            {t("more")}
          </Button>
        </div>
      )}
      <div
        className="sticky bottom-0 z-20 -mx-4 flex flex-wrap items-center justify-end gap-3 border-t border-line bg-surface px-4 py-3 sm:-mx-6 sm:px-6"
        data-sticky-bar="always"
      >
        {isFull && (
          <p role="status" className="text-sm text-warning-text">
            {t("full", { limit })}
          </p>
        )}
        <Button
          size="lg"
          onClick={onContinue}
          disabled={chosen.length === 0}
          className="max-sm:w-full"
          data-track="MARKET_SELL_CONTINUE"
        >
          {t("continue", { count: chosen.length })}
        </Button>
      </div>
    </div>
  );
}
