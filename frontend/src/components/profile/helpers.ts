import { formatNumber, formatPercent as formatPercentBase } from "@/lib/utils/format";

/**
 * Mask a TRC-20 wallet address as `TXyz...abc` for display (04 §7.4).
 * Full address must remain visible behind a "Tüm Adresi Göster" toggle.
 */
export function maskWalletAddress(address: string): string {
  if (address.length < 12) return address;
  return `${address.slice(0, 6)}...${address.slice(-4)}`;
}

/**
 * Reputation score / cancel rate / success rate may be null when the user
 * has no completed transactions (06 §3.1). Backend returns null in that
 * case; UI renders an em-dash placeholder. When present, decimal separator
 * follows the active locale (04 §10.3).
 *
 * Backend oranları 0–1 kesir olarak döner (06 §3.1, decimal(5,4)); yüzdeye
 * burada çevrilir (T172i Orta 8: profil 0,42 yerine %0,4 gösteriyordu).
 */
export function formatPercent(value: number | null, locale?: string): string {
  if (value === null) return "—";
  return formatPercentBase(value * 100, locale, 1);
}

export type AccountAgeUnit = "day" | "month" | "year";

// Anahtarlar arka ucun ürettiği metindir (dış veri), tanımlayıcı değil.
const AGE_UNITS = new Map<string, AccountAgeUnit>([
  ["gün", "day"],
  ["ay", "month"],
  ["yıl", "year"],
]);

/**
 * Backend hesap yaşını Türkçe sabit kalıpta yollar (`AccountAgeFormatter`:
 * "3 gün", "6 ay", "2 yıl"). T172i Düşük 10: EN profilde "Account age: 2 ay"
 * görünüyordu. Kalıp çözülürse sayı + birim döner (metin i18n'den kurulur);
 * çözülmezse null — çağıran ham metni gösterir.
 */
export function parseAccountAge(raw: string): { count: number; unit: AccountAgeUnit } | null {
  const match = /^(\d+)\s+(gün|ay|yıl)$/.exec(raw.trim());
  if (!match) return null;
  const unit = AGE_UNITS.get(match[2]);
  return unit ? { count: Number(match[1]), unit } : null;
}

export function formatScore(value: number | null, locale?: string): string {
  if (value === null) return "—";
  return formatNumber(value, locale, {
    minimumFractionDigits: 2,
    maximumFractionDigits: 2,
  });
}
