/**
 * Reads the access token's claims in the browser. Nothing is verified here: the
 * answers only decide what to ask the server, which checks the signature.
 */
function claimsOf(token: string | null): Record<string, unknown> | null {
  if (!token) return null;
  try {
    const payload = token.split(".")[1].replace(/-/g, "+").replace(/_/g, "/");
    const claims: unknown = JSON.parse(atob(payload));
    return claims && typeof claims === "object" ? (claims as Record<string, unknown>) : null;
  } catch {
    return null;
  }
}

/** Account id inside the token. */
export function userIdOf(token: string | null): string | null {
  const sub = claimsOf(token)?.sub;
  return typeof sub === "string" ? sub : null;
}

/** False for a token that cannot be read: nothing is known about it. */
export function isExpired(token: string | null, now: number): boolean {
  const exp = claimsOf(token)?.exp;
  return typeof exp === "number" && exp * 1000 <= now;
}
