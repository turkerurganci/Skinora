"use client";

import { useEffect, useState } from "react";
import { useTranslations } from "next-intl";
import { cn } from "@/lib/utils/cn";

/**
 * T172i kriter 2 — iskelet 3 sn'den uzun sürerse metin (tur Düşük 18).
 * İskeletin altına konur; o süreye kadar hiçbir şey göstermez.
 */
export function SlowLoadingHint({
  className,
  delayMs = 3000,
  text,
}: {
  className?: string;
  delayMs?: number;
  /** Genel metnin yerine; neyin beklendiği biliniyorsa. */
  text?: string;
}) {
  const t = useTranslations("common");
  const [visible, setVisible] = useState(false);
  useEffect(() => {
    const id = window.setTimeout(() => setVisible(true), delayMs);
    return () => window.clearTimeout(id);
  }, [delayMs]);
  if (!visible) return null;
  return (
    <p
      className={cn("animate-fade-in text-center text-sm text-fg-muted", className)}
      aria-live="polite"
    >
      {text ?? t("slowLoading")}
    </p>
  );
}
