"use client";

import { useEffect, useRef, useState } from "react";
import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { useLocale, useTranslations } from "next-intl";
import {
  Bell,
  ChevronDown,
  LayoutDashboard,
  LifeBuoy,
  LogOut,
  Plus,
  Settings,
  ShieldCheck,
  UserRound,
} from "lucide-react";
import { useAuthStore } from "@/lib/stores/auth-store";
import { LanguageSelector } from "@/components/common/LanguageSelector";
import { ThemeToggle } from "@/components/ui/ThemeToggle";
import { Logo } from "@/components/brand/Logo";
import { buttonClasses } from "@/components/ui/Button";
import { signOut } from "@/lib/auth/signOut";
import { cn } from "@/lib/utils/cn";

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
  const links = [
    { href: `/${locale}#how-it-works`, label: t("howItWorks") },
    { href: `/${locale}#fees`, label: t("fees") },
    { href: `/${locale}#security`, label: t("security") },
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
  const links: { href: string; label: string; icon: typeof LayoutDashboard; testId?: string }[] = [
    { href: `/${locale}/dashboard`, label: t("dashboard"), icon: LayoutDashboard },
  ];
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
    <nav className="hidden items-center gap-1 md:flex" aria-label={t("primary")}>
      {links.map((l) => {
        const active = pathname === l.href;
        return (
          <Link
            key={l.href}
            href={l.href}
            data-testid={l.testId}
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

function UserMenu() {
  const t = useTranslations("nav");
  const locale = useLocale();
  const router = useRouter();
  const displayName = useAuthStore((s) => s.displayName);
  const avatarUrl = useAuthStore((s) => s.avatarUrl);
  const isAdmin = useAuthStore((s) => s.isAdmin);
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
          <div className="py-1 md:hidden">
            <Link role="menuitem" href={`/${locale}/dashboard`} className={item}>
              <LayoutDashboard className="h-4 w-4" aria-hidden="true" />
              {t("dashboard")}
            </Link>
            <Link role="menuitem" href={`/${locale}/transactions/new`} className={item}>
              <Plus className="h-4 w-4" aria-hidden="true" />
              {t("newTransaction")}
            </Link>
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
