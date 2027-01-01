"use client";

import type { ReactNode } from "react";
import { useTranslations } from "next-intl";
import { Check } from "lucide-react";
import { ItemImage } from "@/components/ui/ItemImage";
import { Badge } from "@/components/ui/Badge";
import { cn } from "@/lib/utils/cn";

export type ItemCardVariant = "compact" | "detailed" | "selectable";

export interface ItemCardItem {
  steamItemId: string;
  name: string;
  type?: string;
  wear?: string;
  imageUrl?: string;
  tradeable: boolean;
}

export interface ItemCardProps {
  item: ItemCardItem;
  variant: ItemCardVariant;
  selected?: boolean;
  onSelect?: (item: ItemCardItem) => void;
  /** Seçilemez (takas edilemez ya da açık ilanda); kart sönük, tıklanmaz. */
  disabled?: boolean;
  /** Kartın altında durum notu (ör. "Açık ilanda") — rozet yerine. */
  note?: ReactNode;
  /** Seçilebilir kartın ziyaret kaydındaki adı (T210: pazar yeri kendi adını verir). */
  track?: string;
  className?: string;
}

export interface ItemNameParts {
  /** "AK-47", "StatTrak™ AK-47" — null when the name has no "|" part. */
  weapon: string | null;
  /** "Redline" — the skin; the whole name when it cannot be split. */
  skin: string;
}

/**
 * Steam market name "AK-47 | Redline (Field-Tested)" → silah + desen. The wear
 * suffix is dropped because the card shows the wear on its own line (T172i
 * doğrulama S4-6: sihirbaz kartında aşınma iki kez yazıyordu).
 */
export function splitItemName(name: string, wear?: string): ItemNameParts {
  let rest = name.trim();
  if (wear && rest.endsWith(`(${wear})`)) rest = rest.slice(0, -(wear.length + 2)).trim();
  const bar = rest.indexOf("|");
  if (bar <= 0) return { weapon: null, skin: rest };
  const weapon = rest.slice(0, bar).trim();
  const skin = rest.slice(bar + 1).trim();
  return skin ? { weapon, skin } : { weapon: null, skin: rest };
}

/**
 * Eşya kartı (T172i): görsel her zaman `ItemImage` (nadirlik ışığı, görsel
 * yoksa silah silueti — kırık resim yok, Orta 25).
 */
export function ItemCard({
  item,
  variant,
  selected,
  onSelect,
  disabled,
  note,
  track = "TX_CREATE_ITEM_SELECT",
  className,
}: ItemCardProps) {
  const t = useTranslations("itemCard");

  const statusBadge = note ? (
    note
  ) : (
    <Badge tone={item.tradeable ? "success" : "danger"} dot>
      {item.tradeable ? t("tradeable") : t("nonTradeable")}
    </Badge>
  );

  if (variant === "compact") {
    return (
      <div
        className={cn(
          "flex items-center gap-3 rounded-[var(--radius-control)] border border-line bg-surface p-2",
          className,
        )}
      >
        <ItemImage src={item.imageUrl} name={item.name} type={item.type} size="xs" />
        <div className="min-w-0 flex-1">
          <p className="truncate text-sm font-medium text-fg">{item.name}</p>
          {item.wear && <p className="truncate text-xs text-fg-subtle">{item.wear}</p>}
        </div>
      </div>
    );
  }

  if (variant === "selectable") {
    const parts = splitItemName(item.name, item.wear);
    // Seçim ızgarasında "Takas edilebilir" her kartta aynıydı (gürültü); rozet
    // yalnız istisnada: takas edilemez ya da bir not (ör. açık ilanda).
    const selectableBadge = note ?? (item.tradeable ? null : statusBadge);
    return (
      <button
        type="button"
        data-track={track}
        onClick={disabled ? undefined : () => onSelect?.(item)}
        aria-pressed={selected}
        aria-disabled={disabled || undefined}
        disabled={disabled}
        className={cn(
          "group relative flex h-full w-full flex-col items-start gap-2.5 rounded-[var(--radius-card)] border bg-surface p-3 text-left transition-[border-color,background-color,transform] duration-150",
          selected
            ? "border-accent ring-2 ring-accent/30"
            : "border-line hover:border-line-strong hover:bg-raised",
          disabled && "cursor-not-allowed opacity-55 hover:border-line hover:bg-surface",
          className,
        )}
      >
        {selected && (
          <span
            aria-hidden="true"
            className="absolute right-2 top-2 z-10 flex h-6 w-6 items-center justify-center rounded-full bg-accent text-accent-fg"
          >
            <Check className="h-3.5 w-3.5" />
          </span>
        )}
        <ItemImage src={item.imageUrl} name={item.name} type={item.type} size="md" />
        <span className="sr-only">{item.name}</span>
        <span className="flex w-full min-w-0 flex-col gap-0.5" title={item.name} aria-hidden="true">
          {parts.weapon && <span className="truncate text-xs text-fg-subtle">{parts.weapon}</span>}
          <span className="line-clamp-2 text-sm font-semibold leading-snug text-fg">
            {parts.skin}
          </span>
          {item.wear && <span className="truncate text-xs text-fg-muted">{item.wear}</span>}
        </span>
        {selectableBadge}
      </button>
    );
  }

  return (
    <div className={cn("surface-card flex flex-col gap-4 p-4 sm:p-5", className)}>
      <ItemImage src={item.imageUrl} name={item.name} type={item.type} size="lg" />
      <div className="space-y-2">
        <h3 className="text-lg font-semibold leading-snug text-fg">{item.name}</h3>
        <div className="flex flex-wrap gap-1.5">
          {item.wear && <Badge tone="neutral">{item.wear}</Badge>}
          {item.type && <Badge tone="neutral">{item.type}</Badge>}
        </div>
        {item.steamItemId && (
          <p className="text-xs text-fg-subtle">
            {t("assetId")}: <span className="num font-mono">{item.steamItemId}</span>
          </p>
        )}
      </div>
    </div>
  );
}
