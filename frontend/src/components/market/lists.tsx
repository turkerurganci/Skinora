"use client";

import type { ReactNode } from "react";
import { useTranslations } from "next-intl";
import { Skeleton } from "@/components/common/LoadingState";
import { cn } from "@/lib/utils/cn";

/** T209 — S24, S25 ve S26 listelerinin ortak parçaları. */

/** 04 §9.2: telefonda 2, tablette 3, masaüstünde 4 sütun. */
export function CardGrid({ children }: { children: ReactNode }) {
  return <ul className="grid grid-cols-2 gap-3 md:grid-cols-3 lg:grid-cols-4">{children}</ul>;
}

/** Liste yoldayken yerini tutar; ekran okuyucuya tek cümle söylenir. */
export function LoadingArea({ children }: { children: ReactNode }) {
  const t = useTranslations("marketHome.list");
  return (
    <div data-testid="market-loading">
      <p role="status" className="sr-only">
        {t("loading")}
      </p>
      <div aria-hidden="true">{children}</div>
    </div>
  );
}

export function CardSkeletons({ rows = false }: { rows?: boolean }) {
  return (
    <LoadingArea>
      <div
        className={rows ? "space-y-2.5" : "grid grid-cols-2 gap-3 md:grid-cols-3 lg:grid-cols-4"}
      >
        {Array.from({ length: 8 }, (_, index) => (
          <Skeleton
            key={index}
            className={cn(
              "rounded-[var(--radius-card)]",
              rows ? "h-[84px]" : "aspect-[4/5] sm:aspect-square",
            )}
          />
        ))}
      </div>
    </LoadingArea>
  );
}

/**
 * Sıralama seçimi. Adı ekran okuyucuya söylenir; seçilen değer ziyaret kaydına
 * gitmez (`data-track-detail` boş).
 */
export function SortSelect<T extends string>({
  label,
  value,
  options,
  onChange,
  track,
}: {
  label: string;
  value: T;
  options: { value: T; text: string }[];
  onChange: (value: T) => void;
  track: string;
}) {
  return (
    <select
      aria-label={label}
      value={value}
      onChange={(e) => onChange(e.target.value as T)}
      className="h-11 min-w-0 rounded-[var(--radius-control)] border border-line-strong bg-surface px-3 text-sm text-fg max-sm:flex-1 lg:h-10"
      data-testid="market-sort"
      data-track={track}
      data-track-detail=""
    >
      {options.map((option) => (
        <option key={option.value} value={option.value}>
          {option.text}
        </option>
      ))}
    </select>
  );
}
