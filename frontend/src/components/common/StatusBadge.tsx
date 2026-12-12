import { useTranslations } from "next-intl";
import { TransactionStatus } from "@/types/enums";
import { Badge } from "@/components/ui/Badge";
import {
  STATUS_TONE,
  isTerminal,
  isViewerTurn,
  type ViewerRole,
} from "@/lib/transactions/roleStatus";

export type ExtendedStatus = TransactionStatus | "EMERGENCY_HOLD";

export interface StatusBadgeProps {
  status: ExtendedStatus;
  /**
   * T172i — rol bilen etiket (tur Orta 12). Verilirse `statusRole.<rol>.<durum>`
   * metni gösterilir ve sıra izleyicideyse rozet vurgu renginde olur. Verilmezse
   * (admin ekranları) tarafsız `status.<durum>` metni kalır.
   */
  role?: ViewerRole | null;
  /**
   * Süre dolmuş, arka uç henüz kapatmamış: rol metni yerine tarafsız aşama adı
   * yazılır ve rozet vurgu taşımaz (sıra kimsede değil).
   */
  expired?: boolean;
  className?: string;
  /** Optional test hook (T107 E2E). `data-status` carries the raw enum value
   *  regardless; pass `testId` where a stable selector is needed (detail header). */
  testId?: string;
}

export function StatusBadge({ status, role, expired, className, testId }: StatusBadgeProps) {
  const t = useTranslations("status");
  const tRole = useTranslations("statusRole");
  const lapsed = Boolean(expired) && !isTerminal(status) && status !== "EMERGENCY_HOLD";
  const yourTurn = !lapsed && isViewerTurn(status, role);
  // Süresi dolmuşta rol metni ("Eşyayı gönderin") eylem gibi okunur; tarafsız aşama adı kalır.
  const label = lapsed || !role ? t(status) : tRole(`${role}.${status}`);
  return (
    <Badge
      tone={lapsed ? "neutral" : yourTurn ? "accent" : STATUS_TONE[status]}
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
