import { notFound } from "next/navigation";

/**
 * T172i — bilinmeyen her yol `[locale]` düzeni içinde 404'e düşer; böylece
 * 404 marka düzeninde ve kullanıcının dilinde açılır (tur Orta 3).
 */
export default function CatchAllPage() {
  notFound();
}
