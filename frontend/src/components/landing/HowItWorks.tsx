"use client";

import { useTranslations } from "next-intl";
import { BadgeCheck, FilePlus2, Landmark, Send } from "lucide-react";
import { cn } from "@/lib/utils/cn";

export interface HowItWorksProps {
  className?: string;
}

const STEPS = [
  { key: "sellerStarts", icon: FilePlus2 },
  { key: "paymentEscrowed", icon: Landmark },
  { key: "sellerDelivers", icon: Send },
  { key: "autoSettle", icon: BadgeCheck },
] as const;

export function HowItWorks({ className }: HowItWorksProps) {
  const t = useTranslations("landing.howItWorks");

  return (
    <section
      id="how-it-works"
      className={cn("scroll-mt-20 border-t border-line px-4 py-20 sm:px-6", className)}
      aria-labelledby="how-it-works-title"
    >
      <div className="mx-auto max-w-6xl">
        <SectionHeading
          id="how-it-works-title"
          eyebrow={t("eyebrow")}
          title={t("title")}
          lead={t("lead")}
        />
        <ol className="mt-12 grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
          {STEPS.map(({ key, icon: Icon }, index) => (
            <li key={key} className="surface-card relative p-6">
              <div className="flex items-center justify-between">
                <span className="inline-flex h-10 w-10 items-center justify-center rounded-xl bg-accent-soft text-accent-text">
                  <Icon className="h-5 w-5" aria-hidden="true" />
                </span>
                <span className="num text-sm font-semibold text-fg-subtle">0{index + 1}</span>
              </div>
              <h3 className="mt-5 text-base font-semibold text-fg">{t(`steps.${key}.title`)}</h3>
              <p className="mt-2 text-sm leading-relaxed text-fg-muted">
                {t(`steps.${key}.description`)}
              </p>
            </li>
          ))}
        </ol>
      </div>
    </section>
  );
}

export function SectionHeading({
  id,
  eyebrow,
  title,
  lead,
  center = true,
}: {
  id?: string;
  eyebrow?: string;
  title: string;
  lead?: string;
  center?: boolean;
}) {
  return (
    <div className={cn("max-w-2xl", center && "mx-auto text-center")}>
      {eyebrow && (
        <p className="text-xs font-semibold uppercase tracking-[0.16em] text-accent-text">
          {eyebrow}
        </p>
      )}
      <h2 id={id} className="mt-3 text-2xl font-semibold tracking-[-0.02em] text-fg sm:text-[2rem]">
        {title}
      </h2>
      {lead && <p className="mt-3 text-base leading-relaxed text-fg-muted">{lead}</p>}
    </div>
  );
}
