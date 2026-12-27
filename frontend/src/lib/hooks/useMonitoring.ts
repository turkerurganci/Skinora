"use client";

import { keepPreviousData, useInfiniteQuery, useQuery } from "@tanstack/react-query";
import { getMe } from "@/lib/api/auth";
import {
  getMonitoringActivity,
  getMonitoringAttention,
  getMonitoringLogins,
  getMonitoringOverview,
  getMonitoringSystem,
  getMonitoringVisits,
  getVisitSession,
  getVisitSessions,
  type ActivityFilters,
  type LoginFilters,
  type VisitSessionFilters,
} from "@/lib/api/monitoring";
import { permissionForAdminRoute } from "@/lib/admin/routePermissions";
import { hasAnyPermission } from "@/lib/auth/roles";
import { resolvePeriod, type PeriodSelection } from "@/lib/monitoring/period";

/**
 * T172s — S23 queries. The key holds the SELECTION ("last 7 days"), the range
 * is worked out at fetch time, so an automatic refresh moves "now" forward
 * without emptying the screen. React Query pauses the interval while the
 * browser tab is hidden.
 */
export const REFRESH_MS = 30_000;

/** `false` = automatic refresh is off. */
export type RefreshInterval = number | false;

const ROOT = ["admin", "monitoring"] as const;

const periodKey = (p: PeriodSelection) => [p.preset, p.from ?? null, p.to ?? null] as const;

export function useMonitoringOverview(period: PeriodSelection, refetchInterval: RefreshInterval) {
  return useQuery({
    queryKey: [...ROOT, "overview", ...periodKey(period)],
    queryFn: () => getMonitoringOverview(resolvePeriod(period)),
    placeholderData: keepPreviousData,
    refetchInterval,
  });
}

export function useMonitoringAttention(refetchInterval: RefreshInterval) {
  return useQuery({
    queryKey: [...ROOT, "attention"],
    queryFn: getMonitoringAttention,
    refetchInterval,
  });
}

export function useMonitoringActivity(
  period: PeriodSelection,
  filters: ActivityFilters,
  refetchInterval: RefreshInterval,
) {
  return useInfiniteQuery({
    queryKey: [
      ...ROOT,
      "activity",
      ...periodKey(period),
      filters.types.join(","),
      filters.steamId ?? null,
      filters.transactionId ?? null,
    ],
    queryFn: ({ pageParam }) =>
      getMonitoringActivity(resolvePeriod(period), filters, pageParam ?? undefined),
    initialPageParam: null as string | null,
    getNextPageParam: (last) => last.nextCursor,
    placeholderData: keepPreviousData,
    // Older pages are open → the reader is looking back; new rows on top would
    // push the list away from under them.
    refetchInterval: (query) =>
      (query.state.data?.pages.length ?? 0) > 1 ? false : refetchInterval,
  });
}

export function useMonitoringLogins(
  period: PeriodSelection,
  filters: LoginFilters,
  page: number,
  pageSize: number,
  options: { refetchInterval?: RefreshInterval; enabled?: boolean } = {},
) {
  return useQuery({
    queryKey: [...ROOT, "logins", ...periodKey(period), filters, page, pageSize],
    queryFn: () => getMonitoringLogins(resolvePeriod(period), filters, page, pageSize),
    placeholderData: keepPreviousData,
    refetchInterval: options.refetchInterval ?? false,
    enabled: options.enabled ?? true,
  });
}

export function useMonitoringVisits(period: PeriodSelection, refetchInterval: RefreshInterval) {
  return useQuery({
    queryKey: [...ROOT, "visits", ...periodKey(period)],
    queryFn: () => getMonitoringVisits(resolvePeriod(period)),
    placeholderData: keepPreviousData,
    refetchInterval,
  });
}

export function useVisitSessions(
  period: PeriodSelection,
  filters: VisitSessionFilters,
  page: number,
  pageSize: number,
  options: { refetchInterval?: RefreshInterval; enabled?: boolean } = {},
) {
  return useQuery({
    queryKey: [...ROOT, "sessions", ...periodKey(period), filters, page, pageSize],
    queryFn: () => getVisitSessions(resolvePeriod(period), filters, page, pageSize),
    placeholderData: keepPreviousData,
    refetchInterval: options.refetchInterval ?? false,
    enabled: options.enabled ?? true,
  });
}

export function useVisitSession(id: string, refetchInterval: RefreshInterval) {
  return useQuery({
    queryKey: [...ROOT, "session", id],
    queryFn: () => getVisitSession(id),
    refetchInterval,
  });
}

export function useMonitoringSystem(refetchInterval: RefreshInterval) {
  return useQuery({
    queryKey: [...ROOT, "system"],
    queryFn: getMonitoringSystem,
    refetchInterval,
  });
}

/**
 * Which admin routes this admin may open. Until `/auth/me` answers the answer
 * is "no": a link that appears a moment later is better than one that leads to
 * a refusal.
 */
export function useCanOpen(): (route: string) => boolean {
  const { data: me } = useQuery({ queryKey: ["auth", "me"], queryFn: getMe });
  return (route) => {
    if (!me) return false;
    const required = permissionForAdminRoute(route);
    if (required === null) return true;
    return hasAnyPermission(
      me.role,
      me.permissions,
      Array.isArray(required) ? required : [required as string],
    );
  };
}
