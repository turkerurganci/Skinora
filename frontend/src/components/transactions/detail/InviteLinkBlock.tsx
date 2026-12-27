"use client";

import { useSyncExternalStore } from "react";
import { useLocale, useTranslations } from "next-intl";
import { Link2, UserCheck } from "lucide-react";
import type { TransactionDetailInviteInfo } from "@/lib/api/transactions";
import { CopyButton } from "@/components/common";

export interface InviteLinkBlockProps {
  inviteInfo: TransactionDetailInviteInfo;
}

/** A Steam-ID-targeted listing gets the plain detail path, not an invite token (02 §6.1). */
export function isTargetedInvite(inviteInfo: TransactionDetailInviteInfo): boolean {
  return inviteInfo.inviteUrl.startsWith("/transactions/");
}

const subscribeNothing = () => () => {};

/**
 * 04 §7.3 — CREATED + satıcı görünüm. Alıcı kayıtlıysa "bildirim gönderildi"
 * bilgisi; değilse kopyalanabilir bağlantı.
 *
 * T172i (Orta 17): the server's path is relative, so the copied link was not
 * something a buyer could open; it is now absolute and locale-prefixed. A
 * Steam-ID-targeted listing says that only the named account can accept it,
 * an open link says the first comer can.
 */
export function InviteLinkBlock({ inviteInfo }: InviteLinkBlockProps) {
  const t = useTranslations("transactionDetail.invite");
  const locale = useLocale();
  // The origin is only known in the browser; the server render shows the path.
  const origin = useSyncExternalStore(
    subscribeNothing,
    () => window.location.origin,
    () => "",
  );

  if (inviteInfo.buyerRegistered) {
    return (
      <div className="flex gap-2 rounded-[var(--radius-control)] border border-accent/30 bg-accent-soft p-3 text-sm text-accent-text">
        <UserCheck className="mt-0.5 h-4 w-4 shrink-0" aria-hidden="true" />
        {inviteInfo.buyerNotified ? t("buyerNotified") : t("buyerWillBeNotified")}
      </div>
    );
  }

  const targeted = isTargetedInvite(inviteInfo);
  const url = `${origin}/${locale}${inviteInfo.inviteUrl}`;
  return (
    <section
      className="surface-card space-y-3 p-4"
      aria-labelledby="invite-link-title"
      data-testid="invite-link-block"
    >
      <div className="flex items-start gap-3">
        <span className="flex h-9 w-9 shrink-0 items-center justify-center rounded-[var(--radius-control)] bg-accent-soft text-accent-text">
          <Link2 className="h-4 w-4" aria-hidden="true" />
        </span>
        <div className="space-y-0.5">
          <h2 id="invite-link-title" className="text-base font-semibold text-fg">
            {t("shareLinkLabel")}
          </h2>
          <p className="text-sm text-fg-muted">
            {targeted ? t("descriptionTargeted") : t("description")}
          </p>
        </div>
      </div>
      <div className="flex items-center gap-2 rounded-[var(--radius-control)] border border-line bg-surface-2 px-3 py-2 font-mono text-xs text-fg">
        <span className="min-w-0 flex-1 break-all" data-testid="invite-link-url">
          {url}
        </span>
        <CopyButton value={url} track="INVITE_LINK_COPY" />
      </div>
    </section>
  );
}
