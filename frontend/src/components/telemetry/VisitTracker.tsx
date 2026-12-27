"use client";

import { useEffect } from "react";
import { usePathname } from "next/navigation";
import { useLocale } from "next-intl";
import { startTracker, trackPage } from "@/lib/telemetry/tracker";

/** T172s — records the visit (04 §8.12, privacy notice). Renders nothing. */
export function VisitTracker() {
  const pathname = usePathname();
  const locale = useLocale();

  useEffect(() => {
    // Never stopped on unmount: a language switch remounts this layout and the
    // visit goes on.
    startTracker();
    if (pathname) trackPage(pathname, locale);
  }, [pathname, locale]);

  return null;
}
