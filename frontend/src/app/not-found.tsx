import Link from "next/link";
import "./globals.css";

/**
 * Yerel ayar dışı yollar (ör. `/foo.txt` — ara katman eşleşmez) için son çare
 * 404. Kök düzen olmadığından kendi <html>'ini verir; marka renkleri ve yazı
 * tipiyle açılır (tur Orta 3: eskiden stilsiz Times metniydi). Dil bilinmediği
 * için iki dilli kısa metin.
 */
export default function RootNotFound() {
  return (
    <html lang="en" data-theme="dark">
      <body className="flex min-h-screen items-center justify-center bg-bg px-4 text-fg">
        <main className="text-center">
          <p className="num text-sm font-semibold tracking-[0.2em] text-accent-text">404</p>
          <h1 className="mt-2 text-3xl font-semibold tracking-[-0.02em]">Page not found</h1>
          <p className="mt-2 text-fg-muted">Sayfa bulunamadı</p>
          <Link
            href="/"
            className="mt-8 inline-flex h-11 items-center rounded-[10px] bg-accent px-5 text-sm font-medium text-accent-fg hover:bg-accent-hover"
          >
            Skinora
          </Link>
        </main>
      </body>
    </html>
  );
}
