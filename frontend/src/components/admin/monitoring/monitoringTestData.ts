import type {
  ActivityItem,
  AttentionList,
  LoginList,
  LoginRow,
  MonitoringKpi,
  MonitoringOverview,
  SystemStatus,
  VisitSessionDetail,
  VisitSessionPage,
  VisitSessionRow,
  VisitStats,
  VisitTimelineEntry,
} from "@/lib/api/monitoring";

/** Test-only answers of `/admin/monitoring/*` (T172s), all relative to `now`. */

export const ALICE = { steamId: "76561198000000001", displayName: "Alice" };
export const TX_ID = "0b7c1c2e-6f0a-4a57-9a55-1d2f3a4b5c6d";
export const VISIT_ID = "5b1d2f30-1111-4222-8333-444455556666";

const MIN = 60_000;
const HOUR = 60 * MIN;
const ago = (now: number, ms: number) => new Date(now - ms).toISOString();

const KPIS: [string, string | null, string | null, MonitoringKpi["unit"]][] = [
  ["VISITS", "180", "150", "COUNT"],
  ["VISITORS", "120", "100", "COUNT"],
  ["LOGINS", "64", "64", "COUNT"],
  ["USERS_LOGGED_IN", "40", "32", "COUNT"],
  ["REJECTED_LOGINS", "6", "3", "COUNT"],
  ["NEW_USERS", "9", "0", "COUNT"],
  ["TRANSACTIONS_CREATED", "24", "20", "COUNT"],
  ["TRANSACTIONS_COMPLETED", "15", "12", "COUNT"],
  ["TRANSACTIONS_CANCELLED", "6", "4", "COUNT"],
  ["COMPLETION_RATE", "62.5", "60", "PERCENT"],
  ["MEDIAN_COMPLETION_MINUTES", "200", "240", "MINUTES"],
  ["COMPLETED_VOLUME", "4820.5", "3900", "USDT"],
  ["AVERAGE_TRANSACTION_VALUE", "321.366667", "325", "USDT"],
  ["COMMISSION_REVENUE", "96.41", "78", "USDT"],
  ["NETWORK_COST", "12.3", "9.1", "USDT"],
  ["REFUNDED_AMOUNT", "0", "50", "USDT"],
  ["DISPUTES_OPENED", "1", "2", "COUNT"],
  ["FLAGS_CREATED", "2", "2", "COUNT"],
];

export function overview(
  now: number,
  overrides: Partial<MonitoringOverview> = {},
  buckets = 24,
): MonitoringOverview {
  const start = Math.floor(now / HOUR) * HOUR - (buckets - 1) * HOUR;
  return {
    period: { from: ago(now, 24 * HOUR), to: ago(now, 0) },
    previousPeriod: { from: ago(now, 48 * HOUR), to: ago(now, 24 * HOUR) },
    bucket: "HOUR",
    generatedAt: ago(now, 0),
    kpis: KPIS.map(([key, value, previousValue, unit]) => ({ key, value, previousValue, unit })),
    series: Array.from({ length: buckets }, (_, i) => ({
      bucketStart: new Date(start + i * HOUR).toISOString(),
      visits: 4 + ((i * 7) % 11),
      visitors: 3 + ((i * 5) % 8),
      logins: 1 + ((i * 3) % 5),
      rejectedLogins: i % 9 === 0 ? 2 : 0,
      newUsers: i % 6 === 0 ? 1 : 0,
      transactionsCreated: i % 4,
      transactionsCompleted: i % 3,
      transactionsCancelled: i % 7 === 0 ? 1 : 0,
      completedVolume: String((i % 3) * 212.4),
    })),
    acquisition: {
      visitors: 120,
      logins: 64,
      usersLoggedIn: 40,
      newUsers: 9,
      usersCreatedTransaction: 11,
    },
    transactionFunnel: [
      { stage: "CREATED", reached: 24, lost: 3, inProgress: 1 },
      { stage: "ACCEPTED", reached: 20, lost: 1, inProgress: 0 },
      { stage: "SELLER_CONFIRMED", reached: 19, lost: 2, inProgress: 0 },
      { stage: "PAYMENT_RECEIVED", reached: 17, lost: 0, inProgress: 1 },
      { stage: "ITEM_DELIVERED", reached: 16, lost: 0, inProgress: 1 },
      { stage: "COMPLETED", reached: 15, lost: 0, inProgress: 0 },
    ],
    stageDurations: [
      { from: "CREATED", to: "ACCEPTED", sampleSize: 20, medianMinutes: 14, p90Minutes: 95 },
      {
        from: "ACCEPTED",
        to: "SELLER_CONFIRMED",
        sampleSize: 19,
        medianMinutes: 6,
        p90Minutes: 31,
      },
      {
        from: "ITEM_DELIVERED",
        to: "COMPLETED",
        sampleSize: 3,
        medianMinutes: 10_140,
        p90Minutes: 10_200,
      },
    ],
    statusDistribution: [
      { status: "COMPLETED", count: 310 },
      { status: "CANCELLED_TIMEOUT", count: 42 },
      { status: "ITEM_DELIVERED", count: 8 },
    ],
    cancellations: [
      { status: "CANCELLED_TIMEOUT", stage: "CREATED", count: 4 },
      { status: "CANCELLED_SELLER", stage: null, count: 2 },
    ],
    networks: [
      { network: "TRON", completedCount: 11, completedVolume: "3200.5" },
      { network: "ETHEREUM", completedCount: 4, completedVolume: "1620" },
    ],
    ...overrides,
  };
}

/** What the API answers on a site where nothing has happened yet. */
export function emptyOverview(now: number): MonitoringOverview {
  const data = overview(now);
  return {
    ...data,
    kpis: data.kpis.map((kpi) => ({
      ...kpi,
      value: ["COMPLETION_RATE", "MEDIAN_COMPLETION_MINUTES", "AVERAGE_TRANSACTION_VALUE"].includes(
        kpi.key,
      )
        ? null
        : "0",
      previousValue: null,
    })),
    series: data.series.map(({ bucketStart }) => ({
      bucketStart,
      visits: 0,
      visitors: 0,
      logins: 0,
      rejectedLogins: 0,
      newUsers: 0,
      transactionsCreated: 0,
      transactionsCompleted: 0,
      transactionsCancelled: 0,
      completedVolume: "0",
    })),
    acquisition: {
      visitors: 0,
      logins: 0,
      usersLoggedIn: 0,
      newUsers: 0,
      usersCreatedTransaction: 0,
    },
    transactionFunnel: data.transactionFunnel.map((s) => ({
      ...s,
      reached: 0,
      lost: 0,
      inProgress: 0,
    })),
    stageDurations: data.stageDurations.map((s) => ({
      ...s,
      sampleSize: 0,
      medianMinutes: null,
      p90Minutes: null,
    })),
    statusDistribution: [],
    cancellations: [],
    networks: [],
  };
}

export function attention(now: number): AttentionList {
  return {
    generatedAt: ago(now, 0),
    items: [
      {
        key: "PAYOUT_AWAITING_APPROVAL",
        severity: "CRITICAL",
        count: 2,
        oldestAt: ago(now, 3 * HOUR),
        samples: [
          { transactionId: TX_ID, label: "AK-47 | Redline", at: ago(now, 3 * HOUR) },
          { transactionId: null, label: "TRON", at: ago(now, HOUR) },
        ],
      },
      {
        key: "LOGIN_REJECTION_SPIKE",
        severity: "WARNING",
        count: 1,
        oldestAt: ago(now, 20 * MIN),
        samples: [{ transactionId: null, label: "203.0.113.7", at: ago(now, 20 * MIN) }],
      },
    ],
  };
}

type Data = ActivityItem["data"];

export function activityItem(
  type: string,
  data: Data = {},
  overrides: Partial<ActivityItem> = {},
): ActivityItem {
  return {
    id: `${type}-1`,
    occurredAt: "2026-12-28T09:00:00Z",
    type,
    severity: "INFO",
    user: ALICE,
    actorType: "USER",
    transactionId: null,
    transactionItemName: null,
    data,
    ...overrides,
  };
}

/** One of every kind, newest first. */
export function activityItems(now: number): ActivityItem[] {
  const tx = { transactionId: TX_ID, transactionItemName: "AK-47 | Redline" };
  const rows: [string, Data, Partial<ActivityItem>][] = [
    [
      "VISIT_STARTED",
      {
        visitId: VISIT_ID,
        entryRouteKey: "/",
        referrerHost: "www.google.com",
        device: "Chrome · Windows",
        countryCode: "TR",
      },
      { user: null },
    ],
    [
      "LOGIN",
      { countryCode: "TR", device: "Chrome · Windows", ipAddress: "203.0.113.9", isVpn: "true" },
      {},
    ],
    [
      "LOGIN_REJECTED",
      {
        reason: "AGE_BLOCKED",
        detail: "accountAgeDays=4;requiredDays=30",
        countryCode: "DE",
        ipAddress: "203.0.113.7",
      },
      { user: null, severity: "WARNING" },
    ],
    ["USER_REGISTERED", {}, { severity: "SUCCESS" }],
    [
      "TRANSACTION_STATUS",
      { previousStatus: null, newStatus: "CREATED", trigger: "Create", price: "125.5" },
      tx,
    ],
    [
      "TRANSACTION_STATUS",
      {
        previousStatus: "SELLER_CONFIRMED",
        newStatus: "CANCELLED_TIMEOUT",
        trigger: "Timeout",
        price: "125.5",
      },
      { ...tx, severity: "WARNING", user: null, actorType: "SYSTEM" },
    ],
    [
      "PAYMENT_MOVEMENT",
      {
        movementType: "SELLER_PAYOUT",
        amount: "123.25",
        token: "USDT",
        network: "TRON",
        status: "FAILED",
      },
      { ...tx, severity: "CRITICAL", user: null, actorType: "SYSTEM" },
    ],
    ["DISPUTE_OPENED", { disputeType: "DELIVERY" }, { ...tx, severity: "WARNING" }],
    ["DISPUTE_RESOLVED", { status: "RESOLVED_FOR_BUYER" }, { ...tx, actorType: "ADMIN" }],
    ["FLAG_CREATED", { flagType: "PRICE_DEVIATION", status: "PENDING" }, tx],
    ["FLAG_REVIEWED", { flagType: "PRICE_DEVIATION", status: "APPROVED" }, tx],
    ["ADMIN_ACTION", { action: "USER_BANNED" }, { actorType: "ADMIN" }],
    [
      "NOTIFICATION_FAILED",
      { channel: "TELEGRAM", error: "HTTP 403: Forbidden: bot was blocked by the user" },
      { severity: "WARNING" },
    ],
  ];
  return rows.map(([type, data, overrides], i) =>
    activityItem(type, data, {
      id: `a-${i}`,
      occurredAt: ago(now, i * 137 * MIN),
      ...overrides,
    }),
  );
}

export function loginRow(now: number, overrides: Partial<LoginRow> = {}): LoginRow {
  return {
    id: "l-1",
    occurredAt: ago(now, 12 * MIN),
    outcome: "SUCCESS",
    reason: null,
    detail: null,
    user: ALICE,
    steamId: ALICE.steamId,
    ipAddress: "203.0.113.9",
    countryCode: "TR",
    device: "Chrome · Windows",
    userAgent: "Mozilla/5.0 (Windows NT 10.0; Win64; x64)",
    isVpn: false,
    ...overrides,
  };
}

export function logins(now: number, overrides: Partial<LoginList> = {}): LoginList {
  return {
    items: [
      loginRow(now),
      loginRow(now, { id: "l-2", isVpn: true, occurredAt: ago(now, 40 * MIN) }),
      loginRow(now, {
        id: "l-3",
        outcome: "REJECTED",
        reason: "AGE_BLOCKED",
        detail: "accountAgeDays=4;requiredDays=30",
        user: null,
        steamId: null,
        countryCode: "DE",
        ipAddress: "203.0.113.7",
        isVpn: null,
        occurredAt: ago(now, 2 * HOUR),
      }),
    ],
    totalCount: 45,
    page: 1,
    pageSize: 20,
    summary: {
      success: 39,
      rejected: 6,
      distinctUsers: 28,
      distinctIps: 31,
      vpn: 2,
      byReason: [
        { reason: "AGE_BLOCKED", count: 4 },
        { reason: "GEO_BLOCKED", count: 2 },
      ],
      byCountry: [
        { countryCode: "TR", count: 33 },
        { countryCode: null, count: 2 },
      ],
      topRejectedIps: [{ ipAddress: "203.0.113.7", count: 4, lastAt: ago(now, 2 * HOUR) }],
    },
    ...overrides,
  };
}

export const EMPTY_LOGINS: LoginList = {
  items: [],
  totalCount: 0,
  page: 1,
  pageSize: 20,
  summary: {
    success: 0,
    rejected: 0,
    distinctUsers: 0,
    distinctIps: 0,
    vpn: 0,
    byReason: [],
    byCountry: [],
    topRejectedIps: [],
  },
};

export function visits(now: number, overrides: Partial<VisitStats> = {}): VisitStats {
  const day = 24 * HOUR;
  return {
    totalViews: 940,
    dailyVisitors: 120,
    authenticatedViews: 510,
    totalVisits: 180,
    knownVisits: 74,
    averageDurationSeconds: 420,
    averageActiveSeconds: 190,
    topActions: [
      { actionKey: "PAYMENT_ADDRESS_COPY", count: 41 },
      { actionKey: "SIGN_IN_STEAM", count: 66 },
    ],
    topErrors: [{ detail: "RATE_LIMIT_EXCEEDED", count: 3 }],
    exitPages: [{ routeKey: "/transactions/[id]", visits: 60 }],
    series: Array.from({ length: 7 }, (_, i) => ({
      bucketStart: ago(now, (6 - i) * day),
      views: 90 + ((i * 37) % 60),
      visitors: 12 + ((i * 5) % 9),
    })),
    topPages: [
      { routeKey: "/", views: 300, visitors: 110 },
      { routeKey: "/transactions/[id]", views: 280, visitors: 41 },
    ],
    referrers: [
      { host: null, views: 90 },
      { host: "www.google.com", views: 60 },
    ],
    devices: [
      { deviceType: "DESKTOP", views: 700 },
      { deviceType: "MOBILE", views: 240 },
    ],
    countries: [
      { countryCode: "TR", views: 800 },
      { countryCode: null, views: 20 },
    ],
    locales: [
      { locale: "tr", views: 850 },
      { locale: "zh", views: 12 },
    ],
    ...overrides,
  };
}

export const EMPTY_VISITS: VisitStats = {
  totalViews: 0,
  dailyVisitors: 0,
  authenticatedViews: 0,
  totalVisits: 0,
  knownVisits: 0,
  averageDurationSeconds: null,
  averageActiveSeconds: null,
  topActions: [],
  topErrors: [],
  exitPages: [],
  series: [],
  topPages: [],
  referrers: [],
  devices: [],
  countries: [],
  locales: [],
};

export function visitRow(now: number, overrides: Partial<VisitSessionRow> = {}): VisitSessionRow {
  return {
    id: VISIT_ID,
    user: ALICE,
    startedAt: ago(now, 30 * MIN),
    lastSeenAt: ago(now, 18 * MIN),
    durationSeconds: 720,
    activeSeconds: 480,
    presence: "ENDED",
    endedAt: ago(now, 18 * MIN),
    endReason: "CLOSED",
    entryRouteKey: "/",
    exitRouteKey: "/transactions/[id]",
    referrerHost: "www.google.com",
    device: "Chrome · Windows",
    deviceType: "DESKTOP",
    countryCode: "TR",
    locale: "tr",
    pageViews: 4,
    actions: 3,
    errors: 1,
    visitNumber: 3,
    ...overrides,
  };
}

export function visitSessions(now: number): VisitSessionPage {
  return {
    items: [
      visitRow(now, {
        id: "11111111-1111-4222-8333-444455556666",
        user: null,
        visitNumber: null,
        presence: "ACTIVE",
        endedAt: null,
        endReason: null,
        referrerHost: null,
        errors: 0,
      }),
      visitRow(now),
    ],
    totalCount: 2,
    page: 1,
    pageSize: 20,
  };
}

function step(
  at: string,
  kind: string,
  overrides: Partial<VisitTimelineEntry> = {},
): VisitTimelineEntry {
  return {
    occurredAt: at,
    source: "SITE",
    kind,
    routeKey: "/",
    transactionId: null,
    transactionItemName: null,
    actionKey: null,
    detail: null,
    durationSeconds: null,
    activity: null,
    ...overrides,
  };
}

export function visitDetail(
  now: number,
  overrides: Partial<VisitSessionDetail> = {},
): VisitSessionDetail {
  const at = (minutesAgo: number) => ago(now, minutesAgo * MIN);
  const tx = {
    routeKey: "/transactions/[id]",
    transactionId: TX_ID,
    transactionItemName: "AK-47 | Redline",
  };
  return {
    ...visitRow(now),
    timeline: [
      step(at(30), "PAGE_VIEW", { durationSeconds: 45 }),
      step(at(29), "ACTION", { routeKey: "/auth/login", actionKey: "SIGN_IN_STEAM" }),
      step(at(29), "LEFT", { routeKey: "/auth/login", detail: "STEAM" }),
      {
        ...step(at(28), "", { routeKey: null }),
        source: "SYSTEM",
        kind: null,
        activity: activityItem(
          "LOGIN",
          { countryCode: "TR", device: "Chrome · Windows" },
          { occurredAt: at(28) },
        ),
      },
      step(at(27), "PAGE_VIEW", { ...tx, durationSeconds: 380 }),
      step(at(26), "ACTION", { ...tx, actionKey: "PAYMENT_ADDRESS_COPY" }),
      step(at(25), "HIDDEN", tx),
      step(at(22), "VISIBLE", tx),
      step(at(21), "ERROR", { ...tx, detail: "RATE_LIMIT_EXCEEDED" }),
      step(at(18), "LEFT", { ...tx, detail: "CLOSED" }),
    ],
    ...overrides,
  };
}

export function systemStatus(now: number, overrides: Partial<SystemStatus> = {}): SystemStatus {
  return {
    generatedAt: ago(now, 0),
    components: [
      { key: "DATABASE", status: "UP", lastCheckedAt: ago(now, 0), note: null },
      { key: "REDIS", status: "UP", lastCheckedAt: ago(now, 0), note: null },
      { key: "STEAM", status: "DOWN", lastCheckedAt: ago(now, 2 * MIN), note: "OUTAGE" },
      { key: "BLOCKCHAIN_TRON", status: "UP", lastCheckedAt: ago(now, MIN), note: null },
      { key: "BLOCKCHAIN_ETHEREUM", status: "UNKNOWN", lastCheckedAt: null, note: null },
    ],
    outbound: [
      {
        network: "TRON",
        pending: 1,
        awaitingApproval: 2,
        failed: 0,
        oldestPendingAt: ago(now, 3 * HOUR),
      },
      { network: "ETHEREUM", pending: 0, awaitingApproval: 0, failed: 0, oldestPendingAt: null },
    ],
    notifications: [
      { channel: "EMAIL", sent: 140, failed: 0, pending: 1 },
      { channel: "TELEGRAM", sent: 61, failed: 4, pending: 0 },
    ],
    reconciliation: [
      { network: "TRON", lastRunAt: ago(now, 9 * MIN), lastRunOk: true, mismatchCount: 0 },
      { network: "ETHEREUM", lastRunAt: ago(now, 9 * MIN), lastRunOk: false, mismatchCount: null },
    ],
    database: {
      usedBytes: 612 * 1024 ** 2,
      limitBytes: 10 * 1024 ** 3,
      lastFullBackupAt: ago(now, 7 * HOUR),
    },
    heartbeat: { lastAt: ago(now, 20_000) },
    ...overrides,
  };
}
