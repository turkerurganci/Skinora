"use client";

import Link from "next/link";
import { useRouter } from "next/navigation";
import { useLocale, useTranslations } from "next-intl";
import { Store } from "lucide-react";
import { AuthFrame } from "@/components/auth/AuthFrame";
import { GeoBlockScreen } from "@/components/auth/GeoBlockScreen";
import { EmptyState } from "@/components/common/EmptyState";
import { ErrorState } from "@/components/common/ErrorState";
import { buttonClasses } from "@/components/ui/Button";
import { MARKET_PATHS } from "@/lib/market/catalog";
import type { MarketAccess } from "@/lib/market/types";
import { useAuthStore } from "@/lib/stores/auth-store";

/** "Pazar yeri şu an kapalı" (04 §7.8): S24–S28. Ürün, fiyat, satıcı taşımaz. */
export function MarketClosed() {
  const t = useTranslations("marketCommon");
  const locale = useLocale();
  const isAuthenticated = useAuthStore((s) => s.isAuthenticated);
  return (
    <div data-testid="market-closed">
      <EmptyState
        icon={<Store className="h-6 w-6" />}
        title={t("closed.title")}
        description={t("closed.description")}
        action={
          isAuthenticated && (
            <div className="flex flex-wrap justify-center gap-2">
              <Link
                href={`/${locale}${MARKET_PATHS.orders}`}
                className={buttonClasses()}
                data-track="MARKET_ORDERS_OPEN"
              >
                {t("nav.orders")}
              </Link>
              <Link
                href={`/${locale}/dashboard`}
                className={buttonClasses({ variant: "secondary" })}
                data-track="MARKET_PRIVATE_SALE_OPEN"
              >
                {t("nav.privateSale")}
              </Link>
            </div>
          )
        }
      />
    </div>
  );
}

/** Ülkesi yasaklı ziyaretçi: S03a, `/auth/geo-block` ile aynı görünüş. */
export function MarketBlocked() {
  return (
    <AuthFrame>
      <GeoBlockScreen />
    </AuthFrame>
  );
}

/** Pazar yeri yanıt vermedi; adres (arama, kategori) korunur. */
export function MarketFailed({
  reason,
  onRetry,
}: {
  reason: Extract<MarketAccess, { kind: "failed" }>["reason"];
  onRetry?: () => void;
}) {
  const t = useTranslations("marketCommon.failed");
  const router = useRouter();
  return (
    <ErrorState
      kind={reason === "rateLimited" ? "rateLimited" : "server"}
      title={t("title")}
      message={t(reason === "rateLimited" ? "rateLimited" : "message")}
      onRetry={onRetry ?? (() => router.refresh())}
      hideNavigation
    />
  );
}
