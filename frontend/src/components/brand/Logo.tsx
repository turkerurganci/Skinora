import { cn } from "@/lib/utils/cn";

/**
 * T172i — Skinora işareti: kalkan + anahtar deliği ("emanet kasası").
 * Tek renk, 16 px'te okunur. Renk `currentColor` değil, vurgu belirteci;
 * anahtar deliği vurgu üstü metin rengiyle oyulur.
 */
export function LogoMark({ className, title }: { className?: string; title?: string }) {
  return (
    <svg
      viewBox="0 0 32 32"
      className={cn("h-7 w-7 shrink-0", className)}
      role={title ? "img" : undefined}
      aria-hidden={title ? undefined : true}
      aria-label={title}
    >
      <path
        d="M16 2.5 27.5 6.6v8.9c0 7-4.9 12.2-11.5 14.2C9.4 27.7 4.5 22.5 4.5 15.5V6.6L16 2.5Z"
        fill="var(--sk-accent)"
      />
      <path
        d="M16 5.6 24.6 8.7v6.8c0 5.3-3.5 9.3-8.6 11.1-5.1-1.8-8.6-5.8-8.6-11.1V8.7L16 5.6Z"
        fill="none"
        stroke="var(--sk-accent-fg)"
        strokeOpacity="0.35"
        strokeWidth="1"
      />
      <circle cx="16" cy="13.6" r="3.1" fill="var(--sk-accent-fg)" />
      <path d="M14.7 15.6h2.6l.9 5.6h-4.4l.9-5.6Z" fill="var(--sk-accent-fg)" />
    </svg>
  );
}

export function Logo({ className, markClassName }: { className?: string; markClassName?: string }) {
  return (
    <span className={cn("inline-flex items-center gap-2", className)}>
      <LogoMark className={markClassName} />
      <span className="text-[1.15rem] font-semibold tracking-[-0.02em] text-fg">Skinora</span>
    </span>
  );
}
