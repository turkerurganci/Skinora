import client from 'prom-client';
import type { Request, Response } from 'express';

// Collect default metrics (CPU, memory, event loop, GC)
client.collectDefaultMetrics({ prefix: 'skinora_steam_' });

// Custom metrics — 05 §9.2
export const httpRequestDuration = new client.Histogram({
  name: 'skinora_steam_http_request_duration_seconds',
  help: 'Duration of HTTP requests in seconds',
  labelNames: ['method', 'route', 'status_code'] as const,
  buckets: [0.01, 0.05, 0.1, 0.5, 1, 2, 5],
});

export const httpRequestsTotal = new client.Counter({
  name: 'skinora_steam_http_requests_total',
  help: 'Total number of HTTP requests',
  labelNames: ['method', 'route', 'status_code'] as const,
});

export const steamApiRequestDuration = new client.Histogram({
  name: 'skinora_steam_api_request_duration_seconds',
  help: 'Duration of Steam API requests',
  labelNames: ['endpoint', 'status'] as const,
  buckets: [0.1, 0.5, 1, 2, 5, 10],
});

export const steamApiErrorsTotal = new client.Counter({
  name: 'skinora_steam_api_errors_total',
  help: 'Total Steam API errors',
  labelNames: ['endpoint', 'error_type'] as const,
});

/**
 * Inventory cache lookups by outcome (T120 — 08 §2.3).
 *
 * `bypass` is a deliberate cache skip requested via `?refresh=true`, NOT a
 * miss. The two must stay distinguishable: a rising `bypass` share is the
 * delivery-verification read load, and it is what consumes the Community
 * queue budget (08 §2.6) — conflating it with `miss` would hide the cause of
 * queue saturation behind an apparent cache-tuning problem.
 */
export const inventoryCacheTotal = new client.Counter({
  name: 'skinora_steam_inventory_cache_total',
  help: 'Steam inventory cache lookups by outcome (hit / miss / bypass)',
  labelNames: ['result'] as const,
});

/**
 * Limited-account kontrollerinin sonuç dağılımı (08 §2.2a).
 *
 * BU SAYAÇ OLMADAN "herkes bloke oldu" ile "kimse sormuyor" göstergede birebir
 * aynı görünür — bu depoda aynı kusur ailesi iki kez yaşandı
 * (`SidecarHealthChecksArePlacebo`, `GrafanaAlertRulesNeverEvaluated`).
 * `unreadable`, fail-closed'ın ateşlendiği tek etikettir: yükselmesi Steam
 * tarafında bir arıza demektir ve her yükselişi bir kullanıcının kapıda
 * durdurulması anlamına gelir.
 */
export const limitedAccountChecksTotal = new client.Counter({
  name: 'skinora_steam_limited_account_checks_total',
  help: 'Steam limited-account checks by outcome (limited / clean / cache_hit / unreadable)',
  labelNames: ['result'] as const,
});

/**
 * Pending task depth per rate-limited Steam queue (T120 — 08 §2.6).
 *
 * The Web API and Community endpoints run in separate queues; a persistently
 * non-zero `community` depth is the practical ceiling on concurrent delivery
 * verifications (each verification costs two reads — seller + buyer), which
 * 10 §4 records as an MVP capacity limit.
 */
export const rateLimitedQueueDepth = new client.Gauge({
  name: 'skinora_steam_queue_depth',
  help: 'Pending tasks in each rate-limited Steam request queue (class: T185, not on webapi)',
  labelNames: ['queue', 'class'] as const,
});

/**
 * T185 — finished anonymous Community requests (08 §11.2). P2P is counted per
 * queued job (a read with its pages and retries), marketplace classes per
 * request; `dropped` never reached Steam.
 */
export const steamQueueRequestsTotal = new client.Counter({
  name: 'skinora_steam_queue_requests_total',
  help: 'Community queue requests by class and result (ok / no_access / rate_limited / timeout / dropped / error)',
  labelNames: ['class', 'result'] as const,
});

/** T185 — reservations refused because the marketplace had no place left. */
export const steamMarketQueueBusyTotal = new client.Counter({
  name: 'skinora_steam_market_queue_busy_total',
  help: 'Reservations answered MARKET_QUEUE_BUSY by class',
  labelNames: ['class'] as const,
});

/**
 * T185 — pages per marketplace inventory read (1,000 items each). Answers how
 * often an inventory is larger than one page (08 §11.10 Ö1).
 */
export const steamMarketInventoryPages = new client.Histogram({
  name: 'skinora_steam_market_inventory_pages',
  help: 'Pages requested per marketplace inventory read',
  buckets: [1, 2, 3, 5, 10],
});

/** T185 — marketplace reads given up because the inventory has more than 10 pages. */
export const steamMarketInventoryTooLargeTotal = new client.Counter({
  name: 'skinora_steam_market_inventory_too_large_total',
  help: 'Marketplace inventory reads given up at the page limit',
});

let communityRequestsSource: () => number = () => 0;

export function observeCommunityRequestsInLastMinute(source: () => number): void {
  communityRequestsSource = source;
}

/** T185 — requests of all classes started in the last 60 seconds. */
export const steamCommunityRequestsLastMinute = new client.Gauge({
  name: 'skinora_steam_community_requests_last_minute',
  help: 'Community queue requests started in the last 60 seconds, all classes',
  collect() {
    this.set(communityRequestsSource());
  },
});

/**
 * T172g — partner-inventory reads by outcome (08 §2.4 / §2.7). `rate_limited`
 * is split from `unreadable` so a 429 storm (the platform queue's budget) is
 * not mistaken for a Steam outage or a lost session. `class` (T185, 05 §12.12)
 * is `P2P` or `MARKET_VERIFY`: the route takes no other class.
 */
export const partnerInventoryReadsTotal = new client.Counter({
  name: 'skinora_steam_partner_inventory_reads_total',
  help: 'Partner inventory reads by class and outcome (read / invalid_link / unreadable / rate_limited)',
  labelNames: ['class', 'result'] as const,
});

/** T172g — 1 while the platform account has a live web session, else 0 (also when not configured). */
export const platformSessionUp = new client.Gauge({
  name: 'skinora_steam_platform_session_up',
  help: 'Platform Steam account web session up (1) or not (0)',
});

/** Read on every scrape; wired in index.ts so the session stays free of prom-client. */
let platformCooldownSource: () => number = () => 0;
let platformTokenExpirySource: () => number | null = () => null;

export function observePlatformCooldown(source: () => number): void {
  platformCooldownSource = source;
}

export function observePlatformTokenExpiry(source: () => number | null): void {
  platformTokenExpirySource = source;
}

/** T172g — seconds left in the platform account's 429 cool-down (0 = none). */
export const platformCooldownSeconds = new client.Gauge({
  name: 'skinora_steam_platform_cooldown_seconds',
  help: "Seconds left in the platform account's Steam 429 cool-down",
  collect() {
    this.set(platformCooldownSource());
  },
});

/**
 * T172g — seconds until the platform refresh token expires (negative once
 * expired). No sample while no token is installed: the session-down alarm
 * covers that, and an absent series is not "about to expire".
 */
export const platformRefreshTokenExpiresInSeconds = new client.Gauge({
  name: 'skinora_steam_platform_refresh_token_expires_in_seconds',
  help: 'Seconds until the platform Steam refresh token expires',
  collect() {
    const value = platformTokenExpirySource();
    // remove(), not reset(): an unlabelled gauge's reset() publishes 0, which
    // the token-expiring alarm would read as "expires now".
    if (value === null) this.remove();
    else this.set(value);
  },
});

/**
 * T187 — reads given to the marketplace's own Steam account. Everything but
 * `read` was then tried anonymously. The labels never name the account.
 */
export const marketAccountReadsTotal = new client.Counter({
  name: 'skinora_steam_market_account_reads_total',
  help: 'Marketplace account inventory reads by class and result (read / rate_limited / session_down / server_error / no_access / empty / incomplete / too_large / busy / abandoned / error)',
  labelNames: ['class', 'result'] as const,
});

/** T187 — these three gauges exist only while a marketplace account is installed. */
export interface MarketAccountGaugeSources {
  sessionUp: () => boolean;
  cooldownSeconds: () => number;
  tokenExpiresInSeconds: () => number | null;
}

export function observeMarketAccount(sources: MarketAccountGaugeSources): void {
  new client.Gauge({
    name: 'skinora_steam_market_account_session_up',
    help: 'Marketplace Steam account web session up (1) or not (0)',
    collect() {
      this.set(sources.sessionUp() ? 1 : 0);
    },
  });
  new client.Gauge({
    name: 'skinora_steam_market_account_cooldown_seconds',
    help: "Seconds left in the marketplace account's cool-down",
    collect() {
      this.set(sources.cooldownSeconds());
    },
  });
  new client.Gauge({
    name: 'skinora_steam_market_account_token_expires_in_seconds',
    help: 'Seconds until the marketplace Steam refresh token expires',
    collect() {
      this.set(sources.tokenExpiresInSeconds() ?? 0);
    },
  });
}

export function metricsHandler(_req: Request, res: Response): void {
  client.register
    .metrics()
    .then((metrics) => {
      res.set('Content-Type', client.register.contentType);
      res.end(metrics);
    })
    .catch((err) => {
      res.status(500).end(String(err));
    });
}
