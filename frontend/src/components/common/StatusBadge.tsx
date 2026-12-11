import { useTranslations } from "next-intl";
import { TransactionStatus } from "@/types/enums";
import { Badge } from "@/components/ui/Badge";
import { STATUS_TONE, isViewerTurn, type ViewerRole } from "@/lib/transactions/roleStatus";

export type ExtendedStatus = TransactionStatus | "EMERGENCY_HOLD";

export interface StatusBadgeProps {
  status: ExtendedStatus;
  /**
   * T172i — rol bilen etiket (tur Orta 12). Verilirse `statusRole.<rol>.<durum>`
   * metni gösterilir ve sıra izleyicideyse rozet vurgu renginde olur. Verilmezse
   * (admin ekranları) tarafsız `status.<durum>` metni kalır.
   */
  role?: ViewerRole | null;
  className?: string;
  /** Optional test hook (T107 E2E). `data-status` carries the raw enum value
   *  regardless; pass `testId` where a stable selector is needed (detail header). */
  testId?: string;
}

export function StatusBadge({ status, role, className, testId }: StatusBadgeProps) {
  const t = useTranslations("status");
  const tRole = useTranslations("statusRole");
  const yourTurn = isViewerTurn(status, role);
  const label = role ? tRole(`${role}.${status}`) : t(status);
  return (
    <Badge
      tone={yourTurn ? "accent" : STATUS_TONE[status]}
      dot
      className={className}
      data-testid={testId}
      data-status={status}
      data-your-turn={yourTurn ? "true" : undefined}
    >
      {label}
    </Badge>
  );
}
