"use client";

import { useQueryClient } from "@tanstack/react-query";
import { useTranslations } from "next-intl";
import { ReceiptText } from "lucide-react";
import { EmptyState } from "@/components/common/EmptyState";
import { SignInRequired } from "@/components/common/SignInRequired";
import { userIdOf } from "@/lib/auth/accessToken";
import type { PlacedOrder } from "@/lib/market/checkout";
import { formatMarketPrice } from "@/lib/market/format";
import { useAuthStore } from "@/lib/stores/auth-store";
import { MarketShell } from "./MarketShell";
import { marketNetworkLabel } from "./NetworkChoice";

/**
 * S29'un yeri (T210). Ekranın kendisi T211'dedir; o gelene kadar az önce verilen
 * siparişin özeti MK19'un cevabından yazılır. Başka durumda sayfa sipariş
 * hakkında hiçbir şey söylemez: burada sunucuya sorulmaz.
 */
export function MarketOrder({ orderId }: { orderId: string }) {
  const t = useTranslations("marketOrder");
  const tSignIn = useTranslations("marketCommon.signIn");
  const isAuthenticated = useAuthStore((s) => s.isAuthenticated);
  const userId = userIdOf(useAuthStore((s) => s.accessToken)) ?? "";
  const placed = useQueryClient().getQueryData<PlacedOrder>(["market", userId, "placed", orderId]);

  if (!isAuthenticated) {
    return (
      <MarketShell>
        <SignInRequired title={tSignIn("title")} message={tSignIn("message")} />
      </MarketShell>
    );
  }
  const minutes = placed?.stage === "AWAITING_SELLER" ? placed.approvalTimeoutMinutes : null;
  return (
    <MarketShell>
      <h1 className="sr-only">{t("title")}</h1>
      <div data-testid="order-placeholder">
        <EmptyState
          icon={<ReceiptText className="h-6 w-6" />}
          title={t(minutes !== null ? "placed.title" : "soon.title")}
          description={
            minutes !== null ? t("placed.description", { minutes }) : t("soon.description")
          }
        />
        {placed && (
          <p className="num mt-4 text-center text-sm text-fg-muted">
            {[
              placed.number,
              placed.itemName,
              placed.network && marketNetworkLabel(placed.network),
              placed.totalAmount && formatMarketPrice(placed.totalAmount),
            ]
              .filter(Boolean)
              .join(" · ")}
          </p>
        )}
      </div>
    </MarketShell>
  );
}
