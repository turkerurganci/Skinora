/**
 * T209 — grid or rows (04 §7.9). Kept in a cookie, like the theme, so that the
 * first HTML is already drawn the way the visitor left it.
 */
export const MARKET_VIEWS = ["grid", "list"] as const;
export type MarketView = (typeof MARKET_VIEWS)[number];

export const MARKET_VIEW_COOKIE = "sk_market_view";

export function parseMarketView(value: string | null | undefined): MarketView {
  return value === "list" ? "list" : "grid";
}

/**
 * The view to start with. A page reached with the back button is drawn from an
 * answer older than the last choice, so in the browser the cookie is asked first.
 */
export function startingMarketView(inAnswer: MarketView): MarketView {
  if (typeof document === "undefined") return inAnswer;
  const saved = document.cookie.match(new RegExp(`(?:^|; )${MARKET_VIEW_COOKIE}=(\\w+)`));
  return saved ? parseMarketView(saved[1]) : inAnswer;
}

export function rememberMarketView(view: MarketView): void {
  document.cookie = `${MARKET_VIEW_COOKIE}=${view}; path=/; max-age=31536000; samesite=lax`;
}
