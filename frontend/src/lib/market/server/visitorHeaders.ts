import { isIP } from "node:net";

/**
 * T208 (2a, ⚠ GÜVENLİK) — who is asking, for the reads this server makes on a
 * visitor's behalf. Without it every visitor would share one rate-limit
 * counter and the country block would never see a country.
 *
 * The chain: Cloudflare → nginx → this server → backend. nginx (`location /`)
 * OVERWRITES both headers below with what it established itself:
 *   - `X-Real-IP`: the visitor's address after the realip step;
 *   - `X-Country-Code`: Cloudflare's country, empty for any other peer.
 * Everything else a browser can send is ignored on purpose, `X-Forwarded-For`
 * included: nginx appends to that one, so its first entries are the visitor's
 * own words. The backend reads the single address written here as the last hop
 * (`ForwardLimit = 1`) because this container is on its trusted network.
 *
 * `trusted` is `TRUST_PROXY_HEADERS=true`, set only by the compose files, where
 * nginx is the one public way in. Anywhere else nothing is forwarded: missing
 * information, never misplaced trust.
 */
export function visitorHeaders(
  incoming: Pick<Headers, "get">,
  trusted: boolean,
): Record<string, string> {
  if (!trusted) return {};
  const result: Record<string, string> = {};
  const address = incoming.get("x-real-ip")?.trim() ?? "";
  if (isIP(address)) result["X-Forwarded-For"] = address;
  const country = incoming.get("x-country-code")?.trim() ?? "";
  // Letters and digits: Cloudflare writes T1 for Tor.
  if (/^[A-Za-z][A-Za-z0-9]$/.test(country)) result["X-Country-Code"] = country.toUpperCase();
  return result;
}
