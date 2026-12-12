import type { ReactNode } from "react";
import { cn } from "@/lib/utils/cn";

/**
 * Rozet aileleri (04 §11.5): dört anlam ailesi + vurgu.
 * - neutral: süren / ara durum
 * - success: tamamlandı
 * - warning: dikkat, kullanıcı ya da sistem bekleniyor
 * - danger: iptal, iade, donma
 * - accent: marka, rol ("Satıcısınız")
 */
export type BadgeTone = "neutral" | "success" | "warning" | "danger" | "accent";

const TONE: Record<BadgeTone, string> = {
  neutral: "bg-info-soft text-info-text ring-line-strong/60",
  success: "bg-success-soft text-success-text ring-success/30",
  warning: "bg-warning-soft text-warning-text ring-warning/30",
  danger: "bg-danger-soft text-danger-text ring-danger/30",
  accent: "bg-accent-soft text-accent-text ring-accent/30",
};

const DOT: Record<BadgeTone, string> = {
  neutral: "bg-info",
  success: "bg-success",
  warning: "bg-warning",
  danger: "bg-danger",
  accent: "bg-accent",
};

export function Badge({
  tone = "neutral",
  dot = false,
  icon,
  className,
  children,
  ...rest
}: {
  tone?: BadgeTone;
  dot?: boolean;
  icon?: ReactNode;
  className?: string;
  children: ReactNode;
} & Record<`data-${string}`, string | undefined>) {
  return (
    <span
      className={cn(
        "inline-flex items-center gap-1.5 whitespace-nowrap rounded-full px-2.5 py-0.5 text-xs font-medium ring-1 ring-inset",
        TONE[tone],
        className,
      )}
      {...rest}
    >
      {dot && <span className={cn("h-1.5 w-1.5 rounded-full", DOT[tone])} aria-hidden="true" />}
      {icon}
      {children}
    </span>
  );
}
