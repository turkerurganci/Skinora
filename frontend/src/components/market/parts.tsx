"use client";

import { useId, type ReactNode } from "react";
import { useTranslations } from "next-intl";
import { Check, TriangleAlert, X } from "lucide-react";
import { Badge, type BadgeTone } from "@/components/ui/Badge";
import { WEAR_RANGE, type ItemExterior } from "@/lib/market/catalog";
import { formatWear } from "@/lib/market/format";
import { cn } from "@/lib/utils/cn";

/** Teklif kutusu: ortak kart + üstte 3 px vurgu çizgisi (04 §11.9). */
export function OfferBox({ className, children }: { className?: string; children: ReactNode }) {
  return (
    <section className={cn("surface-card relative overflow-hidden p-5", className)}>
      <div aria-hidden="true" className="absolute inset-x-0 top-0 h-[3px] bg-accent" />
      {children}
    </section>
  );
}

/** Değerin kendi sınıfının aralığındaki yeri, yüzde; aralık dışı değer uca yapışır. */
export function wearPosition(wear: number, exterior: ItemExterior): number {
  const [min, max] = WEAR_RANGE[exterior];
  return Math.min(100, Math.max(0, ((wear - min) / (max - min)) * 100));
}

/** Aşınma çubuğu. Değer her zaman yazıyla da durur; tam değer ipucundadır. */
export function WearBar({ wear, exterior }: { wear: number; exterior: ItemExterior }) {
  const t = useTranslations("marketCommon");
  return (
    <span className="inline-flex flex-col gap-1.5" title={String(wear)}>
      <span className="num text-xs text-fg-muted">
        {t("item.wearValue", { wear: formatWear(wear) })}
      </span>
      <span aria-hidden="true" className="relative block h-1 w-[120px] rounded-full bg-line-strong">
        <span
          className="absolute top-1/2 h-2.5 w-[3px] -translate-x-1/2 -translate-y-1/2 rounded-full bg-accent"
          style={{ left: `${wearPosition(wear, exterior)}%` }}
          data-testid="wear-mark"
        />
      </span>
    </span>
  );
}

export type MarketTagKind =
  | "cheapest"
  | "hasOrder"
  | "ownCheapest"
  | "published"
  | "inReview"
  | "hidden"
  | "rejected"
  | "removed";

const TAG_TONE: Record<MarketTagKind, BadgeTone> = {
  cheapest: "accent",
  hasOrder: "accent",
  ownCheapest: "success",
  published: "success",
  inReview: "warning",
  hidden: "warning",
  rejected: "danger",
  removed: "danger",
};

/** Pazar yeri etiketi. Ötekiler (nötr) için `Badge` doğrudan kullanılır. */
export function MarketTag({ kind }: { kind: MarketTagKind }) {
  const t = useTranslations("marketCommon.tag");
  return (
    <Badge tone={TAG_TONE[kind]} data-tag={kind}>
      {t(kind)}
    </Badge>
  );
}

export const ORDER_STEPS = ["placed", "approval", "payment", "delivery", "completed"] as const;
export type OrderStep = (typeof ORDER_STEPS)[number];

export interface OrderProgressProps {
  /** Süren adım; `completed` ise bütün adımlar bitmiştir. */
  step: OrderStep;
  /** Sipariş bu adımda sonlandı (ret, iptal, süre dolması). */
  stopped?: boolean;
  /** Süren adımda kalan süre. */
  remaining?: ReactNode;
}

/** Siparişin beş adımı. P2P zaman çizgisinden (C05) ayrıdır. */
export function OrderProgress({ step, stopped = false, remaining }: OrderProgressProps) {
  const t = useTranslations("marketCommon.progress");
  const at = ORDER_STEPS.indexOf(step);
  return (
    <ol aria-label={t("label")} className="grid gap-2 sm:grid-cols-5 sm:gap-3">
      {ORDER_STEPS.map((key, index) => {
        const state =
          index < at || (step === "completed" && !stopped)
            ? "done"
            : index > at
              ? "pending"
              : stopped
                ? "stopped"
                : "current";
        return (
          <li
            key={key}
            aria-current={state === "current" ? "step" : undefined}
            data-state={state}
            className={cn(
              "border-t-[3px] pt-2 text-sm",
              state === "done" && "border-success text-fg",
              state === "current" && "border-accent font-medium text-fg",
              state === "pending" && "border-line-strong text-fg-subtle",
              state === "stopped" && "border-danger font-medium text-danger-text",
            )}
          >
            <span className="flex items-center gap-1.5">
              {state === "done" && (
                <Check className="h-4 w-4 shrink-0 text-success-text" aria-hidden="true" />
              )}
              {state === "stopped" && <X className="h-4 w-4 shrink-0" aria-hidden="true" />}
              {t(key)}
              <span className="sr-only">({t(`state.${state}`)})</span>
            </span>
            {state === "current" && remaining && (
              <span className="num mt-0.5 block text-xs font-normal text-fg-muted">
                {remaining}
              </span>
            )}
          </li>
        );
      })}
    </ol>
  );
}

export interface AvailabilitySwitchProps {
  on: boolean;
  onChange: (next: boolean) => void;
  disabled?: boolean;
}

/** "Satıştayım" anahtarı: 46 × 26 px, dokunma alanı 44 px, durumu yazıyla da söylenir. */
export function AvailabilitySwitch({ on, onChange, disabled = false }: AvailabilitySwitchProps) {
  const t = useTranslations("marketCommon.availability");
  const labelId = useId();
  return (
    <button
      type="button"
      role="switch"
      aria-checked={on}
      aria-labelledby={labelId}
      disabled={disabled}
      onClick={() => onChange(!on)}
      className="inline-flex min-h-11 items-center gap-3 rounded-[var(--radius-control)] px-1 text-sm disabled:cursor-not-allowed disabled:opacity-45"
    >
      <span id={labelId} className="font-medium text-fg">
        {t("label")}
      </span>
      <span
        aria-hidden="true"
        className={cn(
          "relative inline-block h-[26px] w-[46px] shrink-0 rounded-full transition-colors",
          on ? "bg-accent" : "bg-fg-subtle",
        )}
      >
        <span
          className={cn(
            "absolute left-[3px] top-[3px] h-5 w-5 rounded-full bg-surface transition-transform motion-reduce:transition-none",
            on && "translate-x-5",
          )}
        />
      </span>
      <span className="text-fg-muted">{t(on ? "on" : "off")}</span>
    </button>
  );
}

/** Durum kutusu: uyarı zemini, ikon, tek cümle, tek eylem. */
export function StatusBox({ children, action }: { children: ReactNode; action?: ReactNode }) {
  return (
    <div
      role="status"
      className="flex flex-wrap items-center gap-3 rounded-[var(--radius-card)] border border-warning/30 bg-warning-soft p-4 text-sm text-warning-text"
      data-testid="market-status-box"
    >
      <TriangleAlert className="h-5 w-5 shrink-0" aria-hidden="true" />
      <p className="min-w-0 flex-1 basis-48">{children}</p>
      {action}
    </div>
  );
}
