import type { PageViewRouteKey } from "@/lib/telemetry/routeKeys";

/**
 * T172s — every key the monitoring API may send (design §3). The i18n
 * `adminMonitoring` block carries a readable text for each one in all four
 * languages; `monitoringMessages.test.ts` loops over these lists.
 */

export const MONITORING_TABS = ["overview", "activity", "logins", "visits", "system"] as const;
export type MonitoringTab = (typeof MONITORING_TABS)[number];

export const KPI_KEYS = [
  "VISITS",
  "VISITORS",
  "LOGINS",
  "USERS_LOGGED_IN",
  "REJECTED_LOGINS",
  "NEW_USERS",
  "TRANSACTIONS_CREATED",
  "TRANSACTIONS_COMPLETED",
  "TRANSACTIONS_CANCELLED",
  "COMPLETION_RATE",
  "COMPLETED_VOLUME",
  "AVERAGE_TRANSACTION_VALUE",
  "COMMISSION_REVENUE",
  "NETWORK_COST",
  "REFUNDED_AMOUNT",
  "DISPUTES_OPENED",
  "FLAGS_CREATED",
  "MEDIAN_COMPLETION_MINUTES",
] as const;
export type KpiKey = (typeof KPI_KEYS)[number];

export const KPI_GROUPS = [
  { key: "visits", kpis: ["VISITS", "VISITORS", "LOGINS", "USERS_LOGGED_IN", "NEW_USERS"] },
  {
    key: "transactions",
    kpis: [
      "TRANSACTIONS_CREATED",
      "TRANSACTIONS_COMPLETED",
      "TRANSACTIONS_CANCELLED",
      "COMPLETION_RATE",
      "MEDIAN_COMPLETION_MINUTES",
    ],
  },
  {
    key: "money",
    kpis: [
      "COMPLETED_VOLUME",
      "AVERAGE_TRANSACTION_VALUE",
      "COMMISSION_REVENUE",
      "NETWORK_COST",
      "REFUNDED_AMOUNT",
    ],
  },
  { key: "problems", kpis: ["REJECTED_LOGINS", "DISPUTES_OPENED", "FLAGS_CREATED"] },
] as const satisfies readonly { key: string; kpis: readonly KpiKey[] }[];

/** What an INCREASE means. Direction and meaning are shown separately. */
export type Polarity = "good" | "bad" | "neutral";

export const KPI_POLARITY: Readonly<Record<KpiKey, Polarity>> = {
  VISITS: "good",
  VISITORS: "good",
  LOGINS: "good",
  USERS_LOGGED_IN: "good",
  REJECTED_LOGINS: "bad",
  NEW_USERS: "good",
  TRANSACTIONS_CREATED: "good",
  TRANSACTIONS_COMPLETED: "good",
  TRANSACTIONS_CANCELLED: "bad",
  COMPLETION_RATE: "good",
  COMPLETED_VOLUME: "good",
  AVERAGE_TRANSACTION_VALUE: "neutral",
  COMMISSION_REVENUE: "good",
  NETWORK_COST: "bad",
  REFUNDED_AMOUNT: "bad",
  DISPUTES_OPENED: "bad",
  FLAGS_CREATED: "bad",
  MEDIAN_COMPLETION_MINUTES: "bad",
};

/**
 * Visits and rejected sign-ins were not recorded before this release. The API
 * fills such buckets with 0; the screen must say "no data" instead.
 */
export const RECORDING_STARTED_AT = "2026-12-27T00:00:00Z";
export const RECORDED_SINCE_RELEASE: ReadonlySet<string> = new Set<KpiKey>([
  "VISITS",
  "VISITORS",
  "REJECTED_LOGINS",
]);

/** True when the whole range ends before the recording started. */
export function isBeforeRecording(rangeEnd: string | number | Date): boolean {
  return new Date(rangeEnd).getTime() <= Date.parse(RECORDING_STARTED_AT);
}

export const FUNNEL_STAGES = [
  "CREATED",
  "ACCEPTED",
  "SELLER_CONFIRMED",
  "PAYMENT_RECEIVED",
  "ITEM_DELIVERED",
  "COMPLETED",
] as const;
export type FunnelStage = (typeof FUNNEL_STAGES)[number];

export const ACTIVITY_TYPES = [
  "VISIT_STARTED",
  "LOGIN",
  "LOGIN_REJECTED",
  "USER_REGISTERED",
  "TRANSACTION_STATUS",
  "PAYMENT_MOVEMENT",
  "DISPUTE_OPENED",
  "DISPUTE_RESOLVED",
  "FLAG_CREATED",
  "FLAG_REVIEWED",
  "ADMIN_ACTION",
  "NOTIFICATION_FAILED",
] as const;
export type ActivityType = (typeof ACTIVITY_TYPES)[number];

/** Steps of a visit that are stored (a heartbeat is not). */
export const VISIT_EVENT_KINDS = [
  "PAGE_VIEW",
  "ACTION",
  "ERROR",
  "HIDDEN",
  "VISIBLE",
  "LEFT",
  "RETURNED",
] as const;
export type VisitEventKind = (typeof VISIT_EVENT_KINDS)[number];

export const VISIT_END_REASONS = ["CLOSED", "LOGGED_OUT", "IDLE", "LOST", "ADMIN"] as const;
export type VisitEndReason = (typeof VISIT_END_REASONS)[number];

/**
 * Error codes a visitor can run into on the site. A code outside this list is
 * shown with a general sentence plus the code itself.
 */
export const VISITOR_ERROR_CODES = [
  "UI_CRASH",
  "NETWORK_ERROR",
  "UNKNOWN",
  "INTERNAL_ERROR",
  "UNAUTHORIZED",
  "FORBIDDEN",
  "NOT_FOUND",
  "RATE_LIMIT_EXCEEDED",
  "VALIDATION_ERROR",
  "AUTH_FAILED",
  "STEAM_UNAVAILABLE",
  "STEAM_API_UNAVAILABLE",
  "TEMPORARILY_LOCKED",
  "ACCOUNT_BANNED",
  "AGE_BLOCKED",
  "GEO_BLOCKED",
  "SANCTIONS_MATCH",
  "TOS_NOT_ACCEPTED",
  "ACCOUNT_FLAGGED",
  "ACCOUNT_SUSPENDED",
  "MOBILE_AUTHENTICATOR_REQUIRED",
  "STEAM_ACCOUNT_LIMITED",
  "STEAM_ACCOUNT_TOO_NEW",
  "BUYER_MOBILE_AUTHENTICATOR_INACTIVE",
  "BUYER_STEAM_ACCOUNT_LIMITED",
  "BUYER_STEAM_ACCOUNT_TOO_NEW",
  "BUYER_STEAM_ID_NOT_FOUND",
  "STEAM_ID_MISMATCH",
  "SELF_TRADE_NOT_ALLOWED",
  "INVENTORY_PRIVATE",
  "INVENTORY_NOT_FOUND",
  "ITEM_ALREADY_LISTED",
  "ITEM_NOT_IN_INVENTORY",
  "ITEM_NOT_TRACEABLE",
  "ITEM_NOT_TRADEABLE",
  "ITEM_NO_LONGER_AVAILABLE",
  "PRICE_OUT_OF_RANGE",
  "TIMEOUT_OUT_OF_RANGE",
  "NETWORK_MIN_AMOUNT_NOT_MET",
  "NETWORK_NOT_ACCEPTED",
  "NETWORK_UNAVAILABLE",
  "CONCURRENT_LIMIT_REACHED",
  "NEW_ACCOUNT_LIMIT_REACHED",
  "CANCEL_COOLDOWN_ACTIVE",
  "SELLER_WALLET_ADDRESS_MISSING",
  "REFUND_ADDRESS_REQUIRED",
  "INVALID_WALLET_ADDRESS",
  "WALLET_CHANGE_COOLDOWN_ACTIVE",
  "PAYOUT_ADDRESS_COOLDOWN_ACTIVE",
  "INVALID_TRADE_URL",
  "BUYER_TRADE_URL_INVALID",
  "TRANSACTION_NOT_FOUND",
  "TRANSACTION_ON_HOLD",
  "TRANSACTION_CHANGED_CONCURRENTLY",
  "INVALID_STATE_TRANSITION",
  "ALREADY_ACCEPTED",
  "NOT_A_PARTY",
  "NOT_BUYER",
  "NOT_SELLER",
  "PAYMENT_ALREADY_SENT",
  "DUPLICATE_DISPUTE",
  "DISPUTE_CLOSED",
  "INVALID_VERIFICATION_CODE",
  "VERIFICATION_CODE_EXPIRED",
  "VERIFICATION_COOLDOWN",
  "CHANNEL_UNAVAILABLE",
  "ALREADY_LINKED",
  "HAS_ACTIVE_TRANSACTIONS",
  "USER_NOT_FOUND",
] as const;

export const LOGIN_REJECTION_REASONS = [
  "AUTH_FAILED",
  "GEO_BLOCKED",
  "SANCTIONS_MATCH",
  "AGE_BLOCKED",
  "ACCOUNT_BANNED",
] as const;
export type LoginRejectionReason = (typeof LOGIN_REJECTION_REASONS)[number];

export const ATTENTION_KEYS = [
  "COMPONENT_OUTAGE",
  "RECONCILIATION_MISMATCH",
  "PAYOUT_AWAITING_APPROVAL",
  "OUTBOUND_FAILED",
  "SETTLEMENT_AWAITING_ADMIN",
  "DISPUTE_ESCALATED",
  "FLAG_PENDING",
  "TRANSACTION_OVERDUE",
  "TRANSACTION_ON_HOLD",
  "NOTIFICATION_FAILED",
  "LOGIN_REJECTION_SPIKE",
] as const;
export type AttentionKey = (typeof ATTENTION_KEYS)[number];

/** Where an attention row is handled: an admin route or a tab of this page. */
export const ATTENTION_TARGETS: Readonly<
  Record<AttentionKey, { route: string; query?: string } | { tab: MonitoringTab; query?: string }>
> = {
  COMPONENT_OUTAGE: { tab: "system" },
  RECONCILIATION_MISMATCH: { route: "/admin/wallets" },
  PAYOUT_AWAITING_APPROVAL: { route: "/admin/wallets" },
  OUTBOUND_FAILED: { route: "/admin/wallets" },
  SETTLEMENT_AWAITING_ADMIN: { route: "/admin/transactions" },
  DISPUTE_ESCALATED: { route: "/admin/disputes" },
  FLAG_PENDING: { route: "/admin/flags", query: "reviewStatus=PENDING" },
  TRANSACTION_OVERDUE: { route: "/admin/transactions" },
  TRANSACTION_ON_HOLD: { route: "/admin/transactions" },
  NOTIFICATION_FAILED: { tab: "activity", query: "types=NOTIFICATION_FAILED" },
  LOGIN_REJECTION_SPIKE: { tab: "logins", query: "outcome=REJECTED" },
};

export const COMPONENT_KEYS = [
  "DATABASE",
  "REDIS",
  "STEAM",
  "BLOCKCHAIN_TRON",
  "BLOCKCHAIN_ETHEREUM",
] as const;
export type ComponentKey = (typeof COMPONENT_KEYS)[number];

/** 05 §4.2 triggers plus the labels the history writes outside the machine. */
export const TRANSACTION_TRIGGERS = [
  "Create",
  "BuyerAccept",
  "SellerConfirmReady",
  "ConfirmPayment",
  "DeliverItem",
  "Complete",
  "DeliveryReversed",
  "Timeout",
  "SellerCancel",
  "BuyerCancel",
  "AdminCancel",
  "SellerDecline",
  "AdminApprove",
  "AdminReject",
  "AdminResolveRefund",
  "AdminClearSettlement",
  "BuyerTradeUrlUpdate",
] as const;

/** Every explained block ("?") that is not a KPI. */
export const HELP_KEYS = [
  "attention",
  "visitsTrend",
  "loginsTrend",
  "newUsersTrend",
  "transactionsTrend",
  "volumeTrend",
  "acquisition",
  "funnel",
  "stageDurations",
  "statusDistribution",
  "cancellations",
  "networks",
  "activity",
  "loginSuccess",
  "loginRejected",
  "loginUsers",
  "loginIps",
  "loginVpn",
  "loginReasons",
  "loginCountries",
  "loginTopIps",
  "loginTable",
  "visitTotal",
  "visitVisitors",
  "visitAuthenticated",
  "visitSessions",
  "visitKnown",
  "visitDuration",
  "sessionList",
  "timeline",
  "viewsTrend",
  "topPages",
  "exitPages",
  "topActions",
  "topErrors",
  "referrers",
  "devices",
  "countries",
  "locales",
  "components",
  "outbound",
  "notifications",
  "reconciliation",
  "database",
  "heartbeat",
] as const;
export type HelpKey = (typeof HELP_KEYS)[number] | KpiKey;

/** i18n id of each measured page (message keys may not contain dots). */
export const ROUTE_LABEL_IDS: Readonly<Record<PageViewRouteKey, string>> = {
  "/": "landing",
  "/[...rest]": "notFound",
  "/auth/age-gate": "ageGate",
  "/auth/callback": "authCallback",
  "/auth/geo-block": "geoBlock",
  "/auth/login": "login",
  "/auth/mobile-authenticator": "mobileAuthenticator",
  "/auth/sanctions": "sanctions",
  "/auth/suspended": "suspended",
  "/dashboard": "dashboard",
  "/invite/[token]": "invite",
  "/market": "market",
  "/market/checkout/[listingId]": "marketCheckout",
  "/market/items/[itemSlug]": "marketProduct",
  "/market/orders/[orderId]": "marketOrder",
  "/market/sell": "marketSell",
  "/market/sellers/[sellerId]": "marketSeller",
  "/notifications": "notifications",
  "/privacy": "privacy",
  "/private-sale": "privateSale",
  "/profile": "profile",
  "/settings": "settings",
  "/support": "support",
  "/terms": "terms",
  "/transactions": "transactions",
  "/transactions/[id]": "transactionDetail",
  "/transactions/new": "newTransaction",
  "/users/[steamId]": "publicProfile",
};

export const NOTIFICATION_ERROR_KINDS = [
  "refused",
  "notFound",
  "rateLimited",
  "timeout",
  "unavailable",
  "other",
] as const;
export type NotificationErrorKind = (typeof NOTIFICATION_ERROR_KINDS)[number];

/**
 * Delivery errors are provider exception texts. The screen shows what kind of
 * failure it was, never the raw text.
 */
export function notificationErrorKind(error: string | null | undefined): NotificationErrorKind {
  const text = (error ?? "").toLowerCase();
  if (/\b40[13]\b|forbidden|unauthorized|blocked/.test(text)) return "refused";
  if (/\b404\b|not found/.test(text)) return "notFound";
  if (/\b429\b|too many/.test(text)) return "rateLimited";
  if (/timeout|timed out/.test(text)) return "timeout";
  if (/\b5\d\d\b|unavailable|connection|refused/.test(text)) return "unavailable";
  return "other";
}

/** Below this many samples a median is shown with its sample size. */
export const SMALL_SAMPLE = 5;
