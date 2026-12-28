import express from 'express';
import Redis from 'ioredis';
import { config } from './config/index.js';
import { InternalKeyError } from './config/internalKey.js';
import { SharedSecretError, loadInternalKey } from './config/sharedSecrets.js';
import { CredentialError, loadProviderCredentials } from './config/providerCredentials.js';
import {
  PlatformCredentialInvalidError,
  loadPlatformRefreshToken,
  type PlatformRefreshToken,
} from './config/platformCredentials.js';
import {
  loadMarketAccountCredential,
  type ConfiguredMarketAccount,
} from './config/marketAccountCredentials.js';
import { createMarketSession, MarketReadAccount } from './platform/MarketReadAccount.js';
import { PlatformSession } from './platform/PlatformSession.js';
import { PlatformAccountQueue } from './platform/PlatformAccountQueue.js';
import {
  MARKET_ACCOUNT_REQUEST_ALLOWLIST,
  PlatformHttpClient,
} from './platform/PlatformHttpClient.js';
import { PartnerInventoryFetcher } from './platform/PartnerInventoryFetcher.js';
import { logger } from './logger.js';
import { correlationMiddleware } from './api/middleware.js';
import { buildRouter } from './api/routes.js';
import { InventoryService } from './trade/InventoryService.js';
import { HttpInventoryFetcher, isNoAccessAnswer } from './trade/HttpInventoryFetcher.js';
import { MarketInventoryService } from './trade/MarketInventoryService.js';
import { TradeHoldService } from './trade/TradeHoldService.js';
import { LimitedAccountService } from './trade/LimitedAccountService.js';
import { CommunityReadQueue } from './queue/CommunityReadQueue.js';
import { RateLimitedQueue } from './queue/RateLimitedQueue.js';
import type { SteamQueueClass } from './queue/SteamQueueClass.js';
import { CommunityHealthTracker } from './health/CommunityHealth.js';
import {
  inventoryCacheTotal,
  limitedAccountChecksTotal,
  marketAccountReadsTotal,
  observeCommunityRequestsInLastMinute,
  observeMarketAccount,
  observePlatformCooldown,
  observePlatformTokenExpiry,
  partnerInventoryReadsTotal,
  platformSessionUp,
  rateLimitedQueueDepth,
  steamMarketInventoryPages,
  steamMarketInventoryTooLargeTotal,
  steamMarketQueueBusyTotal,
  steamQueueRequestsTotal,
} from './metrics.js';
import {
  InMemoryInventoryCache,
  RedisInventoryCache,
  type InventoryCache,
} from './cache/InventoryCache.js';
import {
  InMemoryLimitedAccountCache,
  RedisLimitedAccountCache,
  type LimitedAccountCache,
} from './cache/LimitedAccountCache.js';

// T161 / T171a — fail closed before anything is built or listens: without its
// internal key (05 §3.4) the service does not start. T171a — the key comes from
// its Docker secret file, the same file the backend reads
// (config/sharedSecrets.ts); outside NODE_ENV=development|test a plain
// INTERNAL_KEY variable stops the service. The error carries the code; the
// stack trace on stderr is the container's last word.
const internalKey = startupInternalKey();

function startupInternalKey(): string {
  try {
    const loaded = loadInternalKey(process.env);
    logger.info(
      { internalKeySource: loaded.source },
      'Internal key: loaded (source only — the value is never logged)',
    );
    return loaded.internalKey;
  } catch (err) {
    const code =
      err instanceof InternalKeyError || err instanceof SharedSecretError
        ? err.code
        : 'STARTUP_FAILED';
    logger.fatal({ code }, `Steam sidecar refused to start: ${code}`);
    throw err;
  }
}

// T171b — the Steam Web API key and the Redis password come from their Docker
// secret files (config/providerCredentials.ts); outside NODE_ENV=development|test
// a plain STEAM_API_KEY, or a password inside REDIS_URL, stops the service.
// The startup line names the sources, never a value or the Redis URL.
const providerCredentials = startupProviderCredentials();

function startupProviderCredentials() {
  try {
    const loaded = loadProviderCredentials(process.env);
    logger.info(
      {
        steamApiKeySource: loaded.sources.steamApiKey,
        redisPasswordSource: loaded.sources.redisPassword,
        redisCache: loaded.redisUrl !== '',
      },
      'Provider credentials: loaded (sources only — values are never logged)',
    );
    return loaded;
  } catch (err) {
    const code = err instanceof CredentialError ? err.code : 'STARTUP_FAILED';
    logger.fatal({ code }, `Steam sidecar refused to start: ${code}`);
    throw err;
  }
}

// T172g — the platform Steam account's refresh token (config/platformCredentials.ts).
// A token in the environment outside development, a token given twice, or an
// unreadable mount is a deployment mistake and stops the service (the T171
// rule). A missing / empty file is NOT (owner decision K6): the service runs,
// the partner-inventory route answers 503 PLATFORM_SESSION_NOT_CONFIGURED and
// /health says degraded. An invalid or EXPIRED token does not stop it either —
// a token that lapsed while the container was down must not take the seller-side
// reads and the trade-hold probe with it; the session starts `down`.
const platformCredential = startupPlatformRefreshToken();

function startupPlatformRefreshToken(): {
  token: PlatformRefreshToken | null;
  invalidReason?: string;
} {
  try {
    const loaded = loadPlatformRefreshToken(process.env);
    if (loaded.configured) {
      logger.info(
        {
          platformTokenSource: loaded.source,
          platformSteamId: loaded.steamId,
          platformTokenExpiresAt: loaded.expiresAt.toISOString(),
        },
        'Platform Steam refresh token: loaded (source only — the token is never logged)',
      );
    } else {
      logger.warn(
        { event: 'PLATFORM_SESSION_NOT_CONFIGURED', path: loaded.path },
        'No platform Steam refresh token — partner inventory reads answer 503 (DEPLOY_RUNBOOK "Platform Steam hesabı")',
      );
    }
    return { token: loaded };
  } catch (err) {
    if (err instanceof PlatformCredentialInvalidError) {
      logger.error(
        { event: 'PLATFORM_REFRESH_TOKEN_INVALID', code: err.code, reason: err.message },
        'Platform Steam refresh token refused — the platform session stays down',
      );
      return { token: null, invalidReason: `${err.code}: ${err.message}` };
    }
    const code = err instanceof CredentialError ? err.code : 'STARTUP_FAILED';
    logger.fatal({ code }, `Steam sidecar refused to start: ${code}`);
    throw err;
  }
}

// T187 — the marketplace's own reading account (config/marketAccountCredentials.ts).
// Optional: without a usable token the marketplace reads anonymously and
// nothing else changes. The account's SteamID is never logged.
const marketCredential = startupMarketAccount();

function startupMarketAccount() {
  const platformSteamId = platformCredential.token?.configured
    ? platformCredential.token.steamId
    : null;
  try {
    const loaded = loadMarketAccountCredential(process.env, platformSteamId);
    if (loaded.status === 'configured') {
      logger.info(
        {
          marketAccountTokenSource: loaded.source,
          marketAccountTokenExpiresAt: loaded.expiresAt.toISOString(),
        },
        'Marketplace Steam account: loaded (neither the token nor the account is logged)',
      );
    } else if (loaded.status === 'unusable') {
      logger.error(
        { event: 'MARKET_ACCOUNT_TOKEN_REFUSED', reason: loaded.reason },
        'Marketplace Steam account not used — marketplace inventories are read anonymously',
      );
    }
    return loaded;
  } catch (err) {
    const code = err instanceof CredentialError ? err.code : 'STARTUP_FAILED';
    logger.fatal({ code }, `Steam sidecar refused to start: ${code}`);
    throw err;
  }
}

// T133 — the sidecar is a READ-ONLY Steam proxy. The bot pool, its
// credentials and the trade offer send/monitor stack went with the custody
// layer (05 §3.2). Everything wired below is keyed on the platform's Steam Web
// API key, on anonymous Community reads or — T172g — on the platform
// account's READ-ONLY web session (partner inventory only; no offer is ever
// created or sent). A missing/empty STEAM_API_KEY degrades a single route
// (trade-hold → 503) instead of blocking startup; so does a missing platform
// token (partner-inventory → 503).
const app = express();

// T120 — queue depth is published from the wiring layer so the queue itself
// stays free of the Prometheus import (the prom-client registry is
// process-global and must be touched from exactly one place).
const observeQueueDepth =
  (queue: string) =>
  (depth: number): void => {
    rateLimitedQueueDepth.set({ queue }, depth);
  };
// T185 — the community and platform queues publish one series per class.
const observeClassedQueueDepth =
  (queue: string) =>
  (depth: number, queueClass: SteamQueueClass = 'P2P'): void => {
    rateLimitedQueueDepth.set({ queue, class: queueClass }, depth);
  };

// Trade-hold / MA check (08 §2.2) — Steam Web API call rate-limited to the
// documented 1 req/s budget shared with other Web API usage.
const steamWebApiQueue = new RateLimitedQueue(
  config.steamWebApiRequestsPerSecond,
  1_000,
  observeQueueDepth('webapi'),
);
const tradeHoldService = new TradeHoldService(providerCredentials.steamApiKey, steamWebApiQueue);

// T187 — session, queue and HTTP client of the marketplace's account; none of
// them is shared with the platform account below.
const marketAccount =
  marketCredential.status === 'configured' ? buildMarketAccount(marketCredential) : null;

function buildMarketAccount(credential: ConfiguredMarketAccount) {
  const session = createMarketSession({
    refreshToken: credential.refreshToken,
    refreshTokenExpiresAt: credential.expiresAt,
    log: logger.child({ steamAccount: 'market' }),
  });
  const reader = new MarketReadAccount({
    session,
    http: new PlatformHttpClient({ allowlist: MARKET_ACCOUNT_REQUEST_ALLOWLIST }),
    ownSteamId: credential.steamId,
    onOutcome: (queueClass, result) => marketAccountReadsTotal.inc({ class: queueClass, result }),
    onDepthChange: observeClassedQueueDepth('market_account'),
  });
  observeMarketAccount({
    sessionUp: () => session.state === 'up',
    cooldownSeconds: () => reader.cooldownRemainingSeconds(),
    tokenExpiresInSeconds: () => session.refreshTokenExpiresInSeconds(),
  });
  return { session, reader };
}

// T120 — the Steam Community inventory endpoint gets its OWN queue (08 §2.6).
// Its limit is far tighter than the Web API's and it is now on the critical
// path: inventory reads are the only means of verifying delivery (02 §9.2), so
// they must not queue behind trade-hold checks governed by a different budget.
// T185 — the queue has classes (08 §11.2): P2P reads as before, marketplace
// reads only through a reservation and only while P2P leaves room.
const steamCommunityQueue = new CommunityReadQueue({
  requestsPerMinute: config.steamCommunityRequestsPerMinute,
  onDepthChange: observeClassedQueueDepth('community'),
  onRequest: (queueClass, result) => steamQueueRequestsTotal.inc({ class: queueClass, result }),
  onBusy: (queueClass) => steamMarketQueueBusyTotal.inc({ class: queueClass }),
  isNoAccess: isNoAccessAnswer,
  inventoryAccount: marketAccount?.reader,
});
observeCommunityRequestsInLastMinute(() => steamCommunityQueue.requestsInLastMinute());

// T67 — inventory service wires:
//   * Anonymous SteamCommunity instance (read-only; profile auth not required)
//   * Redis when REDIS_URL is set, else in-memory fallback (dev/test friendly).
//   * The Community queue above (T120).
// Tek Redis bağlantısı iki önbelleğe de hizmet eder. İstemci bilerek bir
// değişkene alındı: `new Redis(...)`'i her önbelleğin kendi üçlü ifadesinde
// kurmak ikinci bir bağlantı açardı ve bunu kimse fark etmezdi.
const redisClient = providerCredentials.redisUrl ? new Redis(providerCredentials.redisUrl) : null;
const inventoryCache: InventoryCache = redisClient
  ? new RedisInventoryCache(redisClient)
  : new InMemoryInventoryCache();
const inventoryFetcher = new HttpInventoryFetcher();
const inventoryService = new InventoryService(
  // F2 — `steamcommunity` paketi yerine doğrudan HTTP: paketin taşıdığı
  // eski `request` yığını Steam tarafından 429 ile reddediliyordu, aynı
  // konteynerden düz fetch 200 dönüyordu (`UITour-InventoryClientRefusedBySteam`).
  inventoryFetcher,
  inventoryCache,
  steamCommunityQueue,
  (result) => inventoryCacheTotal.inc({ result }),
);
// T185 — marketplace inventory reads (08 §11.2); the P2P cache is not touched.
const marketInventoryService = new MarketInventoryService({
  fetcher: inventoryFetcher,
  account: marketAccount?.reader,
  onPages: (pages) => steamMarketInventoryPages.observe(pages),
  onTooLarge: () => steamMarketInventoryTooLargeTotal.inc(),
});

// Limited-account kontrolü (08 §2.2a) — Steam Community profil XML'i, yani
// envanter okumalarıyla AYNI kotayı paylaşır ve bu yüzden aynı kuyruğa girer.
// Önbellek yalnız doğrulanmış TEMİZ sonucu tutar; kısıtlı ve arıza cevapları
// her seferinde canlı okunur (bloke eden karar bayat veriden verilmez).
const limitedAccountCache: LimitedAccountCache = redisClient
  ? new RedisLimitedAccountCache(redisClient, config.steamLimitedAccountCacheTtlSeconds)
  : new InMemoryLimitedAccountCache(config.steamLimitedAccountCacheTtlSeconds * 1000);
const communityHealth = new CommunityHealthTracker();
const limitedAccountService = new LimitedAccountService({
  cache: limitedAccountCache,
  queue: steamCommunityQueue,
  sampleCount: config.steamLimitedAccountSamples,
  sampleDelayMs: config.steamLimitedAccountSampleDelayMs,
  deadlineMs: config.steamLimitedAccountDeadlineMs,
  onOutcome: (result) => {
    limitedAccountChecksTotal.inc({ result });
    // Pasif community sağlığı: bu çağrılar zaten yapılıyor, sonuçları
    // sayılınca community kesintisi ek istek harcamadan görünür olur.
    if (result === 'unreadable') communityHealth.recordFailure();
    else if (result !== 'cache_hit') communityHealth.recordSuccess();
  },
});

// T172g — the platform account (plan §1–§2). Its own session, its own queue
// (NOT the anonymous Community queue: the 2026-12-08 measurement saw the
// logged-in account limited while anonymous reads from the same IP were not)
// and the only HTTP client that carries its cookies (GET partnerinventory only).
const platformToken = platformCredential.token;
const platformSession = new PlatformSession({
  refreshToken: platformToken?.configured ? platformToken.refreshToken : null,
  refreshTokenExpiresAt: platformToken?.configured ? platformToken.expiresAt : null,
  invalidReason: platformCredential.invalidReason,
  onStateChange: (state) => platformSessionUp.set(state === 'up' ? 1 : 0),
});
observePlatformTokenExpiry(() => platformSession.refreshTokenExpiresInSeconds());
const platformQueue = new PlatformAccountQueue({
  requestsPerMinute: config.steamPlatformRequestsPerMinute,
  cooldownSeconds: config.steamPlatformCooldownSeconds,
  onDepthChange: observeClassedQueueDepth('platform'),
});
observePlatformCooldown(() => platformQueue.cooldownRemainingSeconds());
const partnerInventoryFetcher = new PartnerInventoryFetcher({
  session: platformSession,
  queue: platformQueue,
  http: new PlatformHttpClient(),
  onOutcome: (result, queueClass) => partnerInventoryReadsTotal.inc({ class: queueClass, result }),
});
platformSession.start();
marketAccount?.session.start();

// Middleware
app.use(express.json());
app.use(correlationMiddleware);

// Routes
app.use(
  buildRouter({
    internalKey,
    inventoryService,
    tradeHoldService,
    limitedAccountService,
    communityQueue: steamCommunityQueue,
    marketInventoryService,
    partnerInventoryReader: partnerInventoryFetcher,
    health: { communityHealth, platformSession },
  }),
);

// Start server
const server = app.listen(config.port, '0.0.0.0', () => {
  logger.info({ port: config.port }, 'Steam sidecar listening');
});

// Graceful shutdown (09 §17.9)
function shutdown(signal: string): void {
  logger.info({ signal }, 'Graceful shutdown started');

  // Stop accepting new connections. The platform session's refresh timer is
  // stopped (T172g; nothing is written anywhere — the cookies live only in
  // memory); the rate-limited queues are in-process timers that die with it.
  platformSession.stop();
  marketAccount?.session.stop();
  server.close(() => {
    logger.info('HTTP server closed');
  });

  const forceTimer = setTimeout(() => {
    logger.error('Forced shutdown — timeout exceeded');
    process.exit(1);
  }, config.shutdownTimeoutMs);
  forceTimer.unref();

  logger.info('Graceful shutdown complete');
  process.exit(0);
}

process.on('SIGTERM', () => shutdown('SIGTERM'));
process.on('SIGINT', () => shutdown('SIGINT'));
