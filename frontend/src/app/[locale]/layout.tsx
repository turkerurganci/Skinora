import type { Metadata, Viewport } from "next";
import { cookies } from "next/headers";
import { NextIntlClientProvider, hasLocale } from "next-intl";
import { getTranslations } from "next-intl/server";
import { notFound } from "next/navigation";
import { routing } from "@/i18n/routing";
import { Providers } from "@/lib/providers";
import { VisitTracker } from "@/components/telemetry/VisitTracker";
import { THEME_COOKIE, parseTheme } from "@/lib/theme/theme";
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

export const viewport: Viewport = {
  themeColor: [{ color: "#0b0e14" }],
};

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

  // T172i — tema ilk HTML'de: çerez yoksa koyu. Satır içi betik yok, yanıp sönme yok.
  const theme = parseTheme((await cookies()).get(THEME_COOKIE)?.value);
  const messages = (await import(`@/i18n/messages/${locale}.json`)).default;

  return (
    <html lang={locale} data-theme={theme} suppressHydrationWarning>
      <body className="min-h-screen bg-bg text-fg">
        <NextIntlClientProvider locale={locale} messages={messages}>
          <VisitTracker />
          <Providers>{children}</Providers>
        </NextIntlClientProvider>
      </body>
    </html>
  );
}
