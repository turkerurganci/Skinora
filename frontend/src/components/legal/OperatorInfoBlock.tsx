"use client";

import { useTranslations } from "next-intl";
import {
  OPERATOR_FIELD_ORDER,
  OPERATOR_INFO,
  SUPPORT_EMAIL,
  operatorMode,
} from "@/lib/legal/operator";

/**
 * T168 — "who runs Skinora" block at the foot of every legal page, read from
 * the single operator record (`lib/legal/operator.ts`). Empty fields show the
 * "company details to be added" marker — the block is never hidden, so a
 * missing identity is visible rather than silently absent.
 *
 * T229 — once the owner publishes the texts without the operator's details the
 * empty fields are left out and the block is a contact block.
 */
export function OperatorInfoBlock() {
  const t = useTranslations("legal.operator");
  const unnamed = operatorMode() === "unnamed";
  const fields = unnamed
    ? OPERATOR_FIELD_ORDER.filter((field) => OPERATOR_INFO[field].trim() !== "")
    : OPERATOR_FIELD_ORDER;

  return (
    <section
      id="operator"
      className="mt-10 scroll-mt-4 surface-card p-5"
      data-testid="legal-operator-block"
    >
      <h2 className="text-base font-semibold text-fg">
        {unnamed ? t("contactHeading") : t("heading")}
      </h2>
      <dl className="mt-3 grid grid-cols-1 gap-x-4 gap-y-2 text-sm sm:grid-cols-[12rem_1fr]">
        {fields.map((field) => {
          const value = OPERATOR_INFO[field].trim();
          return (
            <div key={field} className="contents">
              <dt className="font-medium text-fg-muted">{t(`fields.${field}`)}</dt>
              <dd
                className={value === "" ? "italic text-warning-text" : "text-fg"}
                data-testid={`operator-${field}`}
              >
                {value === "" ? t("pending") : value}
              </dd>
            </div>
          );
        })}
        <div className="contents">
          <dt className="font-medium text-fg-muted">{t("fields.email")}</dt>
          <dd className="text-fg">
            <a href={`mailto:${SUPPORT_EMAIL}`} className="text-accent-text hover:underline">
              {SUPPORT_EMAIL}
            </a>
          </dd>
        </div>
      </dl>
    </section>
  );
}
