import { NotificationType } from "@/types/enums";
import {
  ArrowLeftRight,
  CircleCheck,
  CircleX,
  ShieldAlert,
  Store,
  TriangleAlert,
  Wallet,
  type LucideIcon,
} from "lucide-react";

/**
 * S11 ikon kategorileri (04 §7.7; "marketplace" T183 ile geldi). The backend
 * `NotificationType` values (07 §8.1 / 06 §2.13) are projected onto these
 * categories so the row UI renders the canonical icon set.
 *
 * Frontend-only mapping by design (T95 scope decision): keeps the API
 * contract untouched and centralises icon edits when the type list grows.
 *
 * `Record<NotificationType, …>` is the guard: adding a type to the enum without
 * classifying it here is a compile error, so the mapping cannot silently lag
 * behind the catalogue.
 */
export type NotificationIconCategory =
  | "transactionUpdate"
  | "payment"
  | "warning"
  | "completion"
  | "cancellation"
  | "flag"
  | "marketplace";

const CATEGORY_BY_TYPE: Record<NotificationType, NotificationIconCategory> = {
  [NotificationType.TRANSACTION_INVITE]: "transactionUpdate",
  [NotificationType.BUYER_ACCEPTED]: "transactionUpdate",
  // v3.0 — the seller is now expected to send the item directly to the buyer.
  // Replaces TRADE_OFFER_SENT_TO_BUYER and keeps its 🔄 flow-update icon.
  [NotificationType.DELIVERY_EXPECTED]: "transactionUpdate",
  // P2P-DeliveryPollingJob — the buyer's side of the same step: the item seems
  // to have arrived, confirm receipt. A 🔄 flow update like its seller twin.
  [NotificationType.DELIVERY_DETECTED]: "transactionUpdate",

  // v3.0 — replaces ITEM_ESCROWED, but not its icon: what opens here is the
  // payment window (the deposit address is revealed), so this is a 💰 row.
  [NotificationType.PAYMENT_WINDOW_OPEN]: "payment",
  [NotificationType.PAYMENT_RECEIVED]: "payment",
  [NotificationType.SELLER_PAYMENT_SENT]: "payment",
  [NotificationType.PAYMENT_INCORRECT]: "payment",
  [NotificationType.LATE_PAYMENT_REFUNDED]: "payment",
  [NotificationType.PAYMENT_REFUNDED]: "payment",

  // Backlog F7Gate-EventsWithoutConsumer — a payout outcome on the seller's own
  // sale, so it reads as a 💰 row next to SELLER_PAYMENT_SENT.
  [NotificationType.PAYOUT_ISSUE_RESOLVED]: "payment",

  [NotificationType.INSUFFICIENT_PAYMENT]: "payment",
  [NotificationType.OVERPAYMENT_REFUNDED]: "payment",
  [NotificationType.WRONG_TOKEN_REFUND]: "payment",

  [NotificationType.TIMEOUT_WARNING]: "warning",
  [NotificationType.EMERGENCY_HOLD_APPLIED]: "warning",
  [NotificationType.ACCOUNT_SUSPENDED]: "warning",
  [NotificationType.ADMIN_PLATFORM_OUTAGE]: "warning",
  [NotificationType.ADMIN_RECONCILIATION_MISMATCH]: "warning",
  [NotificationType.ADMIN_PAYMENT_OUTCOME_UNKNOWN]: "warning",
  // T172g — the buyer must act (save a new trade link) or delivery and payout
  // stay blocked, so it is a ⚠ row rather than a 🔄 flow update.
  [NotificationType.BUYER_TRADE_URL_INVALID]: "warning",

  [NotificationType.TRANSACTION_COMPLETED]: "completion",

  [NotificationType.TRANSACTION_CANCELLED]: "cancellation",

  [NotificationType.EMERGENCY_HOLD_RELEASED]: "transactionUpdate",
  [NotificationType.ACCOUNT_UNSUSPENDED]: "transactionUpdate",

  [NotificationType.TRANSACTION_FLAGGED]: "flag",
  [NotificationType.FLAG_RESOLVED]: "flag",
  [NotificationType.DISPUTE_RESULT]: "flag",
  [NotificationType.ADMIN_FLAG_ALERT]: "flag",
  [NotificationType.ADMIN_ESCALATION]: "flag",
  [NotificationType.ADMIN_PAYMENT_FAILURE]: "flag",

  // T183 — marketplace. New business gets the shop icon; a type the reader must
  // act on, pay for or lost something with keeps the icon that already says so.
  [NotificationType.MARKET_ORDER_RECEIVED]: "marketplace",
  [NotificationType.MARKET_LISTING_APPROVED]: "marketplace",
  [NotificationType.MARKET_SELLER_REVIEW_APPROVED]: "marketplace",
  [NotificationType.MARKET_ORDER_APPROVED]: "payment",
  [NotificationType.MARKET_PAYOUT_QUEUED]: "payment",
  [NotificationType.MARKET_ORDER_APPROVAL_REMINDER]: "warning",
  [NotificationType.MARKET_LISTINGS_HIDDEN]: "warning",
  [NotificationType.MARKET_LISTING_EXPIRING]: "warning",
  [NotificationType.ADMIN_MARKET_CAPACITY_ALERT]: "warning",
  [NotificationType.MARKET_ORDER_CLOSED]: "cancellation",
  [NotificationType.MARKET_LISTING_REJECTED]: "cancellation",
  [NotificationType.MARKET_LISTING_REMOVED]: "cancellation",
  [NotificationType.MARKET_SELLER_REVIEW_REJECTED]: "cancellation",
  [NotificationType.MARKET_LISTING_IN_REVIEW]: "flag",
  [NotificationType.ADMIN_MARKET_REVIEW_PENDING]: "flag",
};

/**
 * T172i (Düşük 13) — emoji yerine lucide ikonu ve anlam tonu. Emoji işletim
 * sistemine göre farklı görünüyordu (Windows'ta kahverengi işaretler).
 */
export type NotificationTone = "accent" | "success" | "warning" | "danger" | "neutral";

const VISUAL_BY_CATEGORY: Record<
  NotificationIconCategory,
  { icon: LucideIcon; tone: NotificationTone }
> = {
  transactionUpdate: { icon: ArrowLeftRight, tone: "accent" },
  payment: { icon: Wallet, tone: "accent" },
  warning: { icon: TriangleAlert, tone: "warning" },
  completion: { icon: CircleCheck, tone: "success" },
  cancellation: { icon: CircleX, tone: "danger" },
  flag: { icon: ShieldAlert, tone: "warning" },
  marketplace: { icon: Store, tone: "accent" },
};

export function categoryForType(type: NotificationType): NotificationIconCategory {
  return CATEGORY_BY_TYPE[type] ?? "transactionUpdate";
}

export function visualForType(type: NotificationType): {
  icon: LucideIcon;
  tone: NotificationTone;
} {
  return VISUAL_BY_CATEGORY[categoryForType(type)];
}
