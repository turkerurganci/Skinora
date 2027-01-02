import { useTranslations } from "next-intl";
import { StatusBadge, type BadgeRefundStatus, type ExtendedStatus } from "@/components/common";
import { CopyButton } from "@/components/common";
import type { ViewerRole } from "@/lib/transactions/roleStatus";

export interface DetailHeaderProps {
  id: string;
  status: ExtendedStatus;
  /** T172i (Düşük 16) — the item is the title; the id is secondary. */
  itemName?: string | null;
  /** Role-aware badge label ("Ödemeni bekliyor" rather than the raw stage). */
  role?: ViewerRole | null;
  /** T231 — what the badge of a REFUNDED transaction may claim. */
  refundStatus?: BadgeRefundStatus;
}

/**
 * 04 §7.3 sabit layout — başlık satırı. T172i: the item name is the heading,
 * the short id sits under it with a copy button (support and dispute lookups
 * still need it), and the status badge speaks to the viewer's role.
 */
export function DetailHeader({ id, status, itemName, role, refundStatus }: DetailHeaderProps) {
  const t = useTranslations("transactionDetail.header");
  const shortId = id.slice(0, 8);
  return (
    <div className="flex flex-wrap items-start justify-between gap-3">
      <div className="min-w-0 space-y-1">
        <h1 className="text-2xl font-semibold tracking-tight text-fg sm:text-3xl">
          {itemName || t("title", { id: shortId })}
        </h1>
        <p className="flex items-center gap-1.5 text-xs text-fg-subtle" title={id}>
          <span>
            {t("idLabel")} <span className="font-mono">#{shortId}</span>
          </span>
          <CopyButton value={id} label={t("copyId")} />
          {role && (
            <>
              <span aria-hidden="true">·</span>
              <span>{t(`youAre.${role}`)}</span>
            </>
          )}
        </p>
      </div>
      <StatusBadge
        status={status}
        role={role ?? null}
        refundStatus={refundStatus}
        testId="tx-status-badge"
      />
    </div>
  );
}
