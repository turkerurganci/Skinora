/**
 * Steam takas bağlantısının istemci tarafı kontrolü (T172i, tur Orta 24).
 * Arka uçtaki `TradeUrlParser` ile aynı kalıp: steamcommunity.com,
 * /tradeoffer/new/, rakam `partner` (SteamID32), harf/rakam/-/_ `token`
 * (≤ 20). Sahiplik (partner = kendi SteamID32'n) arka uçta da denetlenir;
 * burada kullanıcı göndermeden görsün diye.
 */
export type TradeUrlProblem = "EMPTY" | "FORMAT" | "NOT_OWN";

const STEAM_ID64_BASE = BigInt("76561197960265728");

export function steamId32Of(steamId64: string): string | null {
  if (!/^\d{17}$/.test(steamId64)) return null;
  const id32 = BigInt(steamId64) - STEAM_ID64_BASE;
  return id32 >= BigInt(0) ? id32.toString() : null;
}

export function checkTradeUrl(raw: string, ownSteamId64?: string | null): TradeUrlProblem | null {
  const value = raw.trim();
  if (!value) return "EMPTY";
  let url: URL;
  try {
    url = new URL(value);
  } catch {
    return "FORMAT";
  }
  const host = url.hostname.toLowerCase();
  if (host !== "steamcommunity.com" && host !== "www.steamcommunity.com") return "FORMAT";
  if (url.pathname.replace(/\/+$/, "") !== "/tradeoffer/new") return "FORMAT";
  const partner = url.searchParams.get("partner") ?? "";
  const token = url.searchParams.get("token") ?? "";
  if (!/^\d{1,20}$/.test(partner) || !/^[A-Za-z0-9_-]{1,20}$/.test(token)) return "FORMAT";
  const own = ownSteamId64 ? steamId32Of(ownSteamId64) : null;
  if (own !== null && BigInt(partner).toString() !== own) return "NOT_OWN";
  return null;
}
