import type { Metadata, Viewport } from "next";
import { cookies } from "next/headers";
import { NextIntlClientProvider, hasLocale } from "next-intl";
import { getTranslations } from "next-intl/server";
import { notFound } from "next/navigation";
import { routing } from "@/i18n/routing";
import { Providers } from "@/lib/providers";
import { VisitTracker } from "@/components/telemetry/VisitTracker";
import { THEME_COOKIE, defaultTheme, parseTheme, type Theme } from "@/lib/theme/theme";
import { SiteStateProvider } from "@/lib/site/SiteState";
import { isMarketplaceOpen } from "@/lib/market/server/marketServer";
import "../globals.css";

export async function generateMetadata({
  params,
}: {
  params: Promise<{ locale: string }>;
}): Promise<Metadata> {
  const { locale } = await params;
  const t = await getTranslations({
    locale: hasLocale(routing.locales, locale) ? locale : routing.defaultLocale,
    namespace: "meta",
  });
  return {
    // T172i — sayfaya özgü sekme başlıkları (tur Düşük 7): "<Sayfa> — Skinora".
    title: { default: t("defaultTitle"), template: "%s — Skinora" },
    description: t("description"),
  };
}

/** T172i — tema ilk HTML'de: satır içi betik yok, yanıp sönme yok. */
async function readTheme(): Promise<Theme> {
  const saved = (await cookies()).get(THEME_COOKIE)?.value;
  return parseTheme(saved, defaultTheme(await isMarketplaceOpen()));
}

export async function generateViewport(): Promise<Viewport> {
  // Pazar yeri kapalıyken bugünkü gibi hep koyu.
  const light = (await isMarketplaceOpen()) && (await readTheme()) === "light";
  return { themeColor: [{ color: light ? "#f4f6f9" : "#0b0e14" }] };
}

export default async function RootLayout({
  children,
  params,
}: {
  children: React.ReactNode;
  params: Promise<{ locale: string }>;
}) {
  const { locale } = await params;

  if (!hasLocale(routing.locales, locale)) {
    notFound();
  }

  const theme = await readTheme();
  const marketplaceOpen = await isMarketplaceOpen();
  const messages = (await import(`@/i18n/messages/${locale}.json`)).default;

  return (
    <html lang={locale} data-theme={theme} suppressHydrationWarning>
      <body className="min-h-screen bg-bg text-fg">
        <NextIntlClientProvider locale={locale} messages={messages}>
          <VisitTracker />
          <SiteStateProvider marketplaceOpen={marketplaceOpen} initialTheme={theme}>
            <Providers>{children}</Providers>
          </SiteStateProvider>
        </NextIntlClientProvider>
      </body>
    </html>
  );
}
