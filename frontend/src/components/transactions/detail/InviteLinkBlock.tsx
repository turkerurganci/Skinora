import { useTranslations } from "next-intl";
import type { TransactionDetailInviteInfo } from "@/lib/api/transactions";
import { CopyButton } from "@/components/common";

export interface InviteLinkBlockProps {
  inviteInfo: TransactionDetailInviteInfo;
}

/**
 * 04 §7.3 — CREATED + satıcı görünüm. Alıcı kayıtlıysa "bildirim gönderildi"
 * bilgisi; kayıt değilse kopyalanabilir davet linki (C12 placeholder).
 */
export function InviteLinkBlock({ inviteInfo }: InviteLinkBlockProps) {
  const t = useTranslations("transactionDetail.invite");
  if (inviteInfo.buyerRegistered) {
    return (
      <div className="rounded-[var(--radius-control)] border border-accent/30 bg-accent-soft p-3 text-sm text-accent-text">
        {inviteInfo.buyerNotified ? t("buyerNotified") : t("buyerWillBeNotified")}
      </div>
    );
  }
  return (
    <section className="space-y-2 rounded-[var(--radius-control)] border border-accent/30 bg-accent-soft p-3 text-sm">
      <p className="font-medium text-accent-text">{t("shareLinkLabel")}</p>
      <p className="text-accent-text">{t("description")}</p>
      <div className="flex flex-wrap items-center gap-2 rounded-[var(--radius-control)] border border-accent/30 bg-surface px-3 py-2 font-mono text-xs text-fg break-all">
        <span className="flex-1">{inviteInfo.inviteUrl}</span>
        <CopyButton value={inviteInfo.inviteUrl} />
      </div>
    </section>
  );
}
