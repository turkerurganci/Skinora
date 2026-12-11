"use client";

import type { ReactNode } from "react";
import { cn } from "@/lib/utils/cn";

export type InfoScreenTone = "info" | "warning" | "danger" | "success";

export interface InfoScreenProps {
  tone?: InfoScreenTone;
  icon?: ReactNode;
  title: string;
  description?: ReactNode;
  children?: ReactNode;
  actions?: ReactNode;
  className?: string;
}

/** T172i — `/auth/*` bilgi ekranları: markalı kart, tonlu ikon dairesi. */
const TONE_STYLES: Record<InfoScreenTone, { bar: string; iconWrap: string }> = {
  info: { bar: "bg-accent", iconWrap: "bg-accent-soft text-accent-text" },
  warning: { bar: "bg-warning", iconWrap: "bg-warning-soft text-warning-text" },
  danger: { bar: "bg-danger", iconWrap: "bg-danger-soft text-danger-text" },
  success: { bar: "bg-success", iconWrap: "bg-success-soft text-success-text" },
};

export function InfoScreen({
  tone = "info",
  icon,
  title,
  description,
  children,
  actions,
  className,
}: InfoScreenProps) {
  const palette = TONE_STYLES[tone];

  return (
    <section
      role="region"
      aria-labelledby="auth-info-title"
      className={cn(
        "surface-card relative mx-auto w-full max-w-md overflow-hidden p-7 shadow-raised sm:p-8",
        className,
      )}
    >
      <div aria-hidden="true" className={cn("absolute inset-x-0 top-0 h-0.5", palette.bar)} />
      {icon && (
        <div
          aria-hidden="true"
          className={cn(
            "mb-5 inline-flex h-12 w-12 items-center justify-center rounded-2xl [&>svg]:h-6 [&>svg]:w-6",
            palette.iconWrap,
          )}
        >
          {icon}
        </div>
      )}
      <h1 id="auth-info-title" className="text-xl font-semibold tracking-[-0.01em] text-fg">
        {title}
      </h1>
      {description && (
        <div className="mt-2 text-sm leading-relaxed text-fg-muted">
          {typeof description === "string" ? <p>{description}</p> : description}
        </div>
      )}
      {children && <div className="mt-4 text-sm text-fg-muted">{children}</div>}
      {actions && (
        <div className="mt-7 flex flex-col gap-2 sm:flex-row sm:items-center">{actions}</div>
      )}
    </section>
  );
}
