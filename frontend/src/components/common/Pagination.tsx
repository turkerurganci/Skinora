"use client";

import { ChevronLeft, ChevronRight } from "lucide-react";
import { useTranslations } from "next-intl";
import { cn } from "@/lib/utils/cn";

export interface PaginationProps {
  currentPage: number;
  totalPages: number;
  onPageChange: (page: number) => void;
  className?: string;
}

export function buildPageList(current: number, total: number): (number | "...")[] {
  if (total <= 7) {
    return Array.from({ length: total }, (_, i) => i + 1);
  }
  const pages: (number | "...")[] = [1];
  if (current > 3) pages.push("...");
  const start = Math.max(2, current - 1);
  const end = Math.min(total - 1, current + 1);
  for (let p = start; p <= end; p++) pages.push(p);
  if (current < total - 2) pages.push("...");
  pages.push(total);
  return pages;
}

const baseButton =
  "inline-flex h-9 min-w-9 items-center justify-center rounded-control border px-2 text-sm num transition-colors " +
  "focus-visible:outline-none disabled:cursor-not-allowed disabled:opacity-40";

export function Pagination({ currentPage, totalPages, onPageChange, className }: PaginationProps) {
  const t = useTranslations("pagination");
  // Geçersiz sayfa sayısı (undefined/NaN) gelirse hiç çizme — eski boş düğme hatası.
  if (!Number.isFinite(totalPages) || totalPages <= 1) return null;
  const total = Math.floor(totalPages);

  const pages = buildPageList(currentPage, total);
  const canPrev = currentPage > 1;
  const canNext = currentPage < total;

  return (
    <nav aria-label={t("ariaLabel")} className={cn("flex items-center gap-1", className)}>
      <button
        type="button"
        onClick={() => canPrev && onPageChange(currentPage - 1)}
        disabled={!canPrev}
        className={cn(baseButton, "border-line text-fg-muted hover:bg-surface-2 hover:text-fg")}
        aria-label={t("previous")}
      >
        <ChevronLeft className="size-4" aria-hidden />
      </button>
      {pages.map((p, i) =>
        p === "..." ? (
          <span key={`gap-${i}`} className="px-1.5 text-sm text-fg-subtle" aria-hidden>
            …
          </span>
        ) : (
          <button
            key={p}
            type="button"
            onClick={() => onPageChange(p)}
            aria-current={p === currentPage ? "page" : undefined}
            className={cn(
              baseButton,
              p === currentPage
                ? "border-accent bg-accent-soft font-semibold text-accent-text"
                : "border-line text-fg-muted hover:bg-surface-2 hover:text-fg",
            )}
          >
            {p}
          </button>
        ),
      )}
      <button
        type="button"
        onClick={() => canNext && onPageChange(currentPage + 1)}
        disabled={!canNext}
        className={cn(baseButton, "border-line text-fg-muted hover:bg-surface-2 hover:text-fg")}
        aria-label={t("next")}
      >
        <ChevronRight className="size-4" aria-hidden />
      </button>
    </nav>
  );
}
