import { apiClient, apiDownload, type ApiDownload } from "./client";
import type {
  ActivityType,
  AttentionKey,
  ComponentKey,
  FunnelStage,
  KpiKey,
  LoginRejectionReason,
  VisitEndReason,
  VisitEventKind,
} from "@/lib/monitoring/catalog";
import type { ResolvedPeriod } from "@/lib/monitoring/period";

/**
 * T172s — `/admin/monitoring/*` (07, T172s design §3). Times are UTC ISO,
 * amounts are decimal strings. Enum-like fields are widened with `string`: a
 * value this build does not know must reach the screen's readable fallback.
 */
type Open<T extends string> = T | (string & {});

export type KpiUnit = "COUNT" | "USDT" | "PERCENT" | "MINUTES";
export type Bucket = "HOUR" | "DAY";
export type Severity = "INFO" | "SUCCESS" | "WARNING" | "CRITICAL";

export interface MonitoringUser {
  steamId: string | null;
  displayName: string | null;
}

export interface MonitoringKpi {
  key: Open<KpiKey>;
  value: string | null;
  previousValue: string | null;
  unit: KpiUnit;
}

export interface OverviewPoint {
  bucketStart: string;
  visits: number;
  visitors: number;
  logins: number;
  rejectedLogins: number;
  newUsers: number;
  transactionsCreated: number;
  transactionsCompleted: number;
  transactionsCancelled: number;
  completedVolume: string | number;
}

export interface MonitoringOverview {
  period: { from: string; to: string };
  previousPeriod: { from: string; to: string };
  bucket: Bucket;
  generatedAt: string;
  kpis: MonitoringKpi[];
  series: OverviewPoint[];
  acquisition: {
    visitors: number;
    logins: number;
    usersLoggedIn: number;
    newUsers: number;
    usersCreatedTransaction: number;
  };
  transactionFunnel: {
    stage: Open<FunnelStage>;
    reached: number;
    lost: number;
    inProgress: number;
  }[];
  stageDurations: {
    from: string;
    to: string;
    sampleSize: number;
    medianMinutes: number | string | null;
    p90Minutes: number | string | null;
  }[];
  statusDistribution: { status: string; count: number }[];
  cancellations: { status: string; stage: string | null; count: number }[];
  networks: { network: string; completedCount: number; completedVolume: string | number }[];
}

export interface ActivityItem {
  id: string;
  occurredAt: string;
  type: Open<ActivityType>;
  severity: Severity;
  user: MonitoringUser | null;
  actorType: Open<"USER" | "ADMIN" | "SYSTEM"> | null;
  transactionId: string | null;
  transactionItemName: string | null;
  data: Record<string, string | number | boolean | null | undefined> | null;
}

export interface ActivityPage {
  items: ActivityItem[];
  nextCursor: string | null;
}

export interface ActivityFilters {
  types: readonly string[];
  steamId?: string;
  transactionId?: string;
}

export type LoginOutcome = "SUCCESS" | "REJECTED";

export interface LoginRow {
  id: string;
  occurredAt: string;
  outcome: LoginOutcome;
  reason: Open<LoginRejectionReason> | null;
  detail: string | null;
  user: MonitoringUser | null;
  steamId: string | null;
  ipAddress: string | null;
  countryCode: string | null;
  device: string | null;
  userAgent: string | null;
  isVpn: boolean | null;
}

export interface LoginSummary {
  success: number;
  rejected: number;
  distinctUsers: number;
  distinctIps: number;
  vpn: number;
  byReason: { reason: Open<LoginRejectionReason>; count: number }[];
  byCountry: { countryCode: string | null; count: number }[];
  topRejectedIps: { ipAddress: string; count: number; lastAt: string }[];
}

export interface LoginList {
  items: LoginRow[];
  totalCount: number;
  page: number;
  pageSize: number;
  summary: LoginSummary;
}

export interface LoginFilters {
  outcome?: LoginOutcome;
  reason?: string;
  search?: string;
  countryCode?: string;
}

export interface VisitStats {
  totalViews: number;
  dailyVisitors: number;
  authenticatedViews: number;
  totalVisits: number;
  knownVisits: number;
  averageDurationSeconds: number | null;
  averageActiveSeconds: number | null;
  topActions: { actionKey: string; count: number }[];
  topErrors: { detail: string | null; count: number }[];
  exitPages: { routeKey: string; visits: number }[];
  series: { bucketStart: string; views: number; visitors: number }[];
  topPages: { routeKey: string; views: number; visitors: number }[];
  referrers: { host: string | null; views: number }[];
  devices: { deviceType: string; views: number }[];
  countries: { countryCode: string | null; views: number }[];
  locales: { locale: string; views: number }[];
}

export type VisitPresence = "ACTIVE" | "BACKGROUND" | "ENDED";

export interface VisitSessionRow {
  id: string;
  user: MonitoringUser | null;
  startedAt: string;
  lastSeenAt: string;
  /** From the first to the last movement. */
  durationSeconds: number;
  /** Time the site was actually on the screen. */
  activeSeconds: number;
  presence: VisitPresence;
  endedAt: string | null;
  endReason: Open<VisitEndReason> | null;
  entryRouteKey: string;
  exitRouteKey: string | null;
  referrerHost: string | null;
  device: string | null;
  deviceType: string | null;
  countryCode: string | null;
  locale: string | null;
  pageViews: number;
  actions: number;
  errors: number;
  /** Which visit of this account; `null` for anonymous visitors. */
  visitNumber: number | null;
}

export interface VisitTimelineEntry {
  occurredAt: string;
  source: "SITE" | "SYSTEM";
  kind: Open<VisitEventKind> | null;
  routeKey: string | null;
  transactionId: string | null;
  transactionItemName: string | null;
  actionKey: string | null;
  detail: string | null;
  durationSeconds: number | null;
  activity: ActivityItem | null;
}

export interface VisitSessionDetail extends VisitSessionRow {
  timeline: VisitTimelineEntry[];
}

export interface VisitSessionPage {
  items: VisitSessionRow[];
  totalCount: number;
  page: number;
  pageSize: number;
}

export const VISIT_IDENTITIES = ["ALL", "KNOWN", "ANONYMOUS"] as const;
export type VisitIdentity = (typeof VISIT_IDENTITIES)[number];

export interface VisitSessionFilters {
  steamId?: string;
  identity?: VisitIdentity;
  transactionId?: string;
  hasErrors?: boolean;
}

export interface AttentionItem {
  key: Open<AttentionKey>;
  severity: "WARNING" | "CRITICAL";
  count: number;
  oldestAt: string | null;
  samples: { transactionId: string | null; label: string | null; at: string | null }[];
}

export interface AttentionList {
  generatedAt: string;
  items: AttentionItem[];
}

export interface SystemStatus {
  generatedAt: string;
  components: {
    key: Open<ComponentKey>;
    status: Open<"UP" | "DOWN" | "UNKNOWN">;
    lastCheckedAt: string | null;
    note: string | null;
  }[];
  outbound: {
    network: string;
    pending: number;
    awaitingApproval: number;
    failed: number;
    oldestPendingAt: string | null;
  }[];
  notifications: { channel: string; sent: number; failed: number; pending: number }[];
  reconciliation: {
    network: string;
    lastRunAt: string | null;
    lastRunOk: boolean | null;
    mismatchCount: number | null;
  }[];
  database: {
    usedBytes: number | null;
    limitBytes: number | null;
    lastFullBackupAt: string | null;
  } | null;
  heartbeat: { lastAt: string | null } | null;
}

export type ExportDataset = "ACTIVITY" | "LOGINS" | "TRANSACTIONS" | "VISITS";

const BASE = "/admin/monitoring";

function withQuery(path: string, values: Record<string, string | number | undefined>): string {
  const params = new URLSearchParams();
  for (const [key, value] of Object.entries(values)) {
    if (value !== undefined && value !== "") params.set(key, String(value));
  }
  const qs = params.toString();
  return `${BASE}/${path}${qs ? `?${qs}` : ""}`;
}

export function getMonitoringOverview(period: ResolvedPeriod): Promise<MonitoringOverview> {
  return apiClient(withQuery("overview", { ...period }));
}

export function getMonitoringAttention(): Promise<AttentionList> {
  return apiClient(withQuery("attention", {}));
}

export function getMonitoringActivity(
  { from, to }: ResolvedPeriod,
  filters: ActivityFilters,
  cursor?: string,
  pageSize = 50,
): Promise<ActivityPage> {
  return apiClient(
    withQuery("activity", {
      types: filters.types.join(","),
      steamId: filters.steamId,
      transactionId: filters.transactionId,
      from,
      to,
      cursor,
      pageSize,
    }),
  );
}

export function getMonitoringLogins(
  { from, to }: ResolvedPeriod,
  filters: LoginFilters,
  page: number,
  pageSize: number,
): Promise<LoginList> {
  return apiClient(withQuery("logins", { ...filters, from, to, page, pageSize }));
}

export function getMonitoringVisits(period: ResolvedPeriod): Promise<VisitStats> {
  return apiClient(withQuery("visits", { ...period }));
}

export function getVisitSessions(
  { from, to }: ResolvedPeriod,
  { hasErrors, ...filters }: VisitSessionFilters,
  page: number,
  pageSize: number,
): Promise<VisitSessionPage> {
  return apiClient(
    withQuery("visits/sessions", {
      ...filters,
      hasErrors: hasErrors ? "true" : undefined,
      from,
      to,
      page,
      pageSize,
    }),
  );
}

export function getVisitSession(id: string): Promise<VisitSessionDetail> {
  return apiClient(withQuery(`visits/sessions/${encodeURIComponent(id)}`, {}));
}

export function getMonitoringSystem(): Promise<SystemStatus> {
  return apiClient(withQuery("system", {}));
}

export function downloadMonitoringExport(
  dataset: ExportDataset,
  { from, to }: ResolvedPeriod,
): Promise<ApiDownload> {
  return apiDownload(withQuery("export", { dataset, from, to }));
}
