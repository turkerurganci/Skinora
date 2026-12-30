/**
 * SignalR server→client event payloads pushed by the backend hubs (07 §11.1
 * RT1 `/hubs/transactions`, 07 §11.2 RT2 `/hubs/notifications`).
 *
 * Field shape mirrors the backend records in
 * `Skinora.Realtime.Application.Contracts.{TransactionRealtimePayloads,
 * NotificationRealtimePayloads}`. Enum payload fields are PascalCase or
 * UPPER_CASE strings because the SignalR JSON protocol is configured with
 * `JsonStringEnumConverter` on the backend (Program.cs:266-268) and System
 * Text JSON emits enum names verbatim.
 *
 * The transaction status / dispute status / review status enum values reuse
 * the existing `@/types/enums` definitions which already mirror 06 §2.
 */
import type {
  DisputeStatus,
  ReviewStatus,
  TimeoutFreezeReason,
  TransactionStatus,
} from "@/types/enums";
import type { NotificationTargetType } from "@/lib/api/notifications";

// ---------- RT1 — /hubs/transactions (07 §11.1) ----------

/**
 * Timeout phase emitted in `CountdownSync.timeoutType`. Mirrors backend
 * `Skinora.Shared.Enums.TimeoutPhase` (Accept / SellerConfirm / Payment /
 * Delivery — PascalCase on the wire because the enum members are PascalCase
 * and `JsonStringEnumConverter` preserves member casing). T117 replaced the
 * custodial `TradeOfferToSeller` phase with `SellerConfirm` (03 §4.2); the
 * frontend mirror kept the retired member until T136.
 */
export type TimeoutPhase = "Accept" | "SellerConfirm" | "Payment" | "Delivery";

/**
 * Emergency hold release action. Mirrors backend
 * `Skinora.Shared.Enums.EmergencyHoldReleaseAction` (RESUME / CANCEL — admin
 * EMERGENCY_HOLD release decision).
 */
export type EmergencyHoldReleaseAction = "RESUME" | "CANCEL";

export interface TransactionStatusChangedPayload {
  transactionId: string;
  fromStatus: TransactionStatus;
  toStatus: TransactionStatus;
  timestamp: string;
}

export interface CountdownSyncPayload {
  transactionId: string;
  timeoutType: TimeoutPhase;
  remainingSeconds: number;
  frozen: boolean;
  frozenReason: TimeoutFreezeReason | null;
}

export interface PaymentDetectedPayload {
  transactionId: string;
  amount: number;
  txHash: string;
  status: string;
}

export interface PaymentConfirmedPayload {
  transactionId: string;
  amount: number;
  txHash: string;
  confirmations: number;
}

export interface DisputeUpdatePayload {
  transactionId: string;
  disputeId: string;
  status: DisputeStatus;
  autoCheckResult: string | null;
}

export interface FlagResolvedPayload {
  transactionId: string;
  reviewStatus: ReviewStatus;
}

export interface EmergencyHoldAppliedPayload {
  transactionId: string;
  message: string;
}

export interface EmergencyHoldReleasedPayload {
  transactionId: string;
  action: EmergencyHoldReleaseAction;
  resumedStatus: TransactionStatus;
}

// ---------- RT2 — /hubs/notifications (07 §11.2) ----------

/**
 * `targetType` and `targetId` follow N1 (07 §8.1, §13.9).
 */
export interface NewNotificationPayload {
  id: string;
  type: string;
  message: string;
  targetType: NotificationTargetType | null;
  targetId: string | null;
  createdAt: string;
}

export interface UnreadCountChangedPayload {
  unreadCount: number;
}

export interface TelegramConnectedPayload {
  username: string;
}

export interface DiscordConnectedPayload {
  username: string;
}

/**
 * Spec field set (07 §11.2). When `active` flips to `true` the global C08
 * maintenance banner is shown and active-transaction timeouts freeze; when it
 * flips back to `false` the banner clears and countdowns resume.
 */
export interface MaintenanceStatusChangedPayload {
  active: boolean;
  type: string | null;
  message: string | null;
  plannedEnd: string | null;
}

/**
 * Admin-scoped events (07 §11.2 — WP9). Delivered only to connections in the
 * NotificationsHub admin group, so non-admin clients never receive them.
 */

export interface AdminReconciliationMismatchPayload {
  scope: string;
  address: string;
  token: string;
  expected: number;
  actual: number;
  delta: number;
  blockNumber: number | null;
  detectedAt: string;
}

export interface AdminHotWalletThresholdBreachedPayload {
  token: string;
  direction: string;
  threshold: number;
  actual: number;
  blockNumber: number | null;
  detectedAt: string;
  /** T170 — `TRON` | `ETHEREUM`: both networks' hot wallets are watched. */
  network: string;
}

// ---------- Event name constants ----------

/**
 * Method names invoked by the backend hubs. Centralized as constants so the
 * hub clients and any future test harness stay in sync without typos.
 */
export const TransactionHubEvents = {
  TransactionStatusChanged: "TransactionStatusChanged",
  CountdownSync: "CountdownSync",
  PaymentDetected: "PaymentDetected",
  PaymentConfirmed: "PaymentConfirmed",
  DisputeUpdate: "DisputeUpdate",
  FlagResolved: "FlagResolved",
  EmergencyHoldApplied: "EmergencyHoldApplied",
  EmergencyHoldReleased: "EmergencyHoldReleased",
} as const;

export const NotificationHubEvents = {
  NewNotification: "NewNotification",
  UnreadCountChanged: "UnreadCountChanged",
  TelegramConnected: "TelegramConnected",
  DiscordConnected: "DiscordConnected",
  MaintenanceStatusChanged: "MaintenanceStatusChanged",
  AdminReconciliationMismatch: "AdminReconciliationMismatch",
  AdminHotWalletThresholdBreached: "AdminHotWalletThresholdBreached",
} as const;

export const TransactionHubMethods = {
  JoinTransaction: "JoinTransaction",
  LeaveTransaction: "LeaveTransaction",
} as const;
