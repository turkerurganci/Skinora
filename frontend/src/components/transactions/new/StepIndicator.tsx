"use client";

import { Check } from "lucide-react";
import { useTranslations } from "next-intl";
import { cn } from "@/lib/utils/cn";

export interface StepIndicatorProps {
  current: 1 | 2 | 3 | 4;
  className?: string;
}

const STEPS = [1, 2, 3, 4] as const;

export function StepIndicator({ current, className }: StepIndicatorProps) {
  const t = useTranslations("newTransaction.steps");

  return (
    <ol
      className={cn("flex w-full items-center justify-between gap-2 text-xs sm:text-sm", className)}
      aria-label={t("indicatorLabel")}
    >
      {STEPS.map((step, index) => {
        const isActive = step === current;
        const isCompleted = step < current;
        const isLast = index === STEPS.length - 1;
        return (
          <li key={step} className="flex flex-1 items-center gap-2">
            <div className="flex items-center gap-2">
              <span
                aria-current={isActive ? "step" : undefined}
                className={cn(
                  "flex h-7 w-7 flex-shrink-0 items-center justify-center rounded-full border-2 font-semibold",
                  isCompleted && "border-accent bg-accent text-accent-fg",
                  isActive && "border-accent bg-accent-soft text-accent-text",
                  !isActive && !isCompleted && "border-line-strong bg-surface text-fg-subtle",
                )}
              >
                {isCompleted ? (
                  <Check className="h-4 w-4" strokeWidth={3} aria-hidden="true" />
                ) : (
                  <span className="num">{step}</span>
                )}
              </span>
              <span
                className={cn(
                  "hidden font-medium sm:inline",
                  isActive ? "text-fg" : "text-fg-subtle",
                )}
              >
                {t(`step${step}` as const)}
              </span>
            </div>
            {!isLast && (
              <div
                aria-hidden="true"
                className={cn("h-0.5 flex-1", isCompleted ? "bg-accent" : "bg-line-strong")}
              />
            )}
          </li>
        );
      })}
    </ol>
  );
}
