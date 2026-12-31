/**
 * T208 — closed lists of the marketplace screens and their addresses
 * (04 §2, §7.8; 06 §3.31).
 */

export const MARKET_CATEGORIES = [
  "RIFLE",
  "SNIPER_RIFLE",
  "PISTOL",
  "SMG",
  "HEAVY",
  "KNIFE",
  "GLOVES",
] as const;
export type MarketCategory = (typeof MARKET_CATEGORIES)[number];

/**
 * T209 — the weapons offered under each category (04 §7.9), in Steam's English,
 * which is also the filter's value. The backend's list is open: a weapon that is
 * missing here is still found by search and by a link that names it. Gloves have
 * no weapon name.
 */
export const CATEGORY_WEAPONS: Readonly<Record<MarketCategory, readonly string[]>> = {
  RIFLE: ["AK-47", "AUG", "FAMAS", "Galil AR", "M4A1-S", "M4A4", "SG 553"],
  SNIPER_RIFLE: ["AWP", "G3SG1", "SCAR-20", "SSG 08"],
  PISTOL: [
    "CZ75-Auto",
    "Desert Eagle",
    "Dual Berettas",
    "Five-SeveN",
    "Glock-18",
    "P2000",
    "P250",
    "R8 Revolver",
    "Tec-9",
    "USP-S",
  ],
  SMG: ["MAC-10", "MP5-SD", "MP7", "MP9", "P90", "PP-Bizon", "UMP-45"],
  HEAVY: ["M249", "MAG-7", "Negev", "Nova", "Sawed-Off", "XM1014"],
  KNIFE: [
    "Bayonet",
    "Bowie Knife",
    "Butterfly Knife",
    "Classic Knife",
    "Falchion Knife",
    "Flip Knife",
    "Gut Knife",
    "Huntsman Knife",
    "Karambit",
    "Kukri Knife",
    "M9 Bayonet",
    "Navaja Knife",
    "Nomad Knife",
    "Paracord Knife",
    "Shadow Daggers",
    "Skeleton Knife",
    "Stiletto Knife",
    "Survival Knife",
    "Talon Knife",
    "Ursus Knife",
  ],
  GLOVES: [],
};

export const ITEM_EXTERIORS = [
  "FACTORY_NEW",
  "MINIMAL_WEAR",
  "FIELD_TESTED",
  "WELL_WORN",
  "BATTLE_SCARRED",
] as const;
export type ItemExterior = (typeof ITEM_EXTERIORS)[number];

/** Steam's own bounds of the wear classes; same for every item. */
export const WEAR_RANGE: Readonly<Record<ItemExterior, readonly [number, number]>> = {
  FACTORY_NEW: [0, 0.07],
  MINIMAL_WEAR: [0.07, 0.15],
  FIELD_TESTED: [0.15, 0.38],
  WELL_WORN: [0.38, 0.45],
  BATTLE_SCARRED: [0.45, 1],
};

export function asMarketCategory(value: string | null | undefined): MarketCategory | null {
  return MARKET_CATEGORIES.find((c) => c === value) ?? null;
}

export function asItemExterior(value: string | null | undefined): ItemExterior | null {
  return ITEM_EXTERIORS.find((e) => e === value) ?? null;
}

/** MK2 accepts 2–100 characters; anything else is not a search. */
export function normalizeSearch(value: string | null | undefined): string | null {
  const text = value?.trim() ?? "";
  return text.length >= 2 && text.length <= 100 ? text : null;
}

/** Marketplace pages, without the locale prefix. */
export const MARKET_PATHS = {
  home: "/market",
  sell: "/market/sell",
  orders: "/market/orders",
  selling: "/market/selling",
  privateSale: "/private-sale",
  product: (itemSlug: string) => `/market/items/${encodeURIComponent(itemSlug)}`,
  seller: (sellerId: string) => `/market/sellers/${encodeURIComponent(sellerId)}`,
  checkout: (listingId: string) => `/market/checkout/${encodeURIComponent(listingId)}`,
  order: (orderId: string) => `/market/orders/${encodeURIComponent(orderId)}`,
} as const;

/** Sign-in address that brings the visitor back to `path` (a locale-free path). */
export function signInHref(locale: string, path: string): string {
  return `/${locale}/auth/login?returnUrl=${encodeURIComponent(`/${locale}${path}`)}`;
}
