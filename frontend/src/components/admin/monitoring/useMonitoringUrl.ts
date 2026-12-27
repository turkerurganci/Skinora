"use client";

import { useCallback, useMemo } from "react";
import { usePathname, useRouter, useSearchParams } from "next/navigation";
import { MONITORING_TABS, type MonitoringTab } from "@/lib/monitoring/catalog";
import { parsePeriod, periodParams, type PeriodSelection } from "@/lib/monitoring/period";

type Params = Record<string, string | undefined>;

function build(pathname: string, params: URLSearchParams): string {
  const qs = params.toString();
  return qs ? `${pathname}?${qs}` : pathname;
}

/**
 * T172s — S23 keeps its state in the address: tab, period, filters and the open
 * visit. A view can be shared and the browser's back button works.
 */
export function useMonitoringUrl() {
  const router = useRouter();
  const pathname = usePathname();
  const searchParams = useSearchParams();

  // Everything below depends on the values, not on the params object, which is
  // rebuilt on every navigation.
  const raw = searchParams.toString();
  const period = useMemo(() => parsePeriod(new URLSearchParams(raw)), [raw]);
  const requested = searchParams.get("tab") ?? "";
  const tab = (MONITORING_TABS as readonly string[]).includes(requested)
    ? (requested as MonitoringTab)
    : "overview";

  /** Address of a tab: keeps the period, drops the other tab's filters. */
  const tabHref = useCallback(
    (target: MonitoringTab, extra: Params = {}, nextPeriod: PeriodSelection = period) => {
      const params = new URLSearchParams();
      if (target !== "overview") params.set("tab", target);
      for (const [key, value] of Object.entries({ ...periodParams(nextPeriod), ...extra })) {
        if (value) params.set(key, value);
      }
      return build(pathname, params);
    },
    [pathname, period],
  );

  /** Changes some parameters in place, without moving the scroll position. */
  const setParams = useCallback(
    (next: Params) => {
      const params = new URLSearchParams(raw);
      for (const [key, value] of Object.entries(next)) {
        if (value) params.set(key, value);
        else params.delete(key);
      }
      router.replace(build(pathname, params), { scroll: false });
    },
    [router, pathname, raw],
  );

  const page = Number(searchParams.get("page"));
  return {
    tab,
    period,
    tabHref,
    setParams,
    get: (key: string) => searchParams.get(key) ?? undefined,
    page: Number.isInteger(page) && page > 0 ? page : 1,
  };
}

/** Address of a tab from another admin page. */
export function monitoringHref(
  locale: string,
  tab: MonitoringTab,
  period: PeriodSelection,
  extra: Params = {},
): string {
  const params = new URLSearchParams({ tab });
  for (const [key, value] of Object.entries({ ...periodParams(period), ...extra })) {
    if (value) params.set(key, value);
  }
  return build(`/${locale}/admin/monitoring`, params);
}
