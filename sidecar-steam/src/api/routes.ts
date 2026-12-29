import { Router, type Request, type Response } from 'express';
import { healthCheckFactory, type HealthDeps } from '../health/HealthController.js';
import { metricsHandler } from '../metrics.js';
import { internalKeyAuth } from './middleware.js';
import type { InventoryService } from '../trade/InventoryService.js';
import { SteamApiKeyMissingError, type TradeHoldService } from '../trade/TradeHoldService.js';
import {
  SteamProfileUnreadableError,
  type LimitedAccountService,
} from '../trade/LimitedAccountService.js';
import { SteamApiError } from '../errors/SidecarError.js';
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

  apiRouter.get('/inventory/:steamId', inventoryGetHandler(inventoryService));
  apiRouter.delete('/inventory/:steamId/cache', inventoryInvalidateHandler(inventoryService));

  // Trade-hold / Mobile Authenticator check (08 §2.2, 07 §5.16a + §4.8).
  // Web-API-key call (no bot session) → IEconService/GetTradeHoldDurations/v1.
  apiRouter.get('/trade-hold/:steamId', tradeHoldGetHandler(tradeHoldService));

  // Limited-account check (08 §2.2a). Anonymous Steam Community profile XML —
  // NOT a Web API call and NOT the same question as trade-hold: a limited
  // account also reports a 0-second hold, which is exactly how the 2026-09-02
  // rehearsal reached escrowed payment on an account that could never trade.
  apiRouter.get('/account-limited/:steamId', accountLimitedGetHandler(limitedAccountService));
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
      outcome = await reader.read(steamId, token);
    } catch (err) {
      // A programming error (e.g. the allowlist refused a request). The
      // backend reads anything but 200/422 as unreadable.
      req.log.error(
        { partnerSteamId: steamId, errName: (err as Error).name },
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

function inventoryGetHandler(service?: InventoryService) {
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
    try {
      // 08 §2.3 — status codes are the contract the backend consumes today
      // (07 §6.1 maps them to 200 / 422 INVENTORY_PRIVATE / 503
      // STEAM_UNAVAILABLE / 422 INVENTORY_NOT_FOUND — the last from this
      // route's 404 + NO_INVENTORY body). `visibility` is carried in the body ALONGSIDE
      // them, never instead of them: collapsing every outcome onto 200 would
      // make a private profile look like an empty inventory to any consumer
      // that has not yet been taught to read the new field.
      const result = await service.getInventory(steamId, { refresh: refresh.value });
      switch (result.visibility) {
        case 'PUBLIC':
          res.status(200).json({ visibility: result.visibility, ...result.inventory });
          return;
        case 'PRIVATE':
          res.status(422).json({
            visibility: result.visibility,
            code: result.error.code,
            error: result.error.message,
          });
          return;
        case 'UNAVAILABLE':
          req.log.warn({ steamId, err: result.error.message }, 'Steam inventory upstream failure');
          res.status(503).json({
            visibility: result.visibility,
            code: result.error.code,
            error: result.error.message,
          });
          return;
        case 'NO_INVENTORY':
          // Steam 401 — the account has no CS2 inventory (P2P-InventoryUnauthorizedMapping).
          // 404, not 422: 422 already means PRIVATE to the backend, and a
          // backend that predates this branch reads 404 as Unavailable — the
          // behaviour it had before. The backend honours a 404 only when the
          // body says NO_INVENTORY, so a missing route can never pass for it.
          res.status(404).json({
            visibility: result.visibility,
            code: result.error.code,
            error: result.error.message,
          });
          return;
      }
    } catch (err) {
      req.log.error({ err, steamId }, 'InventoryService.getInventory threw');
      res.status(500).json({ error: (err as Error).message });
    }
  };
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

function accountLimitedGetHandler(service?: LimitedAccountService) {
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
