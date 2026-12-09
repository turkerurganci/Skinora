/**
 * T172h — the `Referer` Steam requires on `tradeoffer/new/partnerinventory`.
 *
 * <para>
 * Measured 2026-12-09 (`t172g_service_first_read_2026-12-09.md`, the service's
 * own cookie selection and HTTP client, platform account C): the same request
 * WITHOUT a Referer → HTTP 401 `{"success":false,"error":"missing required
 * parameter"}`; WITH `Referer: https://steamcommunity.com/tradeoffer/new/?partner=<32-bit account id>&token=<trade token>`
 * → HTTP 200 and the Tec-9's certificate. The browser sends exactly this
 * Referer because the endpoint is called from the trade offer page. The page
 * itself is never loaded (it is not on the allowlist); only its address is
 * named as the Referer.
 * </para>
 *
 * <para><b>Never logged:</b> the Referer carries the trade token.</para>
 */

/** SteamID64 of an individual account = this base + the 32-bit account id. */
export const STEAM_ID64_INDIVIDUAL_BASE = 76561197960265728n;
const MAX_ACCOUNT_ID = 0xffffffffn;

/** The trade offer page the browser reads partnerinventory from. */
export const TRADE_OFFER_PAGE_URL = 'https://steamcommunity.com/tradeoffer/new/';

/** Same rule as the route and the backend's TradeUrlParser. */
const TRADE_TOKEN = /^[A-Za-z0-9_-]{1,20}$/;
const STEAM_ID64 = /^[0-9]{17}$/;

/**
 * The 32-bit account id (`partner=` of a trade URL) of an individual
 * SteamID64, or null when the id is not an individual account's
 * (id ≤ base or id > base + 2^32 − 1).
 */
export function steamId64ToAccountId(steamId64: string): string | null {
  if (!STEAM_ID64.test(steamId64)) return null;
  const accountId = BigInt(steamId64) - STEAM_ID64_INDIVIDUAL_BASE;
  if (accountId <= 0n || accountId > MAX_ACCOUNT_ID) return null;
  return accountId.toString();
}

/**
 * `https://steamcommunity.com/tradeoffer/new/?partner=<32-bit>&token=<token>`
 * for the partner and token of a partnerinventory request, or null when either
 * is missing or malformed (the request must then not be sent: without the
 * Referer Steam answers 401, which the reader counts as a lost session).
 */
export function tradeOfferPageReferer(
  partnerSteamId64: string | null,
  token: string | null,
): string | null {
  if (partnerSteamId64 === null || token === null || !TRADE_TOKEN.test(token)) return null;
  const accountId = steamId64ToAccountId(partnerSteamId64);
  if (accountId === null) return null;
  const referer = new URL(TRADE_OFFER_PAGE_URL);
  referer.searchParams.set('partner', accountId);
  referer.searchParams.set('token', token);
  return referer.toString();
}
