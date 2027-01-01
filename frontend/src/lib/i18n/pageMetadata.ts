import type { Metadata } from "next";
import { getTranslations } from "next-intl/server";
import { hasLocale } from "next-intl";
import { routing } from "@/i18n/routing";

export type PageTitleKey =
  | "dashboard"
  | "transactions"
  | "newTransaction"
  | "transaction"
  | "notifications"
  | "profile"
  | "settings"
  | "publicProfile"
  | "invite"
  | "login"
  | "terms"
  | "privacy"
  | "support"
  | "market"
  | "marketProduct"
  | "marketSeller"
  | "marketSell"
  | "marketCheckout"
  | "marketOrder"
  | "privateSale";

/**
 * T172i — sayfaya özgü sekme başlığı (tur Düşük 7). İstemci sayfaları
 * `metadata` dışa veremediği için her yol kendi `layout.tsx`'inde bunu kullanır;
 * kök düzendeki şablon "<başlık> — Skinora" yapar.
 */
export function titleMetadata(key: PageTitleKey) {
  return async function generateMetadata({
    params,
  }: {
    params: Promise<{ locale: string }>;
  }): Promise<Metadata> {
    const { locale } = await params;
    const t = await getTranslations({
      locale: hasLocale(routing.locales, locale) ? locale : routing.defaultLocale,
      namespace: "meta.titles",
    });
    return { title: t(key) };
  };
}
