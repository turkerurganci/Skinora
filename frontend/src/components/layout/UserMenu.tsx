"use client";

import { useEffect, useRef, useState } from "react";
import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { useLocale, useTranslations } from "next-intl";
import {
  ChevronDown,
  LayoutDashboard,
  LifeBuoy,
  LogOut,
  Plus,
  Settings,
  ShieldCheck,
  ShoppingBag,
  Store,
  Tag,
  UserRound,
} from "lucide-react";
import { useAuthStore } from "@/lib/stores/auth-store";
import { LanguageSelector } from "@/components/common/LanguageSelector";
import { ThemeToggle } from "@/components/ui/ThemeToggle";
import { signOut } from "@/lib/auth/signOut";
import { MARKET_PATHS } from "@/lib/market/catalog";
import { useSiteState } from "@/lib/site/SiteState";
import { cn } from "@/lib/utils/cn";
import { navBreakpoint } from "./navBreakpoint";

/**
 * Hesap menüsü. P2P başlığında ve pazar yeri başlığında (T208, 04 §7.8) aynı
 * menüdür; `market` yalnız ilk bölümün içeriğini değiştirir. Pazar yeri
 * bağlantıları pazar yeri kapalıyken çizilmez (süren sipariş ya da ilan varken
 * kalması T212'dedir).
 */
export function UserMenu({ market = false }: { market?: boolean }) {
  const t = useTranslations("nav");
  const tMarket = useTranslations("marketCommon");
  const locale = useLocale();
  const router = useRouter();
  const displayName = useAuthStore((s) => s.displayName);
  const avatarUrl = useAuthStore((s) => s.avatarUrl);
  const isAdmin = useAuthStore((s) => s.isAdmin);
  const { marketplaceOpen } = useSiteState();
  const inRow = navBreakpoint(marketplaceOpen).menu;
  const ref = useRef<HTMLDivElement>(null);
  const pathname = usePathname();
  // Menü hangi yolda açıldıysa yalnız orada açık sayılır: gezinince kendiliğinden kapanır.
  const [openOn, setOpenOn] = useState<string | null>(null);
  const open = openOn === pathname;
  const setOpen = (next: boolean | ((o: boolean) => boolean)) => {
    const value = typeof next === "function" ? next(open) : next;
    setOpenOn(value ? pathname : null);
  };

  useEffect(() => {
    if (!open) return;
    const onDown = (e: MouseEvent) => {
      if (ref.current && !ref.current.contains(e.target as Node)) setOpenOn(null);
    };
    const onKey = (e: KeyboardEvent) => e.key === "Escape" && setOpenOn(null);
    document.addEventListener("mousedown", onDown);
    document.addEventListener("keydown", onKey);
    return () => {
      document.removeEventListener("mousedown", onDown);
      document.removeEventListener("keydown", onKey);
    };
  }, [open]);

  // F7a — `Session-NoSignOutInMainHeader`: sıradan kullanıcı oturumunu
  // başlıktan kapatabilmeli (ortak bilgisayar). Düğme menüde kalır.
  async function handleSignOut() {
    await signOut();
    router.replace(`/${locale}`);
  }

  const item =
    "flex min-h-11 w-full items-center gap-3 rounded-[var(--radius-control)] px-3 text-sm text-fg-muted transition-colors hover:bg-surface-2 hover:text-fg";

  return (
    <div ref={ref} className="relative">
      <button
        type="button"
        onClick={() => setOpen((o) => !o)}
        aria-haspopup="menu"
        aria-expanded={open}
        aria-label={t("accountMenu")}
        data-testid="user-menu"
        className="inline-flex h-11 items-center gap-1.5 rounded-[var(--radius-control)] pl-1.5 pr-2 transition-colors hover:bg-surface-2"
      >
        {avatarUrl ? (
          // eslint-disable-next-line @next/next/no-img-element
          <img
            src={avatarUrl}
            alt=""
            className="h-8 w-8 rounded-full object-cover ring-1 ring-line"
          />
        ) : (
          <span
            className="inline-flex h-8 w-8 items-center justify-center rounded-full bg-accent-soft text-sm font-semibold text-accent-text"
            aria-hidden="true"
          >
            {displayName ? displayName.charAt(0).toUpperCase() : "?"}
          </span>
        )}
        <ChevronDown className="hidden h-4 w-4 text-fg-subtle sm:block" aria-hidden="true" />
      </button>
      {open && (
        <div
          role="menu"
          className="animate-rise absolute right-0 z-50 mt-2 w-64 rounded-xl border border-line bg-raised p-1.5 shadow-raised"
        >
          {displayName && (
            <div className="truncate border-b border-line px-3 pb-2 pt-1.5 text-sm font-medium text-fg">
              {displayName}
            </div>
          )}
          {(market || marketplaceOpen) && (
            <div className="border-b border-line py-1">
              {!market && (
                <Link
                  role="menuitem"
                  href={`/${locale}${MARKET_PATHS.home}`}
                  className={cn(item, inRow)}
                  data-testid="nav-market-menu"
                  data-track="MARKET_OPEN"
                >
                  <Store className="h-4 w-4" aria-hidden="true" />
                  {t("market")}
                </Link>
              )}
              <Link
                role="menuitem"
                href={`/${locale}${MARKET_PATHS.orders}`}
                className={item}
                data-testid="nav-market-orders"
                data-track="MARKET_ORDERS_OPEN"
              >
                <ShoppingBag className="h-4 w-4" aria-hidden="true" />
                {t("marketOrders")}
              </Link>
              <Link
                role="menuitem"
                href={`/${locale}${MARKET_PATHS.selling}`}
                className={item}
                data-testid="nav-market-selling"
                data-track="MARKET_SELLING_OPEN"
              >
                <Tag className="h-4 w-4" aria-hidden="true" />
                {t("marketSelling")}
              </Link>
            </div>
          )}
          {/* Pazar yeri başlığında panel bağlantısı yoktur; menüde her genişlikte durur. */}
          <div className={cn("py-1", !market && inRow)} data-testid="nav-row-in-menu">
            <Link role="menuitem" href={`/${locale}/dashboard`} className={item}>
              <LayoutDashboard className="h-4 w-4" aria-hidden="true" />
              {market ? tMarket("nav.privateSalePanel") : t("dashboard")}
            </Link>
            {!market && (
              <Link role="menuitem" href={`/${locale}/transactions/new`} className={item}>
                <Plus className="h-4 w-4" aria-hidden="true" />
                {t("newTransaction")}
              </Link>
            )}
            {/* T172m — the phone menu carries the same admin link as the desktop nav. */}
            {isAdmin && (
              <Link
                role="menuitem"
                href={`/${locale}/admin/dashboard`}
                className={item}
                data-testid="nav-admin-panel-mobile"
              >
                <ShieldCheck className="h-4 w-4" aria-hidden="true" />
                {t("adminPanel")}
              </Link>
            )}
          </div>
          <div className="py-1">
            <Link
              role="menuitem"
              href={`/${locale}/profile`}
              className={item}
              data-testid="nav-profile"
            >
              <UserRound className="h-4 w-4" aria-hidden="true" />
              {t("profile")}
            </Link>
            <Link
              role="menuitem"
              href={`/${locale}/settings`}
              className={item}
              data-testid="nav-settings"
            >
              <Settings className="h-4 w-4" aria-hidden="true" />
              {t("settings")}
            </Link>
            <Link role="menuitem" href={`/${locale}/support`} className={item}>
              <LifeBuoy className="h-4 w-4" aria-hidden="true" />
              {t("support")}
            </Link>
          </div>
          <div className="flex items-center justify-between gap-2 border-t border-line px-1.5 pt-1.5 sm:hidden">
            <LanguageSelector />
            <ThemeToggle />
          </div>
          <div className="border-t border-line pt-1">
            <button
              type="button"
              role="menuitem"
              onClick={() => void handleSignOut()}
              data-track="SIGN_OUT"
              data-testid="sign-out"
              className={cn(item, "hover:text-danger-text")}
            >
              <LogOut className="h-4 w-4" aria-hidden="true" />
              {t("signOut")}
            </button>
          </div>
        </div>
      )}
    </div>
  );
}
