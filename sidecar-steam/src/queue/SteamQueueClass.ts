/**
 * T185 — the classes of a Steam read (08 §11.2), highest priority first.
 * A request that names no class is `P2P`: every caller that existed before the
 * marketplace keeps its place at the front without being changed.
 */
export const STEAM_QUEUE_CLASSES = [
  'P2P',
  'MARKET_VERIFY',
  'MARKET_APPROVE',
  'MARKET_BUY',
  'MARKET_PUBLISH',
  'MARKET_BACKGROUND',
] as const;

export type SteamQueueClass = (typeof STEAM_QUEUE_CLASSES)[number];
export type MarketQueueClass = Exclude<SteamQueueClass, 'P2P'>;

export function isSteamQueueClass(value: unknown): value is SteamQueueClass {
  return (STEAM_QUEUE_CLASSES as readonly unknown[]).includes(value);
}

export function isMarketQueueClass(value: unknown): value is MarketQueueClass {
  return isSteamQueueClass(value) && value !== 'P2P';
}

/** Position in the priority order; the lower one goes first. */
export function queueClassRank(queueClass: SteamQueueClass): number {
  return STEAM_QUEUE_CLASSES.indexOf(queueClass);
}
