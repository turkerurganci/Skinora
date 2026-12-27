"use client";

import { useEffect, useId, useRef, useState } from "react";
import { useTranslations } from "next-intl";
import type { HelpKey } from "@/lib/monitoring/catalog";
import { tDynamicOrKey } from "@/lib/i18n/dynamicKey";
import { cn } from "@/lib/utils/cn";

const WIDTH = 320;
const MARGIN = 12;
const PARTS = ["what", "how", "action"] as const;

/**
 * T172s — the "?" next to every number, chart and section: what it means, how
 * it is worked out, what to do about it. A plain button (keyboard, touch); it
 * stays open while the data behind it refreshes, and closes with Esc, a second
 * press or a click elsewhere.
 */
export function HelpTip({
  topic,
  label,
  className,
}: {
  topic: HelpKey;
  /** Visible name of the thing being explained. */
  label: string;
  className?: string;
}) {
  const t = useTranslations("adminMonitoring");
  const id = useId();
  const rootRef = useRef<HTMLSpanElement>(null);
  const [open, setOpen] = useState(false);
  const [box, setBox] = useState({ left: 0, width: WIDTH });

  useEffect(() => {
    if (!open) return;
    const onPointer = (event: MouseEvent) => {
      if (!rootRef.current?.contains(event.target as Node)) setOpen(false);
    };
    const onKey = (event: KeyboardEvent) => {
      if (event.key === "Escape") setOpen(false);
    };
    document.addEventListener("mousedown", onPointer);
    document.addEventListener("keydown", onKey);
    return () => {
      document.removeEventListener("mousedown", onPointer);
      document.removeEventListener("keydown", onKey);
    };
  }, [open]);

  function toggle() {
    const rect = rootRef.current?.getBoundingClientRect();
    if (!open && rect) {
      // Keep the whole box inside the window, also at 360 px.
      const viewport = document.documentElement.clientWidth || WIDTH + 2 * MARGIN;
      const width = Math.min(WIDTH, viewport - 2 * MARGIN);
      const left = Math.min(Math.max(rect.left, MARGIN), viewport - MARGIN - width);
      setBox({ left: left - rect.left, width });
    }
    setOpen((value) => !value);
  }

  return (
    <span ref={rootRef} className={cn("relative inline-flex", className)}>
      <button
        type="button"
        onClick={toggle}
        aria-expanded={open}
        aria-controls={open ? id : undefined}
        aria-label={t("help.button", { topic: label })}
        className={cn(
          "inline-flex h-5 w-5 items-center justify-center rounded-full border text-[11px] font-semibold leading-none transition-colors",
          open
            ? "border-accent bg-accent-soft text-accent-text"
            : "border-line-strong text-fg-subtle hover:border-accent hover:text-accent-text",
        )}
      >
        ?
      </button>
      {open && (
        <span
          id={id}
          role="note"
          style={{ left: box.left, width: box.width }}
          className="absolute top-7 z-30 block rounded-[var(--radius-control)] border border-line-strong bg-raised p-4 text-left text-sm font-normal normal-case tracking-normal shadow-raised"
        >
          <span className="mb-2 block font-semibold text-fg">{label}</span>
          {PARTS.map((part) => (
            <span key={part} className="mt-2 block leading-relaxed text-fg-muted">
              <span className="block text-xs font-semibold text-fg">{t(`help.${part}`)}</span>
              {tDynamicOrKey(t, `helpTopics.${topic}.${part}`)}
            </span>
          ))}
        </span>
      )}
    </span>
  );
}
