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

/**
 * Süresi dolmuş ama arka uç henüz kapatmamış işlem (zaman aşımı işi birkaç
 * dakika sonra durumu CANCELLED_TIMEOUT yapar). Bu aralıkta işlem kimsenin
 * hamlesi değildir; panel onu yapılacak iş gibi göstermez.
 */
export function isDeadlinePassed(
  activeTimeout: { expiresAt: string } | null | undefined,
  now: number = Date.now(),
): boolean {
  if (!activeTimeout) return false;
  const deadline = Date.parse(activeTimeout.expiresAt);
  return Number.isFinite(deadline) && deadline <= now;
}

/** Sıra izleyicide ve süre dolmamış: yalnız bunlar "senin hamlen"dir. */
export function isActionableForViewer(
  item: {
    status: StatusKey;
    userRole: ViewerRole | null | undefined;
    activeTimeout?: { expiresAt: string } | null;
  },
  now: number = Date.now(),
): boolean {
  return isViewerTurn(item.status, item.userRole) && !isDeadlinePassed(item.activeTimeout, now);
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
