"use client";

import Link from "next/link";
import { useRouter } from "next/navigation";
import { useLocale, useTranslations } from "next-intl";
import { PackageSearch, Store } from "lucide-react";
import { AuthFrame } from "@/components/auth/AuthFrame";
import { GeoBlockScreen } from "@/components/auth/GeoBlockScreen";
import { EmptyState } from "@/components/common/EmptyState";
import { ErrorState } from "@/components/common/ErrorState";
import { buttonClasses } from "@/components/ui/Button";
import { MARKET_PATHS } from "@/lib/market/catalog";
import type { MarketFailure } from "@/lib/market/types";
import { useAuthStore } from "@/lib/stores/auth-store";
import { MarketShell } from "./MarketShell";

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

export type NotFoundKind = "product" | "seller" | "listing";

/** S25, S26 ve S28: böyle bir ürün, satıcı ya da ilan yok (04 §7.10, §7.11, §7.13). Nedeni yazılmaz. */
export function MarketNotFound({ kind }: { kind: NotFoundKind }) {
  return (
    <MarketShell>
      <NotFoundBox kind={kind} />
    </MarketShell>
  );
}

export function NotFoundBox({ kind }: { kind: NotFoundKind }) {
  const tProduct = useTranslations("marketProduct.notFound");
  const tSeller = useTranslations("marketSeller.notFound");
  const tListing = useTranslations("marketCheckout.notFound");
  const tNav = useTranslations("marketCommon.nav");
  const locale = useLocale();
  const texts = {
    product: [tProduct("title"), tProduct("description"), tNav("all")],
    seller: [tSeller("title"), tSeller("description"), tNav("all")],
    listing: [tListing("title"), tListing("description"), tListing("action")],
  };
  const [title, description, action] = texts[kind];
  return (
    <div data-testid="market-not-found">
      <EmptyState
        icon={<PackageSearch className="h-6 w-6" />}
        title={title}
        description={description}
        action={
          <Link href={`/${locale}${MARKET_PATHS.home}`} className={buttonClasses()}>
            {action}
          </Link>
        }
      />
    </div>
  );
}

/** Pazar yeri yanıt vermedi; adres (arama, kategori) korunur. */
export function MarketFailed({ reason, onRetry }: { reason: MarketFailure; onRetry?: () => void }) {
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
