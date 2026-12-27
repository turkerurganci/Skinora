"use client";

import { useState } from "react";
import { useTranslations, useLocale } from "next-intl";
import type { TransactionDetailDispute } from "@/lib/api/transactions";
import { formatDateTime } from "@/lib/utils/format";
import { DisputeType } from "@/types/enums";
import { DisputeModal } from "./DisputeModal";
import { tDynamicOrKey } from "@/lib/i18n/dynamicKey";

export interface DisputeBlockProps {
  transactionId: string;
  dispute: TransactionDetailDispute;
  isSuspended: boolean;
}

/**
 * 04 §7.3 — Aktif dispute aktif olduğunda ek bölüm: tür, durum, otomatik
 * kontrol sonucu, eylem butonları.
 *
 * T92 — "TX Hash Gir" ve "Admin'e İlet" butonları artık aktif. Tıklanınca
 * DisputeModal'ı `existingDispute` modunda açar (DisputeForm step 2'den
 * devam eder). Sunucudan gelen `canSubmitTxHash` / `canEscalate` flag'leri
 * butonların görünürlüğünü ve aktivasyonunu yönetir.
 */
export function DisputeBlock({ transactionId, dispute, isSuspended }: DisputeBlockProps) {
  const t = useTranslations("transactionDetail.dispute");
  const locale = useLocale();
  const [modalOpen, setModalOpen] = useState(false);

  const anyActionShown = dispute.canSubmitTxHash || dispute.canEscalate;

  return (
    <section className="space-y-2 rounded-[var(--radius-card)] border border-warning/30 bg-warning-soft p-4">
      <h2 className="text-base font-semibold text-warning-text">{t("title")}</h2>
      <dl className="grid grid-cols-1 gap-2 text-sm sm:grid-cols-2">
        <div>
          <dt className="text-fg-muted">{t("type")}</dt>
          <dd className="text-fg">{tDynamicOrKey(t, `types.${dispute.type}`)}</dd>
        </div>
        <div>
          <dt className="text-fg-muted">{t("status")}</dt>
          <dd className="text-fg">{tDynamicOrKey(t, `statuses.${dispute.status}`)}</dd>
        </div>
        <div>
          <dt className="text-fg-muted">{t("createdAt")}</dt>
          <dd className="text-fg">{formatDateTime(dispute.createdAt, locale)}</dd>
        </div>
        {dispute.autoCheckResult && (
          <div className="sm:col-span-2">
            <dt className="text-fg-muted">{t("autoCheckResult")}</dt>
            <dd className="rounded-[var(--radius-control)] bg-surface p-2 text-fg">
              {dispute.autoCheckResult}
            </dd>
          </div>
        )}
      </dl>
      {anyActionShown && (
        <div className="flex flex-wrap gap-2">
          {dispute.canSubmitTxHash && (
            <button
              type="button"
              disabled={isSuspended}
              data-track="DISPUTE_OPEN"
              onClick={() => setModalOpen(true)}
              className="rounded-[var(--radius-control)] border border-warning/30 bg-surface px-3 py-1.5 text-sm font-medium text-warning-text hover:bg-warning-soft disabled:cursor-not-allowed disabled:opacity-60"
            >
              {t("submitTxHash")}
            </button>
          )}
          {dispute.canEscalate && (
            <button
              type="button"
              disabled={isSuspended}
              data-track="DISPUTE_OPEN"
              onClick={() => setModalOpen(true)}
              className="rounded-[var(--radius-control)] bg-orange-600 px-3 py-1.5 text-sm font-medium text-white hover:bg-orange-700 disabled:cursor-not-allowed disabled:opacity-60"
            >
              {t("escalate")}
            </button>
          )}
        </div>
      )}
      <DisputeModal
        open={modalOpen}
        transactionId={transactionId}
        existingDispute={{
          disputeId: dispute.id,
          type: dispute.type as DisputeType,
          autoCheckMessage: dispute.autoCheckResult ?? null,
          canSubmitTxHash: dispute.canSubmitTxHash,
          canEscalate: dispute.canEscalate,
        }}
        onClose={() => setModalOpen(false)}
      />
    </section>
  );
}
