"use client";

import { Fragment, type ReactNode } from "react";
import Link from "next/link";
import { useLocale, useTranslations } from "next-intl";
import { CircleAlert, CircleCheck, Info, TriangleAlert } from "lucide-react";
import type { ActivityItem } from "@/lib/api/monitoring";
import { notificationErrorKind } from "@/lib/monitoring/catalog";
import { useCanOpen } from "@/lib/hooks/useMonitoring";
import { formatStablecoin } from "@/lib/utils/format";
import { cn } from "@/lib/utils/cn";
import { useMonitoringLabels } from "./labels";
import { MaybeLink } from "./primitives";
import { useMonitoringUrl } from "./useMonitoringUrl";

const SEVERITY = {
  INFO: { Icon: Info, tone: "text-fg-subtle" },
  SUCCESS: { Icon: CircleCheck, tone: "text-success-text" },
  WARNING: { Icon: TriangleAlert, tone: "text-warning-text" },
  CRITICAL: { Icon: CircleAlert, tone: "text-danger-text" },
} as const;

/** Icon with a spoken name, so the level is not carried by the colour alone. */
export function SeverityIcon({ severity }: { severity: ActivityItem["severity"] }) {
  const t = useTranslations("adminMonitoring.severity");
  const { Icon, tone } = SEVERITY[severity] ?? SEVERITY.INFO;
  return (
    <Icon
      role="img"
      aria-label={t(severity in SEVERITY ? severity : "INFO")}
      className={cn("h-4 w-4 shrink-0", tone)}
    />
  );
}

/**
 * One event as a full sentence, with the user and the transaction as links,
 * and a smaller second line for what does not fit into it.
 */
export function ActivitySentence({ item }: { item: ActivityItem }) {
  const t = useTranslations("adminMonitoring.activity");
  const locale = useLocale();
  const labels = useMonitoringLabels();
  const canOpen = useCanOpen();
  const { tabHref } = useMonitoringUrl();

  const data = item.data ?? {};
  const text = (key: string): string | null => {
    const value = data[key];
    return value === null || value === undefined || value === "" ? null : String(value);
  };

  const user = item.user?.steamId ? (
    <MaybeLink
      href={`/${locale}/admin/users/${encodeURIComponent(item.user.steamId)}`}
      allowed={canOpen("/admin/users")}
    >
      {labels.userName(item.user, t("aUser"))}
    </MaybeLink>
  ) : (
    <span className="font-medium text-fg">
      {item.type === "VISIT_STARTED" ? t("anonymousVisitor") : t("aUser")}
    </span>
  );
  const transaction = item.transactionId ? (
    <MaybeLink
      href={`/${locale}/admin/transactions/${item.transactionId}`}
      allowed={canOpen("/admin/transactions")}
    >
      {item.transactionItemName || `#${item.transactionId.slice(0, 8)}`}
    </MaybeLink>
  ) : (
    t("aTransaction")
  );
  const actor =
    item.actorType === "ADMIN" ? t("byAdmin") : item.actorType === "SYSTEM" ? t("bySystem") : null;
  const place = labels.country(text("countryCode"));
  const device = labels.device(text("device"));
  const ip = text("ipAddress");

  let sentence: ReactNode;
  const extra: ReactNode[] = [];

  switch (item.type) {
    case "VISIT_STARTED":
      sentence = t.rich("VISIT_STARTED", { user: () => user, country: place, device });
      extra.push(
        text("referrerHost") ? t("cameFrom", { host: text("referrerHost")! }) : t("cameDirectly"),
        t("firstPage", { page: labels.route(text("entryRouteKey")) }),
      );
      if (text("visitId")) {
        extra.push(
          <Link
            href={tabHref("visits", { visit: text("visitId")! })}
            className="font-medium text-accent-text hover:underline"
          >
            {t("openVisit")}
          </Link>,
        );
      }
      break;
    case "LOGIN":
      sentence = t.rich("LOGIN", { user: () => user, country: place, device });
      if (text("isVpn") === "true") extra.push(t("vpn"));
      if (ip) extra.push(t("ip", { ip }));
      break;
    case "LOGIN_REJECTED": {
      sentence = t.rich("LOGIN_REJECTED", {
        user: () => (item.user ? user : t("someone")),
        reason: labels.reason(text("reason")),
        country: place,
      });
      const detail = labels.rejectionDetail(text("reason"), text("detail"));
      if (detail) extra.push(detail);
      if (ip) extra.push(t("ip", { ip }));
      break;
    }
    case "USER_REGISTERED":
      sentence = t.rich("USER_REGISTERED", { user: () => user });
      break;
    case "TRANSACTION_STATUS": {
      const previous = text("previousStatus");
      const next = text("newStatus");
      const trigger = labels.trigger(text("trigger"));
      const price = text("price");
      if (!previous) {
        sentence = t.rich("TRANSACTION_CREATED", {
          tx: () => transaction,
          price: price ? labels.amount(price) : t("unknownPrice"),
        });
        if (next && next !== "CREATED") extra.push(labels.status(next));
      } else {
        sentence =
          previous === next
            ? t.rich("TRANSACTION_UPDATED", { tx: () => transaction })
            : t.rich("TRANSACTION_STATUS", {
                tx: () => transaction,
                status: labels.status(next),
              });
        if (trigger) extra.push(trigger);
        if (price) extra.push(labels.amount(price));
      }
      extra.push(actor ?? (item.user ? user : null));
      break;
    }
    case "PAYMENT_MOVEMENT": {
      const amount = text("amount");
      sentence = t("PAYMENT_MOVEMENT", {
        movement: labels.movement(text("movementType")),
        amount: amount
          ? formatStablecoin(Number(amount), text("token") ?? "USDT")
          : t("unknownPrice"),
        network: labels.network(text("network")),
        status: labels.movementStatus(text("status")),
      });
      if (item.transactionId) extra.push(transaction);
      break;
    }
    case "DISPUTE_OPENED":
      sentence = t.rich("DISPUTE_OPENED", {
        tx: () => transaction,
        kind: labels.dispute(text("disputeType")),
      });
      if (item.user) extra.push(user);
      break;
    case "DISPUTE_RESOLVED":
      sentence = t.rich("DISPUTE_RESOLVED", {
        tx: () => transaction,
        result: labels.disputeStatus(text("status")),
      });
      break;
    case "FLAG_CREATED":
    case "FLAG_REVIEWED":
      sentence = t(item.type as "FLAG_CREATED" | "FLAG_REVIEWED", {
        kind: labels.flag(text("flagType")),
        result: labels.flagStatus(text("status")),
      });
      if (item.user) extra.push(user);
      if (item.transactionId) extra.push(transaction);
      break;
    case "ADMIN_ACTION":
      sentence = t("ADMIN_ACTION", { action: labels.audit(text("action")) });
      if (item.user) extra.push(user);
      if (item.transactionId) extra.push(transaction);
      break;
    case "NOTIFICATION_FAILED":
      sentence = t("NOTIFICATION_FAILED", {
        channel: labels.channel(text("channel")),
        reason: t(`notificationErrors.${notificationErrorKind(text("error"))}`),
      });
      if (item.user) extra.push(user);
      break;
    default:
      sentence = t("other");
      if (item.user) extra.push(user);
      if (item.transactionId) extra.push(transaction);
  }

  const details = extra.filter((part) => part !== null);
  return (
    <div className="min-w-0 text-sm">
      <p className="break-words text-fg">{sentence}</p>
      {details.length > 0 && (
        <p className="mt-0.5 break-words text-xs text-fg-muted">
          {details.map((part, i) => (
            <Fragment key={i}>
              {i > 0 && " · "}
              {part}
            </Fragment>
          ))}
        </p>
      )}
    </div>
  );
}
