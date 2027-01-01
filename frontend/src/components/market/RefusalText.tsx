"use client";

import type { ReactNode } from "react";
import { useLocale } from "next-intl";
import type { Refusal } from "@/lib/market/refusal";
import { marketNetworkLabel } from "./NetworkChoice";
import { TimeLeft } from "./TradeGate";

type RichTranslator = {
  (key: string): string;
  has(key: string): boolean;
  rich(
    key: string,
    values: Record<string, string | number | ((chunks: ReactNode) => ReactNode)>,
  ): ReactNode;
};

/**
 * T210 — ret kodunun metni (04 §7.12, §7.13). Kodun metni yoksa genel metin
 * yazılır, kodun kendisi hiç gösterilmez. `t`: ekranın ret metinleri.
 */
export function RefusalText({ t, refusal }: { t: unknown; refusal: Refusal }) {
  const locale = useLocale();
  const texts = t as RichTranslator;
  const key = /^[A-Z_]+$/.test(refusal.code) && texts.has(refusal.code) ? refusal.code : "other";
  const { until } = refusal;
  return texts.rich(key, {
    limit: refusal.limit ?? 0,
    days: refusal.days ?? 0,
    network: refusal.network ? marketNetworkLabel(refusal.network) : "",
    hasNetwork: refusal.network ? "yes" : "no",
    hasTime: until === null ? "no" : "yes",
    at:
      until === null
        ? ""
        : new Intl.DateTimeFormat(locale, { dateStyle: "medium", timeStyle: "short" }).format(
            until,
          ),
    time: () => <TimeLeft until={until} />,
  });
}
