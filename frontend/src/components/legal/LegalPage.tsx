"use client";

import type { ReactNode } from "react";
import Link from "next/link";
import { useFormatter, useLocale, useTranslations } from "next-intl";
import { ArrowLeft } from "lucide-react";
import { Footer } from "@/components/layout/Footer";
import { Header } from "@/components/layout/Header";
import { cn } from "@/lib/utils/cn";
import { tDynamic } from "@/lib/i18n/dynamicKey";
import {
  LEGAL_TEXT_DATE,
  MARKETPLACE_TEXT_IN_FORCE,
  isOperatorInfoComplete,
} from "@/lib/legal/operator";
import { LegalBody } from "./LegalBody";
import { OperatorInfoBlock } from "./OperatorInfoBlock";
import { useOperatorValues } from "./useOperatorValues";

export interface LegalPageProps {
  /** Translation namespace for this page, e.g. "legal.privacy". */
  namespace: "legal.privacy" | "legal.terms" | "legal.support";
  /** Ordered section ids resolved against `${namespace}.sections.${id}.{heading,body}`. */
  sectionKeys: readonly string[];
  /**
   * T167 — optional content rendered under a section's body, keyed by section
   * id (the support page's MASAK section carries lists and live addresses that
   * a single paragraph cannot hold).
   */
  sectionExtras?: Readonly<Record<string, ReactNode>>;
  /** T168 — list the sections at the top (long documents: terms, privacy). */
  showContents?: boolean;
  /** T172i — başlığın altına konacak blok (destek sayfasının iletişim kartı). */
  topSlot?: ReactNode;
}

/**
 * Shared public legal/help page shell (WP13, completed in T168). Renders a
 * localized title, the DRAFT notice (while the operator's identity is not
 * filled in — owner decision 2026-10-21, `lib/legal/operator.ts`), the
 * "last updated" date, an intro, an optional contents list, the ordered
 * sections and the operator block.
 *
 * Every intro/body receives the operator values ({legalName}, {address},
 * {courtVenue}, {supportEmail}, …) so a text can name the operator; an empty
 * field shows the "company details to be added" marker. Bodies use the
 * {@link LegalBody} conventions (blank line = paragraph, `- ` = list item).
 */
export function LegalPage({
  namespace,
  sectionKeys,
  sectionExtras,
  showContents = false,
  topSlot,
}: LegalPageProps) {
  const t = useTranslations(namespace);
  const tCommon = useTranslations("legal");
  const locale = useLocale();
  const format = useFormatter();
  const values = useOperatorValues();
  const draft = !isOperatorInfoComplete();

  const heading = (key: string) => tDynamic(t, `sections.${key}.heading`, key, values);

  return (
    <div className="flex min-h-screen flex-col bg-bg">
      <Header />

      <main id="main" className="relative flex-1">
        <div
          aria-hidden="true"
          className="hero-glow pointer-events-none absolute inset-x-0 top-0 h-72"
        />
        <div className="relative mx-auto w-full max-w-6xl px-4 py-10 sm:px-6 sm:py-14">
          <Link
            href={`/${locale}`}
            className="inline-flex items-center gap-1.5 text-sm text-fg-subtle transition-colors hover:text-fg"
          >
            <ArrowLeft className="h-4 w-4" aria-hidden="true" />
            {tCommon("backToHome")}
          </Link>

          <h1 className="mt-5 text-3xl font-semibold tracking-[-0.02em] text-fg sm:text-4xl">
            {t("title")}
          </h1>

          <p className="mt-2 text-sm text-fg-subtle" data-testid="legal-last-updated">
            {tCommon("lastUpdated", {
              date: format.dateTime(new Date(`${LEGAL_TEXT_DATE}T00:00:00Z`), {
                dateStyle: "long",
                timeZone: "UTC",
              }),
            })}
          </p>

          {draft && (
            <p
              className="mt-5 max-w-3xl rounded-[10px] border border-warning/30 bg-warning-soft p-3.5 text-sm text-warning-text"
              role="note"
              data-testid="legal-draft-notice"
            >
              {tCommon("draftNotice")}
            </p>
          )}

          {topSlot && <div className="mt-8">{topSlot}</div>}

          <div
            className={cn(
              "mt-8 gap-10",
              showContents && "lg:grid lg:grid-cols-[240px_minmax(0,1fr)]",
            )}
          >
            {showContents && (
              <nav aria-label={tCommon("contents")} className="mb-8 lg:mb-0">
                <div className="surface-card p-4 lg:sticky lg:top-24 lg:max-h-[calc(100vh-8rem)] lg:overflow-y-auto">
                  <p className="text-xs font-semibold uppercase tracking-[0.14em] text-fg-subtle">
                    {tCommon("contents")}
                  </p>
                  <ol className="mt-3 space-y-0.5 text-sm">
                    {sectionKeys.map((key, i) => (
                      <li key={key}>
                        <a
                          href={`#${key}`}
                          className="flex gap-2 rounded-[var(--radius-control)] px-2 py-1.5 text-fg-muted transition-colors hover:bg-surface-2 hover:text-fg"
                        >
                          <span className="num w-5 shrink-0 text-fg-subtle">{i + 1}</span>
                          <span>{heading(key)}</span>
                        </a>
                      </li>
                    ))}
                  </ol>
                </div>
              </nav>
            )}

            <article className="max-w-3xl">
              <div className="text-[15px] leading-relaxed text-fg-muted">
                <LegalBody text={t("intro", values)} />
              </div>
              <div className="mt-10 space-y-10">
                {sectionKeys.map((key, i) => (
                  <section key={key} id={key} className="scroll-mt-24 border-t border-line pt-8">
                    <h2 className="flex items-baseline gap-3 text-xl font-semibold tracking-[-0.01em] text-fg">
                      {showContents && (
                        <span className="num text-sm font-medium text-accent-text">{i + 1}.</span>
                      )}
                      {heading(key)}
                    </h2>
                    {key === "marketplace" && !MARKETPLACE_TEXT_IN_FORCE && (
                      <p
                        className="mt-3 rounded-[10px] border border-warning/30 bg-warning-soft p-3.5 text-sm text-warning-text"
                        role="note"
                        data-testid="legal-marketplace-draft"
                      >
                        {tCommon("marketplaceDraft")}
                      </p>
                    )}
                    <div className="text-[15px] leading-relaxed text-fg-muted">
                      <LegalBody text={tDynamic(t, `sections.${key}.body`, key, values)} />
                    </div>
                    {sectionExtras?.[key]}
                  </section>
                ))}
              </div>
              <OperatorInfoBlock />
            </article>
          </div>
        </div>
      </main>

      <Footer />
    </div>
  );
}
