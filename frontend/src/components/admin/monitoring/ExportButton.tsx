"use client";

import { useState } from "react";
import { useTranslations } from "next-intl";
import { Download } from "lucide-react";
import { useToast } from "@/components/common";
import { Button } from "@/components/ui/Button";
import { downloadMonitoringExport, type ExportDataset } from "@/lib/api/monitoring";
import { resolvePeriod, toLocalDay, type PeriodSelection } from "@/lib/monitoring/period";

/**
 * Downloads one dataset of the chosen period as CSV. The file covers the whole
 * period — the filters on the screen do not narrow it, and the text beside the
 * button says so.
 */
export function ExportButton({
  dataset,
  period,
}: {
  dataset: ExportDataset;
  period: PeriodSelection;
}) {
  const t = useTranslations("adminMonitoring.export");
  const { push } = useToast();
  const [busy, setBusy] = useState(false);

  async function download() {
    setBusy(true);
    try {
      const range = resolvePeriod(period);
      const { blob, truncated } = await downloadMonitoringExport(dataset, range);
      const days = [range.from, range.to].map((iso) => toLocalDay(new Date(iso))).join("_");
      const url = URL.createObjectURL(blob);
      const link = document.createElement("a");
      link.href = url;
      link.download = `skinora-${dataset.toLowerCase()}-${days}.csv`;
      document.body.append(link);
      link.click();
      link.remove();
      // Safari reads the blob after the click returns.
      window.setTimeout(() => URL.revokeObjectURL(url), 10_000);
      push(
        truncated
          ? { variant: "warning", message: t("truncated") }
          : { variant: "success", message: t("done") },
      );
    } catch {
      push({ variant: "error", message: t("failed") });
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="flex flex-wrap items-center gap-x-3 gap-y-1">
      <Button variant="outline" size="sm" disabled={busy} onClick={() => void download()}>
        <Download className="h-3.5 w-3.5" aria-hidden="true" />
        {busy ? t("busy") : t(`datasets.${dataset}`)}
      </Button>
      <span className="text-xs text-fg-subtle">{t("scope")}</span>
    </div>
  );
}
