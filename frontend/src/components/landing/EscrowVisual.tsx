"use client";

import { useTranslations } from "next-intl";
import { Check, Clock3, ShieldCheck, UserRound, Wallet } from "lucide-react";
import { ItemImage } from "@/components/ui/ItemImage";
import { cn } from "@/lib/utils/cn";

/**
 * T172i — açılıştaki "paran nerede" görseli: örnek bir işlemde paranın
 * alıcıdan emanete, oradan satıcıya yolu. Açıkça "örnek" etiketli; gerçek
 * veri gibi sunulmaz.
 */
export function EscrowVisual({ className }: { className?: string }) {
  const t = useTranslations("landing.visual");
  const steps = [
    { done: true, label: t("steps.paid") },
    { done: true, label: t("steps.sent") },
    { done: false, label: t("steps.protection") },
    { done: false, label: t("steps.payout") },
  ];
  return (
    <div
      className={cn("relative mx-auto w-full max-w-md lg:max-w-none", className)}
      aria-hidden="true"
    >
      <div className="absolute -inset-6 rounded-[28px] bg-[radial-gradient(closest-side,var(--sk-accent-soft),transparent)] blur-2xl" />
      <div className="surface-card relative overflow-hidden p-5 shadow-raised sm:p-6">
        <div className="flex items-center justify-between">
          <span className="text-xs font-medium uppercase tracking-[0.14em] text-fg-subtle">
            {t("label")}
          </span>
          <span className="inline-flex items-center gap-1.5 rounded-full bg-accent-soft px-2.5 py-1 text-xs font-medium text-accent-text">
            <ShieldCheck className="h-3.5 w-3.5" />
            {t("badge")}
          </span>
        </div>

        <div className="mt-5 flex items-center gap-4">
          <ItemImage
            name="AK-47 | Redline"
            type="Classified Rifle"
            size="sm"
            className="h-20 w-28"
          />
          <div className="min-w-0">
            <p className="truncate font-semibold text-fg">AK-47 | Redline</p>
            <p className="text-sm text-fg-subtle">Field-Tested</p>
            <p className="num mt-1 text-lg font-semibold text-fg">
              120.00 <span className="text-sm font-medium text-fg-muted">USDT</span>
            </p>
          </div>
        </div>

        <div className="mt-6 grid grid-cols-[1fr_auto_1fr_auto_1fr] items-center gap-2">
          <Node icon={<Wallet className="h-5 w-5" />} label={t("buyer")} />
          <Flow />
          <Node icon={<ShieldCheck className="h-5 w-5" />} label={t("escrow")} accent />
          <Flow />
          <Node icon={<UserRound className="h-5 w-5" />} label={t("seller")} />
        </div>

        <ol className="mt-6 space-y-2.5 border-t border-line pt-5">
          {steps.map((s) => (
            <li key={s.label} className="flex items-center gap-3 text-sm">
              <span
                className={cn(
                  "inline-flex h-6 w-6 items-center justify-center rounded-full",
                  s.done ? "bg-accent text-accent-fg" : "border border-line-strong text-fg-subtle",
                )}
              >
                {s.done ? <Check className="h-3.5 w-3.5" /> : <Clock3 className="h-3.5 w-3.5" />}
              </span>
              <span className={s.done ? "text-fg" : "text-fg-muted"}>{s.label}</span>
            </li>
          ))}
        </ol>
      </div>
    </div>
  );
}

function Node({ icon, label, accent }: { icon: React.ReactNode; label: string; accent?: boolean }) {
  return (
    <div className="flex flex-col items-center gap-2 text-center">
      <span
        className={cn(
          "inline-flex h-12 w-12 items-center justify-center rounded-2xl border",
          accent
            ? "border-accent/50 bg-accent-soft text-accent-text shadow-glow"
            : "border-line bg-surface-2 text-fg-muted",
        )}
      >
        {icon}
      </span>
      <span className={cn("text-xs font-medium", accent ? "text-accent-text" : "text-fg-muted")}>
        {label}
      </span>
    </div>
  );
}

function Flow() {
  return (
    <div className="relative mb-6 h-px w-8 overflow-hidden bg-line-strong sm:w-12">
      <span className="absolute inset-y-0 left-0 w-1/2 animate-[flow_2.4s_ease-in-out_infinite] bg-gradient-to-r from-transparent via-accent to-transparent" />
    </div>
  );
}
