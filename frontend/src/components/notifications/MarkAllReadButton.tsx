"use client";

import { useTranslations } from "next-intl";
import { CheckCheck } from "lucide-react";
import { buttonClasses } from "@/components/ui/Button";
import { useMarkAllRead } from "@/lib/hooks/useNotificationMutations";

export interface MarkAllReadButtonProps {
  /**
   * When `false` the link is rendered disabled — there is nothing to mark
   * (either the list is empty or all rows are already read).
   */
  enabled: boolean;
}

export function MarkAllReadButton({ enabled }: MarkAllReadButtonProps) {
  const t = useTranslations("notificationsInbox");
  const markAll = useMarkAllRead();

  const disabled = !enabled || markAll.isPending;

  return (
    <button
      type="button"
      data-track="NOTIFICATIONS_READ_ALL"
      onClick={() => markAll.mutate()}
      disabled={disabled}
      className={buttonClasses({ variant: "secondary", size: "sm", className: "gap-1.5" })}
    >
      <CheckCheck className="h-4 w-4" aria-hidden="true" />
      {markAll.isPending ? t("markAllRead.pending") : t("markAllRead.label")}
    </button>
  );
}
