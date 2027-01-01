/**
 * T172s — the ONE allow-list of page templates the visit counter may report.
 *
 * A route key is the App Router path without the locale and without route
 * groups. Invite tokens and Steam ids never leave the browser: `toRouteKey`
 * turns the pathname into one of these templates. Only a transaction id is
 * reported next to it (`transactionIdOf`).
 *
 * `/admin` and `/dev` are not measured. `routeKeys.test.ts` walks
 * `src/app/[locale]` and fails when a page is missing here; the backend holds
 * the same list and compares it with this file.
 */
export const PAGE_VIEW_ROUTE_KEYS = [
  "/",
  "/[...rest]",
  "/auth/age-gate",
  "/auth/callback",
  "/auth/geo-block",
  "/auth/login",
  "/auth/mobile-authenticator",
  "/auth/sanctions",
  "/auth/suspended",
  "/dashboard",
  "/invite/[token]",
  "/market",
  "/market/items/[itemSlug]",
  "/market/sellers/[sellerId]",
  "/market/checkout/[listingId]",
  "/market/orders/[orderId]",
  "/market/sell",
  "/notifications",
  "/privacy",
  "/private-sale",
  "/profile",
  "/settings",
  "/support",
  "/terms",
  "/transactions",
  "/transactions/[id]",
  "/transactions/new",
  "/users/[steamId]",
] as const;

export type PageViewRouteKey = (typeof PAGE_VIEW_ROUTE_KEYS)[number];

const GUID = /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i;

/** Transaction id of `/transactions/{id}`, or `null` on every other page. */
export function transactionIdOf(path: string): string | null {
  const [root, id, ...rest] = path.split("/").filter(Boolean);
  return root === "transactions" && rest.length === 0 && GUID.test(id ?? "") ? id : null;
}

/** Anything that matches no page is the localized 404. */
const NOT_FOUND_KEY: PageViewRouteKey = "/[...rest]";

const EXCLUDED_ROOTS: ReadonlySet<string> = new Set(["admin", "dev"]);

const isParam = (segment: string) => segment.startsWith("[");

/** Drops the leading `/{locale}`: `/tr/dashboard` → `/dashboard`, `/tr` → `/`. */
export function stripLocale(pathname: string, locales: readonly string[]): string {
  const segments = pathname.split("/").filter(Boolean);
  if (segments[0] !== undefined && locales.includes(segments[0])) segments.shift();
  return `/${segments.join("/")}`;
}

/** `/admin` and everything below it, for a locale-free path. */
export function isAdminPath(path: string): boolean {
  return path.split("/").filter(Boolean)[0] === "admin";
}

/**
 * Template of a locale-free path, or `null` when the page is not measured
 * (admin, dev). Static segments win over parameters, as in the router:
 * `/transactions/new` is not `/transactions/[id]`.
 */
export function toRouteKey(path: string): PageViewRouteKey | null {
  const segments = path.split("/").filter(Boolean);
  if (segments[0] !== undefined && EXCLUDED_ROOTS.has(segments[0])) return null;

  let best: PageViewRouteKey | null = null;
  let bestParams = Infinity;
  for (const key of PAGE_VIEW_ROUTE_KEYS) {
    if (key === NOT_FOUND_KEY) continue;
    const template = key.split("/").filter(Boolean);
    if (template.length !== segments.length) continue;
    if (!template.every((part, i) => isParam(part) || part === segments[i])) continue;
    const params = template.filter(isParam).length;
    if (params < bestParams) {
      best = key;
      bestParams = params;
    }
  }
  return best ?? NOT_FOUND_KEY;
}
