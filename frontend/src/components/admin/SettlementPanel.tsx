"use client";

import type { ReactNode } from "react";
import { useLocale, useTranslations } from "next-intl";
import type { AdminTxSettlement } from "@/lib/api/admin";
import type { ClearSettlementBlocker } from "@/lib/admin/settlement";
import { tDynamic } from "@/lib/i18n/dynamicKey";
import { formatDateTime } from "@/lib/utils/format";

function Row({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="flex items-start justify-between gap-3 py-1 text-sm">
      <dt className="text-gray-500">{label}</dt>
      <dd className="text-right font-medium text-gray-900">{children}</dd>
    </div>
  );
}

/** Localized label for a `SettlementReviewReasons` code; an unmapped code shows itself. */
export function useSettlementReasonLabel(): (code: string) => string {
  const ts = useTranslations("adminTransactions.settlement");
  return (code) => tDynamic(ts, `reasons.${code}.label`, ts("unknownReason", { code }));
}

export interface SettlementPanelProps {
  settlement: AdminTxSettlement;
  /** Why the AD32 button is absent on an open escalation (hold, dispute, permission). */
  blocker: ClearSettlementBlocker | null;
}

/**
 * T172l — the settlement re-check (02 §4.5.1) on the S16 admin detail
 * (04 §8.5, 07 §9.7 `settlement`): payout window, whether and why the check
 * escalated (localized code + what the check itself recorded), and who closed
 * it. Read-only; the AD32 button lives in the action rail.
 */
export function SettlementPanel({ settlement: s, blocker }: SettlementPanelProps) {
  const ts = useTranslations("adminTransactions.settlement");
  const locale = useLocale();
  const reasonLabel = useSettlementReasonLabel();

  const reason = s.escalationReason;
  const reasonDescription = reason ? tDynamic(ts, `reasons.${reason}.description`, "") : "";
  const detailIsEarlier =
    s.escalationDetail !== null &&
    s.escalationDetailReason !== null &&
    s.escalationDetailReason !== reason;

  return (
    <section
      data-testid="settlement-panel"
      className="rounded-lg border border-gray-200 bg-white p-4 shadow-sm"
    >
      <div className="mb-3 flex flex-wrap items-center justify-between gap-2">
        <h2 className="text-sm font-semibold text-gray-900">{ts("title")}</h2>
        {s.awaitingAdmin && (
          <span
            data-testid="settlement-awaiting-badge"
            className="rounded bg-amber-100 px-1.5 py-0.5 text-[10px] font-semibold uppercase text-amber-800"
          >
            {ts("awaitingBadge")}
          </span>
        )}
      </div>
      <dl>
        <Row label={ts("payoutEligibleAt")}>
          {s.payoutEligibleAt ? formatDateTime(s.payoutEligibleAt, locale) : "—"}
        </Row>
        <Row label={ts("escalatedAt")}>
          {s.escalatedAt ? formatDateTime(s.escalatedAt, locale) : ts("notEscalated")}
        </Row>
        {reason && <Row label={ts("reason")}>{reasonLabel(reason)}</Row>}
        <Row label={ts("verifiedAt")}>
          {s.verifiedAt ? formatDateTime(s.verifiedAt, locale) : ts("notVerified")}
        </Row>
        {s.verifiedAt && (
          <Row label={ts("closedBy")}>
            {s.clearedByAdmin ? (
              <span className="flex flex-col items-end">
                <span>{s.clearedByAdmin.displayName}</span>
                {s.clearedByAdmin.steamId && (
                  <span className="font-mono text-xs font-normal text-gray-500">
                    {s.clearedByAdmin.steamId}
                  </span>
                )}
              </span>
            ) : (
              ts("closedByCheck")
            )}
          </Row>
        )}
        {s.deliveryReversedAt && (
          <Row label={ts("reversedAt")}>{formatDateTime(s.deliveryReversedAt, locale)}</Row>
        )}
      </dl>

      {reason && (
        <div className="mt-3 flex flex-col gap-2 border-t border-gray-100 pt-3 text-xs">
          {reasonDescription && <p className="text-gray-600">{reasonDescription}</p>}
          <div>
            <p className="mb-1 font-medium text-gray-700">{ts("recordedDetail")}</p>
            {s.escalationDetail ? (
              <>
                <p
                  data-testid="settlement-detail"
                  className="break-words rounded bg-gray-50 px-2 py-1 font-mono text-gray-700"
                >
                  {s.escalationDetail}
                </p>
                {detailIsEarlier && (
                  <p className="mt-1 text-gray-500">
                    {ts("detailFromEarlierReason", {
                      reason: reasonLabel(s.escalationDetailReason!),
                    })}
                  </p>
                )}
              </>
            ) : (
              <p className="text-gray-500">{ts("detailMissing")}</p>
            )}
          </div>
        </div>
      )}

      {blocker && (
        <p
          data-testid="settlement-blocker"
          className="mt-3 rounded-md border border-amber-200 bg-amber-50 px-3 py-2 text-xs text-amber-900"
        >
          {ts(`blockers.${blocker}`)}
        </p>
      )}
    </section>
  );
}
