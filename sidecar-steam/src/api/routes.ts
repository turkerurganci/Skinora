import { Router, type Request, type Response } from 'express';
import { healthCheckFactory, type HealthDeps } from '../health/HealthController.js';
import { metricsHandler } from '../metrics.js';
import { internalKeyAuth } from './middleware.js';
import type { InventoryReadResult, InventoryService } from '../trade/InventoryService.js';
import { SteamUnavailableError } from '../trade/InventoryService.js';
import type {
  MarketInventoryReadResult,
  MarketInventoryService,
} from '../trade/MarketInventoryService.js';
import type {
  CommunityReadQueue,
  ReservationPart,
  ReservedRead,
} from '../queue/CommunityReadQueue.js';
import {
  isMarketQueueClass,
  isSteamQueueClass,
  type SteamQueueClass,
} from '../queue/SteamQueueClass.js';
import { SteamApiKeyMissingError, type TradeHoldService } from '../trade/TradeHoldService.js';
import {
  SteamProfileUnreadableError,
  type LimitedAccountService,
} from '../trade/LimitedAccountService.js';
import { SteamApiError, SteamRateLimitedError } from '../errors/SidecarError.js';
import type {
  PartnerInventoryReader,
  PartnerInventoryResult,
} from '../platform/PartnerInventoryFetcher.js';
import { steamId64ToAccountId } from '../platform/tradeOfferReferer.js';

/** SteamID64 is a 17-digit decimal — looser regex catches obvious garbage early. */
const STEAM_ID64_REGEX = /^7656119[0-9]{10}$/;

/**
 * T172g — a trade offer access token, the backend TradeUrlParser's rule
 * (`ITradeUrlParser.cs`: letters, digits, `-`, `_`, at most 20).
 */
const TRADE_TOKEN_REGEX = /^[A-Za-z0-9_-]{1,20}$/;

const UUID_REGEX = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** T185 — trade check samples one reservation may ask for (08 §11.2). */
const MAX_TRADE_SAMPLES = 3;
/** T186 — reads one purchase can need: the samples and the inventory. */
const MAX_READS = MAX_TRADE_SAMPLES + 1;
/** T185 — upper bound of `marketplace.steam_inventory_reads_per_minute` (06 §9.7). */
const MAX_MARKET_LIMIT_PER_MINUTE = 10;

/**
 * Everything this sidecar serves (T133). The surface is deliberately
 * read-only: every route asks Steam a question and none of them changes
 * anything on Steam's side. The bot pool, trade offer send/monitor and
 * bot-status routes went with the custody layer (02 §2.1) — the platform holds
 * no items and sends no offers, so there is nothing left here to write. The
 * only local write is a cache invalidation, which touches nothing upstream.
 */
export interface RouterDeps {
  /**
   * T161 — the X-Internal-Key every /api route requires (05 §3.4). Required:
   * the router cannot be built without one (fail closed, config/internalKey.ts).
   */
  internalKey: string;
  inventoryService?: InventoryService;
  tradeHoldService?: TradeHoldService;
  limitedAccountService?: LimitedAccountService;
  /** T185 — reservations for marketplace reads (08 §11.2). */
  communityQueue?: CommunityReadQueue;
  marketInventoryService?: MarketInventoryService;
  /**
   * T172g — the buyer-side partner-inventory read with the platform account
   * (08 §2.4). Absent → the route answers 503 PLATFORM_SESSION_NOT_CONFIGURED.
   */
  partnerInventoryReader?: PartnerInventoryReader;
  /**
   * WP5 — overrides the `/health` outbound probe. Threaded through so tests can
   * exercise the route without reaching the real Steam API; production passes
   * nothing and gets the real probe.
   */
  health?: HealthDeps;
}

export function buildRouter(deps: RouterDeps): Router {
  const {
    internalKey,
    inventoryService,
    tradeHoldService,
    limitedAccountService,
    communityQueue,
    marketInventoryService,
    partnerInventoryReader,
    health,
  } = deps;
  const router = Router();

  // Health check — no auth required
  router.get('/health', healthCheckFactory(health));

  // Prometheus metrics — no auth required (T16)
  router.get('/metrics', metricsHandler);

  // Authenticated API routes
  const apiRouter = Router();
  apiRouter.use(internalKeyAuth(internalKey));

  // T185 — a marketplace operation reserves its reads first, then makes them
  // with the `reservationId` (08 §11.2). Without one the read is P2P.
  apiRouter.post(
    '/inventory-queue/reservations',
    reservationPostHandler(communityQueue, limitedAccountService),
  );

  apiRouter.get(
    '/inventory/:steamId',
    inventoryGetHandler(inventoryService, communityQueue, marketInventoryService),
  );
  apiRouter.delete('/inventory/:steamId/cache', inventoryInvalidateHandler(inventoryService));

  // Trade-hold / Mobile Authenticator check (08 §2.2, 07 §5.16a + §4.8).
  // Web-API-key call (no bot session) → IEconService/GetTradeHoldDurations/v1.
  apiRouter.get('/trade-hold/:steamId', tradeHoldGetHandler(tradeHoldService));

  // Limited-account check (08 §2.2a). Anonymous Steam Community profile XML —
  // NOT a Web API call and NOT the same question as trade-hold: a limited
  // account also reports a 0-second hold, which is exactly how the 2026-09-02
  // rehearsal reached escrowed payment on an account that could never trade.
  apiRouter.get(
    '/account-limited/:steamId',
    accountLimitedGetHandler(limitedAccountService, communityQueue),
  );
  apiRouter.delete(
    '/account-limited/:steamId/cache',
    accountLimitedInvalidateHandler(limitedAccountService),
  );

  // T172g — the buyer's partner inventory (trade offer page data, contexts 16
  // and 2) read with the platform account's session. READ-ONLY: no offer is
  // created or sent (platform/PlatformHttpClient.ts allowlist). No cache.
  apiRouter.get('/partner-inventory/:steamId', partnerInventoryGetHandler(partnerInventoryReader));

  router.use('/api', apiRouter);
  return router;
}

/**
 * T185 — `POST /api/inventory-queue/reservations` (08 §11.2). 200 with what was
 * granted (possibly less than asked), 503 `MARKET_QUEUE_BUSY` when nothing
 * could be, 503 `STEAM_RATE_LIMITED` inside a block window. Never calls Steam.
 *
 * T186 — two optional fields. `acceptKnownClean`: when the 24-hour record
 * already says the trade-check account is clean, no sample is reserved for it
 * and every answer carries `tradeCheckCleanForSeconds`, how long the record still
 * holds. `maxReads`: the most the caller may read, samples and inventory
 * together; samples come first.
 */
function reservationPostHandler(
  queue?: CommunityReadQueue,
  limitedAccounts?: LimitedAccountService,
) {
  return async (req: Request, res: Response): Promise<void> => {
    if (!queue) {
      res.status(503).json({ error: 'Community queue not initialized' });
      return;
    }
    const body = (req.body ?? {}) as Record<string, unknown>;
    const { queueClass, marketLimitPerMinute, tradeSamples = 0 } = body;
    const acceptKnownClean = body.acceptKnownClean ?? false;
    const maxReads = body.maxReads ?? MAX_READS;
    const inventory = body.inventory ?? undefined;
    const tradeCheck = body.tradeCheck ?? undefined;
    const reject = (error: string): void => {
      res.status(400).json({ error });
    };
    if (!isMarketQueueClass(queueClass)) {
      return reject('queueClass must be a marketplace class (P2P reads are not reserved)');
    }
    if (!isOptionalSteamId(inventory) || !isOptionalSteamId(tradeCheck)) {
      return reject('inventory and tradeCheck must be valid SteamID64 strings when given');
    }
    if (!isIntegerBetween(tradeSamples, 0, MAX_TRADE_SAMPLES)) {
      return reject(`tradeSamples must be an integer from 0 to ${MAX_TRADE_SAMPLES}`);
    }
    if (!isIntegerBetween(marketLimitPerMinute, 1, MAX_MARKET_LIMIT_PER_MINUTE)) {
      return reject(
        `marketLimitPerMinute must be an integer from 1 to ${MAX_MARKET_LIMIT_PER_MINUTE}`,
      );
    }
    if (typeof acceptKnownClean !== 'boolean') {
      return reject('acceptKnownClean must be a boolean when given');
    }
    if (!isIntegerBetween(maxReads, 1, MAX_READS)) {
      return reject(`maxReads must be an integer from 1 to ${MAX_READS} when given`);
    }
    if (tradeSamples > 0 && tradeCheck === undefined) {
      return reject('tradeSamples needs a tradeCheck account');
    }
    if (tradeSamples === 0 && inventory === undefined) {
      return reject('nothing to reserve: give inventory or tradeCheck with tradeSamples');
    }

    try {
      // Without an inventory there would be nothing left to reserve.
      const cleanForSeconds =
        acceptKnownClean && tradeSamples > 0 && tradeCheck !== undefined && inventory !== undefined
          ? ((await limitedAccounts?.cleanForSeconds(tradeCheck)) ?? 0)
          : 0;
      const samples = cleanForSeconds > 0 ? 0 : Math.min(tradeSamples, maxReads);
      const known = cleanForSeconds > 0 ? { tradeCheckCleanForSeconds: cleanForSeconds } : {};
      const result = queue.reserve({
        queueClass,
        inventory: samples < maxReads ? inventory : undefined,
        tradeCheck,
        tradeSamples: samples,
        marketLimitPerMinute,
      });
      switch (result.status) {
        case 'GRANTED':
          res.status(200).json({
            reservationId: result.reservationId,
            granted: result.granted,
            expiresInSeconds: result.expiresInSeconds,
            ...known,
          });
          return;
        case 'BUSY':
          res.status(503).json({
            code: 'MARKET_QUEUE_BUSY',
            error: 'No marketplace read can be reserved right now',
            retryAfterSeconds: result.retryAfterSeconds,
            ...known,
          });
          return;
        case 'RATE_LIMITED':
          res.status(503).json({
            code: 'STEAM_RATE_LIMITED',
            error: 'Steam block window is open',
            retryAfterSeconds: result.retryAfterSeconds,
            ...known,
          });
          return;
      }
    } catch (err) {
      // The class only: no log line of a marketplace read names an account (05 §12.11).
      req.log.error({ queueClass, errName: (err as Error).name }, 'Reservation threw');
      res.status(500).json({ error: (err as Error).message });
    }
  };
}

function isIntegerBetween(value: unknown, min: number, max: number): value is number {
  return typeof value === 'number' && Number.isInteger(value) && value >= min && value <= max;
}

function isOptionalSteamId(value: unknown): value is string | undefined {
  return value === undefined || (typeof value === 'string' && STEAM_ID64_REGEX.test(value));
}

/**
 * T185 — which lane a read belongs to. No parameter → P2P, exactly the old
 * route. A marketplace class without a reservation is refused rather than
 * served as P2P: it would jump the queue it is meant to stand behind.
 */
function parseReservationParam(
  req: Request,
): { ok: true; reservationId: string | null } | { ok: false; error: string } {
  const { reservationId, queueClass } = req.query;
  if (reservationId !== undefined) {
    return typeof reservationId === 'string' && UUID_REGEX.test(reservationId)
      ? { ok: true, reservationId }
      : { ok: false, error: 'reservationId must be the id a reservation returned' };
  }
  if (queueClass !== undefined && queueClass !== 'P2P') {
    return { ok: false, error: 'a marketplace read needs a reservationId' };
  }
  return { ok: true, reservationId: null };
}

/**
 * Claims one part of a reservation. On a mismatch the 409 is already sent and
 * `undefined` returned; `null` means the reservation's 20 seconds are over (or
 * this process never issued it) — the read counts as unreadable (08 §11.2).
 */
function claimReservedRead(
  res: Response,
  queue: CommunityReadQueue,
  reservationId: string,
  part: ReservationPart,
  steamId: string,
): ReservedRead | null | undefined {
  const claim = queue.claim(reservationId, part, steamId);
  if (claim.status === 'OK') return claim.read;
  if (claim.status === 'EXPIRED') return null;
  res.status(409).json({
    code: 'RESERVATION_MISMATCH',
    error: 'The reservation does not cover this read or was already used for it',
  });
  return undefined;
}

/** Aborts when the caller closes the connection before the answer is sent. */
function callerGoneSignal(res: Response): AbortSignal {
  const controller = new AbortController();
  res.on('close', () => {
    if (!res.writableFinished) controller.abort();
  });
  return controller.signal;
}

/** T185 — `retryAfterSeconds`, only next to `STEAM_RATE_LIMITED` (08 §11.3). */
function retryAfterField(err: unknown): { retryAfterSeconds?: number } {
  return err instanceof SteamRateLimitedError ? { retryAfterSeconds: err.retryAfterSeconds } : {};
}

/**
 * T172g — contract `T172g_SIDECAR_SOZLESME` §1–§2: 200 READ (both contexts) ·
 * 422 INVALID_LINK · 503 UNREADABLE. The trade token never reaches a log
 * line, a metric label or an error body (the request line is masked in
 * correlationMiddleware).
 */
function partnerInventoryGetHandler(reader?: PartnerInventoryReader) {
  return async (req: Request, res: Response): Promise<void> => {
    const steamId = resolveSteamIdParam(req.params.steamId);
    // T172h — the trade offer page Referer names the 32-bit account id; an id
    // outside the individual-account range has none (the client would refuse).
    if (!steamId || steamId64ToAccountId(steamId) === null) {
      res.status(400).json({ error: 'steamId must be a valid SteamID64' });
      return;
    }
    const token = req.query.token;
    if (typeof token !== 'string' || !TRADE_TOKEN_REGEX.test(token)) {
      // The value is not echoed.
      res.status(400).json({
        error: 'token must be a trade offer access token (A-Z a-z 0-9 - _, at most 20)',
      });
      return;
    }
    const queueClass = parsePlatformQueueClass(req.query.queueClass);
    if (queueClass === null) {
      res.status(400).json({ error: 'queueClass must be P2P or MARKET_VERIFY' });
      return;
    }
    if (!reader) {
      res.status(503).json({
        result: 'UNREADABLE',
        code: 'PLATFORM_SESSION_NOT_CONFIGURED',
        error: 'Partner inventory reader not initialized',
      });
      return;
    }
    let outcome: PartnerInventoryResult;
    try {
      outcome =
        queueClass === 'P2P'
          ? await reader.read(steamId, token)
          : await reader.read(steamId, token, queueClass);
    } catch (err) {
      // A programming error (e.g. the allowlist refused a request). The
      // backend reads anything but 200/422 as unreadable.
      req.log.error(
        {
          ...(queueClass === 'P2P' ? { partnerSteamId: steamId } : { queueClass }),
          errName: (err as Error).name,
        },
        'Partner inventory read threw',
      );
      res
        .status(500)
        .json({ result: 'UNREADABLE', code: 'INTERNAL_ERROR', error: 'internal error' });
      return;
    }
    switch (outcome.result) {
      case 'READ':
        res.status(200).json({ result: outcome.result, contexts: outcome.contexts });
        return;
      case 'INVALID_LINK':
        res.status(422).json(outcome);
        return;
      case 'UNREADABLE':
        res.status(503).json(outcome);
        return;
    }
  };
}

/**
 * T185 — the platform account's queue takes a class but no reservation, and
 * from the marketplace only delivery and settlement reads (08 §11.2).
 */
function parsePlatformQueueClass(raw: unknown): SteamQueueClass | null {
  if (raw === undefined) return 'P2P';
  return isSteamQueueClass(raw) && (raw === 'P2P' || raw === 'MARKET_VERIFY') ? raw : null;
}

function inventoryGetHandler(
  service?: InventoryService,
  queue?: CommunityReadQueue,
  marketService?: MarketInventoryService,
) {
  return async (req: Request, res: Response): Promise<void> => {
    if (!service) {
      res.status(503).json({ error: 'InventoryService not initialized' });
      return;
    }
    const steamId = resolveSteamIdParam(req.params.steamId);
    if (!steamId) {
      res.status(400).json({ error: 'steamId must be a valid SteamID64' });
      return;
    }
    const refresh = parseRefreshParam(req.query.refresh);
    if (!refresh.ok) {
      res.status(400).json({ error: refresh.error });
      return;
    }
    const reservation = parseReservationParam(req);
    if (!reservation.ok) {
      res.status(400).json({ error: reservation.error });
      return;
    }
    if (reservation.reservationId !== null) {
      // T185 — marketplace read: always live, whatever `refresh` says.
      if (!queue || !marketService) {
        res.status(503).json({ error: 'Marketplace reads not initialized' });
        return;
      }
      const read = claimReservedRead(res, queue, reservation.reservationId, 'inventory', steamId);
      if (read === undefined) return;
      const result: MarketInventoryReadResult =
        read === null
          ? {
              visibility: 'UNAVAILABLE',
              error: new SteamUnavailableError('The reservation has expired'),
            }
          : await marketService.read(steamId, read, callerGoneSignal(res));
      sendInventoryResult(res, result);
      return;
    }
    try {
      // 08 §2.3 — status codes are the contract the backend consumes today
      // (07 §6.1 maps them to 200 / 422 INVENTORY_PRIVATE / 503
      // STEAM_UNAVAILABLE / 422 INVENTORY_NOT_FOUND — the last from this
      // route's 404 + NO_INVENTORY body). `visibility` is carried in the body ALONGSIDE
      // them, never instead of them: collapsing every outcome onto 200 would
      // make a private profile look like an empty inventory to any consumer
      // that has not yet been taught to read the new field.
      const result = await service.getInventory(steamId, { refresh: refresh.value });
      if (result.visibility === 'UNAVAILABLE') {
        req.log.warn({ steamId, err: result.error.message }, 'Steam inventory upstream failure');
      }
      sendInventoryResult(res, result);
    } catch (err) {
      req.log.error({ err, steamId }, 'InventoryService.getInventory threw');
      res.status(500).json({ error: (err as Error).message });
    }
  };
}

function sendInventoryResult(res: Response, result: InventoryReadResult): void {
  if (result.visibility === 'PUBLIC') {
    res.status(200).json({ visibility: result.visibility, ...result.inventory });
    return;
  }
  // NO_INVENTORY: Steam 401 — the account has no CS2 inventory (P2P-InventoryUnauthorizedMapping).
  // 404, not 422: 422 already means PRIVATE to the backend, and a
  // backend that predates this branch reads 404 as Unavailable — the
  // behaviour it had before. The backend honours a 404 only when the
  // body says NO_INVENTORY, so a missing route can never pass for it.
  const status = { PRIVATE: 422, NO_INVENTORY: 404, UNAVAILABLE: 503 }[result.visibility];
  res.status(status).json({
    visibility: result.visibility,
    code: result.error.code,
    error: result.error.message,
    ...retryAfterField(result.error),
  });
}

/** Accepted spellings of the 08 §2.3 `refresh` cache-bypass flag. */
const REFRESH_TRUE: ReadonlySet<string> = new Set(['true', '1']);
const REFRESH_FALSE: ReadonlySet<string> = new Set(['false', '0']);

/**
 * Parse `?refresh=`. Absent means "use the cache" (the ordinary listing read).
 *
 * An unrecognized value is rejected with 400 rather than silently treated as
 * false: the caller that sets this flag is a delivery-verification read, and
 * quietly serving it two-minute-old data is precisely the failure 08 §2.3
 * introduced the flag to prevent. Failing loud keeps the mistake visible.
 */
function parseRefreshParam(
  raw: unknown,
): { ok: true; value: boolean } | { ok: false; error: string } {
  if (raw === undefined) return { ok: true, value: false };
  if (typeof raw !== 'string') {
    return { ok: false, error: 'refresh must be a single value: true, false, 1 or 0' };
  }
  const normalized = raw.toLowerCase();
  if (REFRESH_TRUE.has(normalized)) return { ok: true, value: true };
  if (REFRESH_FALSE.has(normalized)) return { ok: true, value: false };
  return { ok: false, error: 'refresh must be one of: true, false, 1, 0' };
}

function inventoryInvalidateHandler(service?: InventoryService) {
  return async (req: Request, res: Response): Promise<void> => {
    if (!service) {
      res.status(503).json({ error: 'InventoryService not initialized' });
      return;
    }
    const steamId = resolveSteamIdParam(req.params.steamId);
    if (!steamId) {
      res.status(400).json({ error: 'steamId must be a valid SteamID64' });
      return;
    }
    await service.invalidate(steamId);
    res.status(204).send();
  };
}

function tradeHoldGetHandler(service?: TradeHoldService) {
  return async (req: Request, res: Response): Promise<void> => {
    if (!service) {
      res.status(503).json({ error: 'TradeHoldService not initialized' });
      return;
    }
    const steamId = resolveSteamIdParam(req.params.steamId);
    if (!steamId) {
      res.status(400).json({ error: 'steamId must be a valid SteamID64' });
      return;
    }
    // 08 §2.2 — non-friend targets require the trade_offer_access_token parsed
    // from the user's trade URL; the platform always supplies it.
    const accessToken = typeof req.query.accessToken === 'string' ? req.query.accessToken : '';
    if (!accessToken) {
      res.status(400).json({ error: 'accessToken query parameter is required' });
      return;
    }
    try {
      const result = await service.getTradeHold(steamId, accessToken);
      res.status(200).json(result);
    } catch (err) {
      if (err instanceof SteamApiKeyMissingError) {
        req.log.error('Trade-hold check requested but STEAM_API_KEY is not configured');
        res.status(503).json({ code: err.code, error: err.message });
        return;
      }
      if (err instanceof SteamApiError) {
        req.log.warn({ steamId, err: err.message }, 'Trade-hold upstream failure');
        res.status(503).json({ code: err.code, error: err.message });
        return;
      }
      req.log.error({ err, steamId }, 'TradeHoldService.getTradeHold threw');
      res.status(500).json({ error: (err as Error).message });
    }
  };
}

function accountLimitedGetHandler(service?: LimitedAccountService, queue?: CommunityReadQueue) {
  return async (req: Request, res: Response): Promise<void> => {
    if (!service) {
      res.status(503).json({ error: 'LimitedAccountService not initialized' });
      return;
    }
    const steamId = resolveSteamIdParam(req.params.steamId);
    if (!steamId) {
      res.status(400).json({ error: 'steamId must be a valid SteamID64' });
      return;
    }
    const reservation = parseReservationParam(req);
    if (!reservation.ok) {
      res.status(400).json({ error: reservation.error });
      return;
    }
    if (reservation.reservationId !== null) {
      // T185 — `samples` is sent on failure too: the caller keeps what was read.
      if (!queue) {
        res.status(503).json({ error: 'Marketplace reads not initialized' });
        return;
      }
      const read = claimReservedRead(res, queue, reservation.reservationId, 'tradeCheck', steamId);
      if (read === undefined) return;
      if (read === null) {
        res.status(503).json({
          code: 'STEAM_PROFILE_UNREADABLE',
          error: 'The reservation has expired',
          samples: 0,
        });
        return;
      }
      const result = await service.readSamples(steamId, read, callerGoneSignal(res));
      // Only on a joined read: its samples are reported by the call that made them.
      const joined = result.joined ? { joined: true } : {};
      if (result.status === 'READ') {
        const { limited, samples, source } = result;
        res.status(200).json({ limited, samples, source, ...joined });
        return;
      }
      res.status(503).json({
        code: result.error.code,
        error: result.error.message,
        samples: result.samples,
        ...joined,
        ...retryAfterField(result.error),
      });
      return;
    }
    // 08 §2.2a — no accessToken here on purpose: the profile XML is anonymous.
    // Requiring one would put this check out of reach of the seller-side gate,
    // which holds no trade token for the account it is about to clear.
    try {
      const result = await service.isLimited(steamId);
      res.status(200).json(result);
    } catch (err) {
      if (err instanceof SteamProfileUnreadableError) {
        req.log.warn(
          { steamId, shape: err.bodyShape, err: err.message },
          'Limited-account probe failed — gate closes',
        );
        res.status(503).json({ code: err.code, error: err.message });
        return;
      }
      if (err instanceof SteamRateLimitedError) {
        req.log.warn({ steamId, err: err.message }, 'Limited-account probe hit a Steam 429');
        res.status(503).json({ code: err.code, error: err.message, ...retryAfterField(err) });
        return;
      }
      req.log.error({ err, steamId }, 'LimitedAccountService.isLimited threw');
      res.status(500).json({ error: (err as Error).message });
    }
  };
}

function accountLimitedInvalidateHandler(service?: LimitedAccountService) {
  return async (req: Request, res: Response): Promise<void> => {
    if (!service) {
      res.status(503).json({ error: 'LimitedAccountService not initialized' });
      return;
    }
    const steamId = resolveSteamIdParam(req.params.steamId);
    if (!steamId) {
      res.status(400).json({ error: 'steamId must be a valid SteamID64' });
      return;
    }
    await service.invalidate(steamId);
    res.status(204).send();
  };
}

/**
 * Express `req.params` values are typed as `string | string[]` to allow array
 * notation (`?a[]=1&a[]=2`); for a path segment Express always emits a string.
 * Narrow here so the regex/test sites stay readable.
 */
function resolveSteamIdParam(raw: string | string[] | undefined): string | null {
  if (typeof raw !== 'string') return null;
  return STEAM_ID64_REGEX.test(raw) ? raw : null;
}
