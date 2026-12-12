import { useTranslations } from "next-intl";

export function SuspendedBanner() {
  const t = useTranslations("dashboard.suspended");
  return (
    <div
      role="alert"
      className="rounded-[var(--radius-card)] border border-warning/30 bg-warning-soft px-4 py-3 text-sm text-warning-text"
    >
      {t("banner")}
    </div>
  );
}
