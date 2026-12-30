"use client";

import Link from "next/link";
import { usePathname } from "next/navigation";
import { useLocale, useTranslations } from "next-intl";
import { Bell, LayoutDashboard, Plus, ShieldCheck, Store } from "lucide-react";
import { useAuthStore } from "@/lib/stores/auth-store";
import { LanguageSelector } from "@/components/common/LanguageSelector";
import { ThemeToggle } from "@/components/ui/ThemeToggle";
import { Logo } from "@/components/brand/Logo";
import { buttonClasses } from "@/components/ui/Button";
import { MARKET_PATHS } from "@/lib/market/catalog";
import { useSiteState } from "@/lib/site/SiteState";
import { cn } from "@/lib/utils/cn";
import { navBreakpoint } from "./navBreakpoint";
import { UserMenu } from "./UserMenu";

export interface HeaderProps {
  className?: string;
  unreadNotifications?: number;
}

/**
 * T172i — üst başlık. Anonim ziyaretçide yalnız logo, (açılışta) sayfa içi
 * menü, dil, tema ve "Steam ile giriş" (tur Orta 1). Oturum açmışta panel,
 * işlemler, yeni işlem, bildirim ve hesap menüsü.
 */
export function Header({ className, unreadNotifications = 0 }: HeaderProps) {
  const t = useTranslations("nav");
  const locale = useLocale();
  const isAuthenticated = useAuthStore((s) => s.isAuthenticated);
  const href = (path: string) => `/${locale}${path}`;

  return (
    <header
      className={cn(
        "sticky top-0 z-40 border-b border-line bg-bg/80 backdrop-blur-md supports-[backdrop-filter]:bg-bg/70",
        className,
      )}
    >
      <a
        href="#main"
        className="sr-only focus:not-sr-only focus:absolute focus:left-4 focus:top-3 focus:z-50 focus:rounded-[var(--radius-control)] focus:bg-accent focus:px-3 focus:py-2 focus:text-accent-fg"
      >
        {t("skipToContent")}
      </a>
      <div className="mx-auto flex h-16 max-w-6xl items-center justify-between gap-3 px-4 sm:px-6">
        <div className="flex min-w-0 items-center gap-8">
          <Link
            href={isAuthenticated ? href("/dashboard") : href("/")}
            aria-label="Skinora"
            className="rounded-[var(--radius-control)]"
          >
            <Logo />
          </Link>
          {isAuthenticated ? <AuthedNav /> : <PublicNav />}
        </div>
        <div className="flex items-center gap-1 sm:gap-2">
          {isAuthenticated ? (
            <AuthedActions unread={unreadNotifications} />
          ) : (
            <>
              <LanguageSelector />
              <ThemeToggle />
              {/* T172i doğrulama tur 3 S4-3 — 390 px'de uzun etiket ("通过 Steam
                  登录", "Iniciar sesión con Steam") dil seçiciyi ve logoyu
                  sıkıştırıyordu; telefonda kısa etiket. */}
              <Link
                href={href("/auth/login")}
                className={buttonClasses({
                  size: "md",
                  className: "ml-1 shrink-0 whitespace-nowrap",
                })}
                data-testid="header-sign-in"
              >
                <span className="sm:hidden">{t("signInShort")}</span>
                <span className="hidden sm:inline">{t("signIn")}</span>
              </Link>
            </>
          )}
        </div>
      </div>
    </header>
  );
}

function PublicNav() {
  const t = useTranslations("nav");
  const locale = useLocale();
  // T208 — pazar yeri açıkken tanıtım sayfası `/` değil `/private-sale`'dir.
  const { marketplaceOpen } = useSiteState();
  const landing = `/${locale}${marketplaceOpen ? MARKET_PATHS.privateSale : ""}`;
  const links = [
    { href: `${landing}#how-it-works`, label: t("howItWorks") },
    { href: `${landing}#fees`, label: t("fees") },
    { href: `${landing}#security`, label: t("security") },
    { href: `/${locale}/support`, label: t("support") },
  ];
  return (
    <nav className="hidden items-center gap-1 md:flex" aria-label={t("primary")}>
      {links.map((l) => (
        <Link
          key={l.href}
          href={l.href}
          className="rounded-[var(--radius-control)] px-3 py-2 text-sm text-fg-muted transition-colors hover:text-fg"
        >
          {l.label}
        </Link>
      ))}
    </nav>
  );
}

function AuthedNav() {
  const t = useTranslations("nav");
  const locale = useLocale();
  const pathname = usePathname();
  const isAdmin = useAuthStore((s) => s.isAdmin);
  const { marketplaceOpen } = useSiteState();
  const links: {
    href: string;
    label: string;
    icon: typeof LayoutDashboard;
    testId?: string;
    track?: string;
  }[] = [{ href: `/${locale}/dashboard`, label: t("dashboard"), icon: LayoutDashboard }];
  // T208 (04 §7.17, 02 §24.1 istisna 10) — kapalıyken bağlantı yoktur.
  if (marketplaceOpen) {
    links.unshift({
      href: `/${locale}${MARKET_PATHS.home}`,
      label: t("market"),
      icon: Store,
      testId: "nav-market",
      track: "MARKET_OPEN",
    });
  }
  // T172m (backlog FE-AdminPanelLinkInMainHeader) — the super admin could not
  // find the panel after signing in and typed the address by hand. Same rule
  // as AdminGuard: `isAdmin` is `isAdminRole(me.role)` (AuthInitializer); a
  // non-admin never gets the link rendered. The panel still guards itself.
  if (isAdmin) {
    links.push({
      href: `/${locale}/admin/dashboard`,
      label: t("adminPanel"),
      icon: ShieldCheck,
      testId: "nav-admin-panel",
    });
  }
  return (
    <nav
      className={cn("hidden items-center gap-1", navBreakpoint(marketplaceOpen).row)}
      aria-label={t("primary")}
      data-testid="nav-row"
    >
      {links.map((l) => {
        const active = pathname === l.href;
        return (
          <Link
            key={l.href}
            href={l.href}
            data-testid={l.testId}
            data-track={l.track}
            aria-current={active ? "page" : undefined}
            className={cn(
              "inline-flex items-center gap-2 rounded-[var(--radius-control)] px-3 py-2 text-sm transition-colors",
              active ? "bg-surface-2 text-fg" : "text-fg-muted hover:text-fg",
            )}
          >
            <l.icon className="h-4 w-4" aria-hidden="true" />
            {l.label}
          </Link>
        );
      })}
    </nav>
  );
}

function AuthedActions({ unread }: { unread: number }) {
  const t = useTranslations("nav");
  const locale = useLocale();
  return (
    <>
      <Link
        href={`/${locale}/transactions/new`}
        className={buttonClasses({ size: "sm", className: "mr-1 hidden h-9 sm:inline-flex" })}
      >
        <Plus className="h-4 w-4" aria-hidden="true" />
        {t("newTransaction")}
      </Link>
      <Link
        href={`/${locale}/notifications`}
        className="relative inline-flex h-11 w-11 items-center justify-center rounded-[var(--radius-control)] text-fg-muted transition-colors hover:bg-surface-2 hover:text-fg"
        aria-label={
          unread > 0 ? `${t("notifications")} (${unread} ${t("unread")})` : t("notifications")
        }
        data-testid="nav-notifications"
      >
        <Bell className="h-[18px] w-[18px]" aria-hidden="true" />
        {unread > 0 && (
          <span
            className="num absolute right-1.5 top-1.5 inline-flex h-[18px] min-w-[18px] items-center justify-center rounded-full bg-accent px-1 text-[10px] font-semibold text-accent-fg ring-2 ring-bg"
            aria-hidden="true"
          >
            {unread > 99 ? "99+" : unread}
          </span>
        )}
      </Link>
      <span className="hidden sm:contents">
        <LanguageSelector />
        <ThemeToggle />
      </span>
      <UserMenu />
    </>
  );
}
