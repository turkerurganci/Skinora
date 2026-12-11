import { TransactionStatus } from "@/types/enums";
import type { BadgeTone } from "@/components/ui/Badge";

export type ViewerRole = "seller" | "buyer";
export type StatusKey = TransactionStatus | "EMERGENCY_HOLD";

/**
 * T172i — durum rozetinin dört ailesi (04 §11.5). 10'dan fazla pastel ton
 * yerine: süren (nötr), tamam (başarı), dikkat (uyarı), son/iptal (tehlike).
 */
export const STATUS_TONE: Record<StatusKey, BadgeTone> = {
  [TransactionStatus.CREATED]: "neutral",
  [TransactionStatus.ACCEPTED]: "neutral",
  [TransactionStatus.SELLER_CONFIRMED]: "neutral",
  [TransactionStatus.PAYMENT_RECEIVED]: "neutral",
  [TransactionStatus.ITEM_DELIVERED]: "success",
  [TransactionStatus.COMPLETED]: "success",
  [TransactionStatus.FLAGGED]: "warning",
  EMERGENCY_HOLD: "warning",
  [TransactionStatus.CANCELLED_TIMEOUT]: "danger",
  [TransactionStatus.CANCELLED_SELLER]: "danger",
  [TransactionStatus.CANCELLED_BUYER]: "danger",
  [TransactionStatus.CANCELLED_ADMIN]: "danger",
  [TransactionStatus.REFUNDED]: "danger",
};

/**
 * Sıra kimde? Tur Orta 11/12: dashboard ve rozet rolü bilmiyordu.
 * - Alıcı: kabul (CREATED), ödeme (SELLER_CONFIRMED).
 * - Satıcı: hazır onayı (ACCEPTED), eşyayı gönderme (PAYMENT_RECEIVED).
 * Diğer durumlarda sıra sistemde ya da karşı taraftadır.
 */
export function isViewerTurn(status: StatusKey, role: ViewerRole | null | undefined): boolean {
  if (!role) return false;
  if (role === "buyer") {
    return status === TransactionStatus.CREATED || status === TransactionStatus.SELLER_CONFIRMED;
  }
  return status === TransactionStatus.ACCEPTED || status === TransactionStatus.PAYMENT_RECEIVED;
}

export function isTerminal(status: StatusKey): boolean {
  return (
    status === TransactionStatus.COMPLETED ||
    status === TransactionStatus.CANCELLED_TIMEOUT ||
    status === TransactionStatus.CANCELLED_SELLER ||
    status === TransactionStatus.CANCELLED_BUYER ||
    status === TransactionStatus.CANCELLED_ADMIN ||
    status === TransactionStatus.REFUNDED
  );
}
