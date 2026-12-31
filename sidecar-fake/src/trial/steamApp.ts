import express from 'express';
import type { Express, NextFunction, Request, Response } from 'express';
import crypto, { timingSafeEqual } from 'crypto';
import { getTradeHold, inventoryResponse, partnerInventoryResponse } from '../inventoryStore.js';
import { limitedResponse, reservationResponse } from '../reservations.js';
import { platformSessionCheck } from '../partnerState.js';
import { isLimitedUnavailable, isTradeHoldUnavailable } from './trialState.js';
import type { TrialMetrics } from './metrics.js';
import type { TrialLogger } from './trialLogger.js';

/**
 * T172d — the backend-facing surface of the trial Steam simulation (port 5100,
 * the only port on the compose network). Steam routes ONLY: no blockchain
 * router, no payment levers, no `/__e2e/*`, no control path (that listener is
 * on 127.0.0.1 inside the container, controlServer.ts).
 *
 * Every response — `/health`, `/metrics`, `/api/*` and the 404 — carries
 * `X-Skinora-Steam-Simulated: 1`. The backend accepts such an answer only while
 * `SteamSidecar:AllowSimulated=true`; otherwise it reads it as Unavailable and
 * logs STEAM_SIMULATED_ANSWER_REFUSED (lock 3 — a simulation wired in under the
 * real service's name still cannot become delivery evidence).
 *
 * The `/api` routes follow the real service (sidecar-steam/src/api/routes.ts)
 * where the backend could tell the difference: mandatory internal key
 * (timing-safe), SteamID64 check, `?refresh` validation, `accessToken`
 * required on trade-hold, 503 branches for trade-hold / limited, and the
 * NO_INVENTORY 404.
 */
export const SIMULATED_HEADER = 'X-Skinora-Steam-Simulated';

const STEAM_ID64 = /^7656119[0-9]{10}$/;

export interface SteamAppDeps {
  internalKey: string;
  metrics: TrialMetrics;
  logger: TrialLogger;
}

function parseRefresh(raw: unknown): { ok: true } | { ok: false; error: string } {
  if (raw === undefined) return { ok: true };
  if (typeof raw !== 'string') {
    return { ok: false, error: 'refresh must be a single value: true, false, 1 or 0' };
  }
  return ['true', '1', 'false', '0'].includes(raw.toLowerCase())
    ? { ok: true }
    : { ok: false, error: 'refresh must be one of: true, false, 1, 0' };
}

export function buildTrialSteamApp(deps: SteamAppDeps): Express {
  if (!deps.internalKey) {
    throw new Error(
      'buildTrialSteamApp needs the internal key — the simulation does not run without one.',
    );
  }
  const expected = Buffer.from(deps.internalKey, 'utf8');
  const app = express();
  app.disable('x-powered-by');

  app.use((req: Request, res: Response, next: NextFunction) => {
    res.setHeader(SIMULATED_HEADER, '1');
    const header = req.headers['x-correlation-id'];
    const correlationId = (Array.isArray(header) ? header[0] : header) || crypto.randomUUID();
    req.correlationId = correlationId;
    res.setHeader('X-Correlation-Id', correlationId);
    next();
  });

  // T172g — `steam-platform-session` (contract §4): `degraded` while the
  // `session-down` command holds it; always HTTP 200, never `unhealthy`.
  app.get('/health', (_req, res) => {
    const session = platformSessionCheck();
    res.json({
      status: session.status === 'healthy' ? 'ok' : 'degraded',
      service: 'skinora-steam-fake',
      simulated: true,
      checks: [session],
    });
  });

  app.get('/metrics', (_req, res) => {
    res.type('text/plain; version=0.0.4').send(deps.metrics.render());
  });

  const api = express.Router();

  api.use((req: Request, res: Response, next: NextFunction) => {
    const header = req.headers['x-internal-key'];
    const presented = Buffer.from(typeof header === 'string' ? header : '', 'utf8');
    if (presented.length !== expected.length || !timingSafeEqual(presented, expected)) {
      res.status(401).json({ error: 'Unauthorized' });
      return;
    }
    next();
  });

  // Read trace: one counter + one log line per backend call (route, steamId, status).
  const answer = (
    route: string,
    req: Request,
    res: Response,
    status: number,
    body?: Record<string, unknown>,
  ) => {
    deps.metrics.incApi(route, status);
    deps.logger.info(
      { route, steamId: req.params.steamId, status, correlationId: req.correlationId },
      'steam fake api read',
    );
    if (body === undefined) res.status(status).end();
    else res.status(status).json(body);
  };

  const steamIdOk = (route: string, req: Request, res: Response): boolean => {
    if (STEAM_ID64.test(String(req.params.steamId ?? ''))) return true;
    answer(route, req, res, 400, { error: 'steamId must be a valid SteamID64' });
    return false;
  };

  // T186 — a marketplace operation reserves its reads first (08 §11.2).
  api.post('/inventory-queue/reservations', express.json(), (req, res) => {
    const { status, body } = reservationResponse(req.body);
    answer('inventory_reservation', req, res, status, body);
  });

  api.get('/inventory/:steamId', (req, res) => {
    if (!steamIdOk('inventory', req, res)) return;
    const refresh = parseRefresh(req.query.refresh);
    if (!refresh.ok) {
      answer('inventory', req, res, 400, { error: refresh.error });
      return;
    }
    const market = req.query.reservationId !== undefined;
    const { status, body } = inventoryResponse(String(req.params.steamId), new Date(), market);
    answer('inventory', req, res, status, body);
  });

  // T172g — the platform account's partner-inventory read (contract §1/§2).
  // The token is validated and used, never logged: the read trace above logs
  // route, steamId and status only.
  api.get('/partner-inventory/:steamId', (req, res) => {
    const { status, body } = partnerInventoryResponse(String(req.params.steamId), req.query.token);
    answer('partner_inventory', req, res, status, body);
  });

  api.delete('/inventory/:steamId/cache', (req, res) => {
    if (!steamIdOk('inventory_cache', req, res)) return;
    answer('inventory_cache', req, res, 204);
  });

  api.get('/trade-hold/:steamId', (req, res) => {
    if (!steamIdOk('trade_hold', req, res)) return;
    const accessToken = typeof req.query.accessToken === 'string' ? req.query.accessToken : '';
    if (!accessToken) {
      answer('trade_hold', req, res, 400, { error: 'accessToken query parameter is required' });
      return;
    }
    if (isTradeHoldUnavailable(req.params.steamId)) {
      answer('trade_hold', req, res, 503, {
        code: 'STEAM_API_ERROR',
        error: 'Steam Web API is unavailable (simulated)',
      });
      return;
    }
    answer('trade_hold', req, res, 200, { ...getTradeHold(req.params.steamId) });
  });

  api.get('/account-limited/:steamId', (req, res) => {
    if (!steamIdOk('account_limited', req, res)) return;
    if (isLimitedUnavailable(req.params.steamId)) {
      answer('account_limited', req, res, 503, {
        code: 'STEAM_PROFILE_UNREADABLE',
        error: 'Steam profile could not be read (simulated)',
      });
      return;
    }
    const { status, body } = limitedResponse(req.params.steamId, req.query.reservationId);
    answer('account_limited', req, res, status, body);
  });

  api.delete('/account-limited/:steamId/cache', (req, res) => {
    if (!steamIdOk('account_limited_cache', req, res)) return;
    answer('account_limited_cache', req, res, 204);
  });

  app.use('/api', api);

  app.use((_req, res) => {
    res.status(404).json({ error: 'Not found' });
  });

  return app;
}
