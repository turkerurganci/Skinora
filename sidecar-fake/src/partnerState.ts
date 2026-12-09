import crypto from 'crypto';

/**
 * T172g — the drivable state of the platform account's partner-inventory
 * reads (contract §1/§2/§4), shared by the e2e (`/__e2e/steam/*`) and the trial
 * (control commands) surfaces. Pure state; `inventoryStore` resets, exports and
 * imports it together with the inventories.
 *
 * Trade tokens are never stored: an invalidated link is kept as the sha256 of
 * its token, so the state file, the journal and the logs carry no token
 * (contract §1 — "belirteç hiçbir log satırına girmez").
 */

/** Per steamId: hashes of the tokens whose link the buyer has replaced (→ 422). */
const invalidTokenHashes = new Map<string, Set<string>>();
/** steamIds whose partner read fails as a Steam outage (→ 503 STEAM_UNAVAILABLE). */
const partnerUnavailable = new Set<string>();
/** Every partner read answers 503 RATE_LIMITED until this instant (ms). */
let rateLimitedUntil: number | null = null;
/** The platform account's session is down (→ 503 + /health degraded). */
let platformSessionDown = false;

export const TRADE_TOKEN_REGEX = /^[A-Za-z0-9_-]{1,20}$/;

export class PartnerStateError extends Error {}

export function tokenHash(token: string): string {
  return crypto.createHash('sha256').update(`trade-token:${token}`).digest('hex');
}

/** What a journal / log line may show of a token: a short hash, never the value. */
export function redactToken(token: string): string {
  return `sha256:${tokenHash(token).slice(0, 12)}`;
}

function requireSteamId(steamId: string): void {
  if (!steamId) throw new PartnerStateError('steamId is required');
}

function requireToken(token: unknown): string {
  if (typeof token !== 'string' || !TRADE_TOKEN_REGEX.test(token)) {
    throw new PartnerStateError('token must match ^[A-Za-z0-9_-]{1,20}$');
  }
  return token;
}

/** The buyer replaced their trade link: reads with THIS token answer 422. */
export function markLinkInvalid(steamId: string, token: unknown): void {
  requireSteamId(steamId);
  const value = requireToken(token);
  const set = invalidTokenHashes.get(steamId) ?? new Set<string>();
  set.add(tokenHash(value));
  invalidTokenHashes.set(steamId, set);
}

/** Undo {@link markLinkInvalid} for one token, or for every token when omitted. */
export function markLinkValid(steamId: string, token?: unknown): void {
  requireSteamId(steamId);
  if (token === undefined || token === null || token === '') {
    invalidTokenHashes.delete(steamId);
    return;
  }
  const set = invalidTokenHashes.get(steamId);
  if (!set) return;
  set.delete(tokenHash(requireToken(token)));
  if (set.size === 0) invalidTokenHashes.delete(steamId);
}

export function isLinkInvalid(steamId: string, token: string): boolean {
  return invalidTokenHashes.get(steamId)?.has(tokenHash(token)) ?? false;
}

export function invalidLinkCount(steamId: string): number {
  return invalidTokenHashes.get(steamId)?.size ?? 0;
}

export function setPartnerUnavailable(steamId: string, unavailable: boolean): void {
  requireSteamId(steamId);
  if (unavailable) partnerUnavailable.add(steamId);
  else partnerUnavailable.delete(steamId);
}

export function isPartnerUnavailable(steamId: string): boolean {
  return partnerUnavailable.has(steamId);
}

/** Every partner read answers RATE_LIMITED for `seconds` from `now`; 0 clears. */
export function setRateLimit(seconds: unknown, now: Date = new Date()): string | null {
  if (typeof seconds !== 'number' || !Number.isFinite(seconds) || seconds < 0) {
    throw new PartnerStateError('seconds must be a non-negative number');
  }
  rateLimitedUntil = seconds === 0 ? null : now.getTime() + seconds * 1000;
  return rateLimitedUntil === null ? null : new Date(rateLimitedUntil).toISOString();
}

export function isRateLimited(now: Date = new Date()): boolean {
  return rateLimitedUntil !== null && now.getTime() < rateLimitedUntil;
}

export function setPlatformSessionDown(down: boolean): void {
  platformSessionDown = down;
}

export function isPlatformSessionDown(): boolean {
  return platformSessionDown;
}

/** The `/health` check of the platform session: `healthy` or `degraded`, NEVER `unhealthy` (§4). */
export function platformSessionCheck(): {
  name: string;
  status: 'healthy' | 'degraded';
  message: string;
} {
  return platformSessionDown
    ? {
        name: 'steam-platform-session',
        status: 'degraded',
        message: 'platform account session is down (simulated)',
      }
    : { name: 'steam-platform-session', status: 'healthy', message: 'session up (simulated)' };
}

export interface PartnerStateSnapshot {
  invalidTradeTokens: Record<string, string[]>;
  partnerUnavailable: string[];
  rateLimitedUntil: string | null;
  platformSessionDown: boolean;
}

export function resetPartnerState(): void {
  invalidTokenHashes.clear();
  partnerUnavailable.clear();
  rateLimitedUntil = null;
  platformSessionDown = false;
}

export function exportPartnerState(): PartnerStateSnapshot {
  const invalidTradeTokens: Record<string, string[]> = {};
  for (const [id, set] of invalidTokenHashes) invalidTradeTokens[id] = [...set].sort();
  return {
    invalidTradeTokens,
    partnerUnavailable: [...partnerUnavailable].sort(),
    rateLimitedUntil: rateLimitedUntil === null ? null : new Date(rateLimitedUntil).toISOString(),
    platformSessionDown,
  };
}

/** Validate a snapshot; returns an apply function so the caller can commit atomically. */
export function prepareImportPartnerState(raw: Partial<Record<string, unknown>>): () => void {
  const tokens = new Map<string, Set<string>>();
  const rawTokens = raw.invalidTradeTokens;
  if (rawTokens !== undefined) {
    if (rawTokens === null || typeof rawTokens !== 'object' || Array.isArray(rawTokens)) {
      throw new PartnerStateError('state.invalidTradeTokens must be an object');
    }
    for (const [id, list] of Object.entries(rawTokens as Record<string, unknown>)) {
      if (
        !Array.isArray(list) ||
        list.some((h) => typeof h !== 'string' || !/^[0-9a-f]{64}$/.test(h))
      ) {
        throw new PartnerStateError(
          `state.invalidTradeTokens.${id} must be a list of sha256 hashes`,
        );
      }
      if (list.length > 0) tokens.set(id, new Set(list as string[]));
    }
  }
  const unavailable = raw.partnerUnavailable;
  if (
    unavailable !== undefined &&
    (!Array.isArray(unavailable) || unavailable.some((v) => typeof v !== 'string'))
  ) {
    throw new PartnerStateError('state.partnerUnavailable must be an array of steamIds');
  }
  let until: number | null = null;
  if (raw.rateLimitedUntil !== undefined && raw.rateLimitedUntil !== null) {
    until = typeof raw.rateLimitedUntil === 'string' ? Date.parse(raw.rateLimitedUntil) : NaN;
    if (!Number.isFinite(until)) {
      throw new PartnerStateError('state.rateLimitedUntil must be an ISO time or null');
    }
  }
  const down = raw.platformSessionDown;
  if (down !== undefined && typeof down !== 'boolean') {
    throw new PartnerStateError('state.platformSessionDown must be a boolean');
  }
  return () => {
    resetPartnerState();
    for (const [id, set] of tokens) invalidTokenHashes.set(id, set);
    for (const id of (unavailable as string[] | undefined) ?? []) partnerUnavailable.add(id);
    rateLimitedUntil = until;
    platformSessionDown = down ?? false;
  };
}
