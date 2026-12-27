"use client";

import { useMemo } from "react";
import { useLocale, useTranslations } from "next-intl";
import { ROUTE_LABEL_IDS, VISITOR_ERROR_CODES } from "@/lib/monitoring/catalog";
import { tDynamic } from "@/lib/i18n/dynamicKey";
import { networkLabel, parseNetwork } from "@/lib/utils/blockchain";
import { formatNumber, formatPercent, formatStablecoin } from "@/lib/utils/format";
import type { KpiUnit, MonitoringUser } from "@/lib/api/monitoring";

/**
 * T172s — one place that turns wire values into words. Every lookup has a
 * readable fallback, so a value this build does not know never appears as a
 * raw code (04 §8.12).
 */
export function useMonitoringLabels() {
  const locale = useLocale();
  const t = useTranslations("adminMonitoring");
  const tStatus = useTranslations("status");
  const tAudit = useTranslations("adminAuditLog.action");

  return useMemo(() => {
    const unknown = t("unknown");
    const word = (group: string, value: string | null | undefined, fallback = unknown) =>
      value ? tDynamic(t, `${group}.${value}`, fallback) : fallback;

    const number = (value: number) => formatNumber(value, locale);
    const amount = (value: string | number) => formatStablecoin(Number(value), "USDT");

    /** 45 → "45 min"; 200 → "3 h 20 min"; 3000 → "2 d 2 h". */
    const minutes = (value: number): string => {
      const total = Math.round(value);
      if (total < 1) return t("duration.lessThanMinute");
      if (total < 60) return t("duration.minutes", { minutes: total });
      const hours = Math.floor(total / 60);
      if (hours < 48) {
        const rest = total % 60;
        return rest === 0
          ? t("duration.hours", { hours })
          : t("duration.hoursMinutes", { hours, minutes: rest });
      }
      const days = Math.floor(hours / 24);
      const rest = hours % 24;
      return rest === 0
        ? t("duration.days", { days })
        : t("duration.daysHours", { days, hours: rest });
    };

    const seconds = (value: number): string =>
      value < 60
        ? t("duration.seconds", { seconds: Math.max(0, Math.round(value)) })
        : minutes(value / 60);

    return {
      number,
      amount,
      minutes,
      seconds,
      unit(value: string | number, unit: KpiUnit): string {
        const n = Number(value);
        if (unit === "USDT") return amount(n);
        if (unit === "PERCENT") return formatPercent(n, locale);
        if (unit === "MINUTES") return minutes(n);
        return number(n);
      },
      relative(value: string, now: number): string {
        const diff = Math.round((Date.parse(value) - now) / 1000);
        const format = new Intl.RelativeTimeFormat(locale, { numeric: "auto" });
        const size = Math.abs(diff);
        if (size < 60) return t("justNow");
        if (size < 3600) return format.format(Math.round(diff / 60), "minute");
        if (size < 172_800) return format.format(Math.round(diff / 3600), "hour");
        return format.format(Math.round(diff / 86_400), "day");
      },
      country(code: string | null | undefined): string {
        if (code === "T1") return t("torNetwork");
        if (!code || !/^[A-Z]{2}$/.test(code) || code === "XX") return t("unknownCountry");
        try {
          return new Intl.DisplayNames(locale, { type: "region" }).of(code) ?? code;
        } catch {
          return t("unknownCountry");
        }
      },
      language(code: string): string {
        try {
          return new Intl.DisplayNames(locale, { type: "language" }).of(code) ?? unknown;
        } catch {
          return unknown;
        }
      },
      device: (device: string | null | undefined) => device || t("unknownDevice"),
      deviceType: (type: string | null | undefined) => word("deviceTypes", type),
      route(key: string | null | undefined): string {
        const id = key ? (ROUTE_LABEL_IDS as Record<string, string>)[key] : undefined;
        return word("routes", id, t("routes.other"));
      },
      status: (status: string | null | undefined) =>
        status ? tDynamic(tStatus, status, unknown) : unknown,
      /** Transaction stage in words a visitor would use ("Payment received"). */
      stage: (value: string) =>
        tDynamic(t, `funnel.stages.${value}`, tDynamic(tStatus, value, unknown)),
      network(value: string | null | undefined): string {
        const network = parseNetwork(value);
        return network ? networkLabel(network) : unknown;
      },
      reason: (value: string | null | undefined) => word("reasons", value, t("reasons.other")),
      action: (value: string | null | undefined) => word("actions", value, t("actions.other")),
      error: (value: string | null | undefined) => word("errors", value, t("errors.other")),
      isKnownError: (value: string) => (VISITOR_ERROR_CODES as readonly string[]).includes(value),
      trigger: (value: string | null | undefined) => word("triggers", value, ""),
      movement: (value: string | null | undefined) => word("movements", value),
      movementStatus: (value: string | null | undefined) => word("movementStatus", value),
      dispute: (value: string | null | undefined) => word("disputeTypes", value),
      disputeStatus: (value: string | null | undefined) => word("disputeStatus", value),
      flag: (value: string | null | undefined) => word("flagTypes", value),
      flagStatus: (value: string | null | undefined) => word("flagStatus", value),
      audit: (value: string | null | undefined) =>
        value ? tDynamic(tAudit, value, t("activity.otherAdminAction")) : unknown,
      channel: (value: string | null | undefined) => word("channels", value),
      component: (value: string | null | undefined) => word("components", value),
      /** Example of an attention row: an item name, an IP, or a code to translate. */
      sample(value: string | null | undefined): string {
        if (!value || !/^[A-Z][A-Z0-9_]+$/.test(value)) return value ?? "";
        const network = parseNetwork(value);
        if (network) return networkLabel(network);
        return word("components", value, word("channels", value, ""));
      },
      /** Extra word of an action: which network, channel, language or theme. */
      actionDetail(value: string | null | undefined): string {
        if (!value) return "";
        const network = parseNetwork(value);
        if (network) return networkLabel(network);
        return word("channels", value, word("actionDetails", value, ""));
      },
      /** Why exactly a sign-in was refused, when the server knows more. */
      rejectionDetail(reason: string | null, detail: string | null): string {
        if (!detail) return "";
        if (reason === "GEO_BLOCKED") return "";
        if (reason === "SANCTIONS_MATCH") return t("logins.sanctionsList", { list: detail });
        const age = /^accountAgeDays=(\d+);requiredDays=(\d+)$/.exec(detail);
        return age
          ? t("logins.accountAge", { days: Number(age[1]), required: Number(age[2]) })
          : "";
      },
      endReason: (value: string | null | undefined) =>
        word("endReasons", value, t("endReasons.other")),
      userName: (user: MonitoringUser | null, fallback: string) =>
        user?.displayName || user?.steamId || fallback,
    };
  }, [locale, t, tStatus, tAudit]);
}

export type MonitoringLabels = ReturnType<typeof useMonitoringLabels>;
