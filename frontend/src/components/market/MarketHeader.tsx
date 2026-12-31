"use client";

import type { FormEvent } from "react";
import Link from "next/link";
import { usePathname, useRouter, useSearchParams } from "next/navigation";
import { useLocale, useTranslations } from "next-intl";
import { Bell, Search, Tag } from "lucide-react";
import { Logo } from "@/components/brand/Logo";
import { LanguageSelector } from "@/components/common/LanguageSelector";
import { UserMenu } from "@/components/layout/UserMenu";
import { buttonClasses } from "@/components/ui/Button";
import { ThemeToggle } from "@/components/ui/ThemeToggle";
import {
  MARKET_CATEGORIES,
  MARKET_PATHS,
  asMarketCategory,
  normalizeSearch,
  signInHref,
} from "@/lib/market/catalog";
import { useAuthStore } from "@/lib/stores/auth-store";
import { cn } from "@/lib/utils/cn";

export interface MarketHeaderProps {
  unreadNotifications?: number;
}

/**
 * T208 (04 §7.8, §11.9) — pazar yeri başlığı: üstte logo, arama, "Satışa koy" ve
 * hesap; altta kategoriler. P2P başlığından ayrıdır, o değişmez. Dar ekranda arama
 * ikinci satıra iner, kategoriler yatay kayar.
 *
 * T209 — 1024 px'in altında üst iki satır (112 px) sayfayla birlikte kayar, ekranda
 * yalnız kategori satırı kalır; üç satır telefonda ekranın beşte birini tutuyordu.
 * Klavyeyle başlığa gelinince tamamı geri iner, yoksa odak ekranın dışında kalırdı.
 */
export function MarketHeader({ unreadNotifications = 0 }: MarketHeaderProps) {
  const tNav = useTranslations("nav");
  const t = useTranslations("marketCommon");
  const locale = useLocale();
  const isAuthenticated = useAuthStore((s) => s.isAuthenticated);
  const href = (path: string) => `/${locale}${path}`;

  return (
    <header
      className="sticky top-0 z-40 border-b border-line bg-bg max-lg:-top-28 max-lg:has-[:focus-visible]:top-0"
      data-testid="market-header"
    >
      <a
        href="#main"
        className="sr-only focus:not-sr-only focus:absolute focus:left-4 focus:top-3 focus:z-50 focus:rounded-[var(--radius-control)] focus:bg-accent focus:px-3 focus:py-2 focus:text-accent-fg"
      >
        {tNav("skipToContent")}
      </a>
      <div className="mx-auto flex h-28 max-w-7xl flex-wrap content-center items-center gap-x-3 gap-y-2 px-4 sm:px-6 lg:h-[72px] lg:flex-nowrap lg:gap-x-6">
        <Link
          href={href(MARKET_PATHS.home)}
          aria-label="Skinora"
          className="mr-auto inline-flex rounded-[var(--radius-control)] lg:mr-0"
        >
          <Logo />
        </Link>
        <div className="order-3 flex w-full min-w-0 items-center gap-2 lg:order-none lg:w-auto lg:flex-1">
          <SearchForm />
          <Link
            href={isAuthenticated ? href(MARKET_PATHS.sell) : signInHref(locale, MARKET_PATHS.sell)}
            className={buttonClasses({ className: "shrink-0" })}
            data-testid="market-sell"
            data-track="MARKET_SELL_OPEN"
          >
            <Tag className="hidden h-4 w-4 sm:block" aria-hidden="true" />
            {t("nav.sell")}
          </Link>
        </div>
        <div className="flex items-center gap-1 sm:gap-2">
          {isAuthenticated ? (
            <SignedInActions unread={unreadNotifications} />
          ) : (
            <SignedOutActions />
          )}
        </div>
      </div>
      <CategoryNav />
    </header>
  );
}

function SearchForm() {
  const t = useTranslations("marketCommon.search");
  const locale = useLocale();
  const router = useRouter();
  const current = useSearchParams().get("q") ?? "";
  const action = `/${locale}${MARKET_PATHS.home}`;

  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const q = normalizeSearch(String(new FormData(event.currentTarget).get("q") ?? ""));
    router.push(q ? `${action}?${new URLSearchParams({ q })}` : action);
  }

  return (
    <form
      role="search"
      action={action}
      onSubmit={submit}
      className="flex h-11 min-w-0 flex-1 items-center rounded-[var(--radius-control)] border border-line-strong bg-surface pl-3 pr-1 focus-within:border-accent"
    >
      <Search className="h-4 w-4 shrink-0 text-fg-subtle" aria-hidden="true" />
      <input
        // Adresteki arama değişince (geri düğmesi, kategori) alan da değişir.
        key={current}
        type="search"
        name="q"
        defaultValue={current}
        maxLength={100}
        aria-label={t("label")}
        placeholder={t("placeholder")}
        className="h-full min-w-0 flex-1 bg-transparent px-2 text-sm text-fg placeholder:text-fg-subtle"
      />
      <button
        type="submit"
        className={buttonClasses({ size: "sm", variant: "secondary" })}
        data-track="MARKET_SEARCH"
      >
        {t("submit")}
      </button>
    </form>
  );
}

function SignedInActions({ unread }: { unread: number }) {
  const t = useTranslations("nav");
  const locale = useLocale();
  return (
    <>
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
      <UserMenu market />
      <span className="hidden sm:contents">
        <LanguageSelector />
        <ThemeToggle />
      </span>
    </>
  );
}

function SignedOutActions() {
  const t = useTranslations("nav");
  const locale = useLocale();
  const pathname = usePathname();
  const search = useSearchParams().toString();
  // Girişten sonra bulunulan sayfaya dönülür (04 §7.17 S02). `/` girişliyi panele
  // götürdüğü için oradan girişte pazar yerine dönülür.
  const here = pathname.replace(new RegExp(`^/${locale}(?=/|$)`), "");
  const path = here === "" || here === "/" ? MARKET_PATHS.home : here;
  return (
    <>
      <LanguageSelector />
      <ThemeToggle />
      <Link
        href={signInHref(locale, search ? `${path}?${search}` : path)}
        className={buttonClasses({
          variant: "secondary",
          className: "ml-1 shrink-0",
        })}
        data-testid="header-sign-in"
      >
        <span className="sm:hidden">{t("signInShort")}</span>
        <span className="hidden sm:inline">{t("signIn")}</span>
      </Link>
    </>
  );
}

function CategoryNav() {
  const t = useTranslations("marketCommon.nav");
  const locale = useLocale();
  const pathname = usePathname();
  const params = useSearchParams();
  const isAuthenticated = useAuthStore((s) => s.isAuthenticated);
  const home = `/${locale}${MARKET_PATHS.home}`;
  const onHome = pathname === home || pathname === `/${locale}` || pathname === "/";
  const active = asMarketCategory(params.get("category"));
  const searching = normalizeSearch(params.get("q")) !== null;

  // Odak çizgisi içeride: kayan satır dışarı taşanı keser.
  const base =
    "inline-flex h-11 shrink-0 items-center whitespace-nowrap border-b-2 px-3 text-sm transition-colors focus-visible:outline-offset-[-2px]";
  const item = (on: boolean) =>
    cn(
      base,
      on ? "border-accent font-medium text-fg" : "border-transparent text-fg-muted hover:text-fg",
    );
  const all = onHome && !active && !searching;

  return (
    <nav
      aria-label={t("categories")}
      className="border-t border-line"
      data-testid="market-categories"
    >
      <div className="mx-auto flex max-w-7xl overflow-x-auto px-1 [scrollbar-width:none] sm:px-3">
        <Link
          href={home}
          className={item(all)}
          aria-current={all ? "page" : undefined}
          data-track="MARKET_CATEGORY_OPEN"
        >
          {t("all")}
        </Link>
        {MARKET_CATEGORIES.map((category) => {
          const on = onHome && active === category;
          return (
            <Link
              key={category}
              href={`${home}?category=${category}`}
              className={item(on)}
              aria-current={on ? "page" : undefined}
              data-track="MARKET_CATEGORY_OPEN"
            >
              {t(category)}
            </Link>
          );
        })}
        <Link
          href={`/${locale}${isAuthenticated ? "/dashboard" : MARKET_PATHS.privateSale}`}
          className={cn(item(false), "ml-auto")}
          data-testid="market-private-sale"
          data-track="MARKET_PRIVATE_SALE_OPEN"
        >
          {t("privateSale")}
        </Link>
        <Link href={`/${locale}/support`} className={item(false)}>
          {t("help")}
        </Link>
      </div>
    </nav>
  );
}
