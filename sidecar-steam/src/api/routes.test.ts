import { describe, it, expect, vi, beforeEach } from 'vitest';
import express from 'express';
import type { AddressInfo } from 'net';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';

vi.mock('../logger.js', () => ({
  logger: {
    info: vi.fn(),
    warn: vi.fn(),
    error: vi.fn(),
    debug: vi.fn(),
    child: vi.fn().mockReturnThis(),
  },
  loggerForRequest: vi.fn(() => ({
    logger: {
      info: vi.fn(),
      warn: vi.fn(),
      error: vi.fn(),
      debug: vi.fn(),
      child: vi.fn().mockReturnThis(),
    },
    correlationId: 'test-correlation-id',
  })),
}));

import { buildRouter } from './routes.js';
import type { Request, Response, NextFunction } from 'express';
import { resetHealthCacheForTests } from '../health/HealthController.js';
import { correlationMiddleware } from './middleware.js';
import {
  InventoryNotFoundError,
  InventoryShortReadError,
  InventoryPrivateError,
  InventoryService,
  SteamUnavailableError,
  type InventoryFetcher,
  type InventoryReadResult,
} from '../trade/InventoryService.js';
import { InMemoryInventoryCache } from '../cache/InventoryCache.js';
import { SteamApiKeyMissingError, type TradeHoldService } from '../trade/TradeHoldService.js';
import {
  SteamProfileUnreadableError,
  type LimitedAccountService,
} from '../trade/LimitedAccountService.js';
import { SteamApiError } from '../errors/SidecarError.js';

beforeEach(() => {
  vi.clearAllMocks();
});

/**
 * T161 — every /api route requires the internal key (fail closed; there is no
 * "no key, skip auth" mode any more). These suites test the routes behind it,
 * so they present the key the way the backend does; the key check itself is
 * covered in middleware.test.ts and at the end of this file.
 */
const TEST_INTERNAL_KEY = 'test-internal-key-'.padEnd(64, 'k');
function presentKey(req: Request, _res: Response, next: NextFunction): void {
  req.headers['x-internal-key'] = TEST_INTERNAL_KEY;
  next();
}

// ---------------------------------------------------------------------------
// T67 — GET /api/inventory/:steamId + DELETE /api/inventory/:steamId/cache
// ---------------------------------------------------------------------------

const VALID_STEAM_ID = '76561198000000123';

async function startInventoryApp(
  service: InventoryService,
): Promise<{ url: string; close: () => Promise<void> }> {
  const app = express();
  app.use(express.json());
  app.use(correlationMiddleware);
  app.use(presentKey, buildRouter({ internalKey: TEST_INTERNAL_KEY, inventoryService: service }));
  const server = await new Promise<import('http').Server>((resolve) => {
    const s = app.listen(0, () => resolve(s));
  });
  const port = (server.address() as AddressInfo).port;
  return {
    url: `http://127.0.0.1:${port}`,
    close: () => new Promise((resolve) => server.close(() => resolve())),
  };
}

const INVENTORY_PAYLOAD = {
  items: [
    {
      assetId: '27348562891',
      classId: '310776959',
      instanceId: '188530139',
      name: 'AK-47 | Redline',
      marketHashName: 'AK-47 | Redline (Field-Tested)',
      type: 'Rifle',
      exterior: 'Field-Tested',
      iconUrl: 'https://cdn.test/ak.png',
      tradable: true,
      marketable: true,
    },
  ],
  totalCount: 1,
  tradeableCount: 1,
};

/** Build an InventoryService double whose `getInventory` resolves `result`. */
function inventoryServiceReturning(result: InventoryReadResult): {
  service: InventoryService;
  getInventory: ReturnType<typeof vi.fn>;
} {
  const getInventory = vi.fn().mockResolvedValue(result);
  return {
    service: { getInventory, invalidate: vi.fn() } as unknown as InventoryService,
    getInventory,
  };
}

describe('GET /api/inventory/:steamId (T67)', () => {
  it('returns the inventory envelope on success', async () => {
    const { service, getInventory } = inventoryServiceReturning({
      visibility: 'PUBLIC',
      inventory: INVENTORY_PAYLOAD,
    });

    const ctx = await startInventoryApp(service);
    try {
      const res = await fetch(`${ctx.url}/api/inventory/${VALID_STEAM_ID}`);
      expect(res.status).toBe(200);
      // The T67 envelope fields are unchanged; `visibility` is additive so an
      // existing consumer that ignores it keeps working (backend T121 pending).
      expect(await res.json()).toEqual({ visibility: 'PUBLIC', ...INVENTORY_PAYLOAD });
      expect(getInventory).toHaveBeenCalledWith(VALID_STEAM_ID, { refresh: false });
    } finally {
      await ctx.close();
    }
  });

  it('returns 422 INVENTORY_PRIVATE when the profile is private', async () => {
    const { service } = inventoryServiceReturning({
      visibility: 'PRIVATE',
      error: new InventoryPrivateError(VALID_STEAM_ID),
    });

    const ctx = await startInventoryApp(service);
    try {
      const res = await fetch(`${ctx.url}/api/inventory/${VALID_STEAM_ID}`);
      // 07 §6.1's public contract: the status code stays the authoritative
      // signal — a private profile must NOT arrive as a 200 with an empty list.
      expect(res.status).toBe(422);
      const body = (await res.json()) as { code: string; visibility: string };
      expect(body.code).toBe('INVENTORY_PRIVATE');
      expect(body.visibility).toBe('PRIVATE');
    } finally {
      await ctx.close();
    }
  });

  it('returns 503 STEAM_UNAVAILABLE on upstream failure', async () => {
    const { service } = inventoryServiceReturning({
      visibility: 'UNAVAILABLE',
      error: new SteamUnavailableError('HTTP 503'),
    });

    const ctx = await startInventoryApp(service);
    try {
      const res = await fetch(`${ctx.url}/api/inventory/${VALID_STEAM_ID}`);
      expect(res.status).toBe(503);
      const body = (await res.json()) as { code: string; visibility: string };
      expect(body.code).toBe('STEAM_UNAVAILABLE');
      expect(body.visibility).toBe('UNAVAILABLE');
    } finally {
      await ctx.close();
    }
  });

  it('answers the shared NO_INVENTORY contract when the account has no CS2 inventory (Steam 401)', async () => {
    // The backend's client test serves this same file
    // (HttpSteamSidecarInventoryClientTests), so the two sides cannot drift
    // apart on the status or on the body fields the backend keys on.
    const contract = JSON.parse(
      readFileSync(
        resolve(__dirname, '../../contracts/inventory/no-inventory.response.json'),
        'utf8',
      ),
    ) as { status: number; body: { visibility: string; code: string } };
    const { service } = inventoryServiceReturning({
      visibility: 'NO_INVENTORY',
      error: new InventoryNotFoundError(VALID_STEAM_ID),
    });

    const ctx = await startInventoryApp(service);
    try {
      const res = await fetch(`${ctx.url}/api/inventory/${VALID_STEAM_ID}`);
      // Not 422 (PRIVATE to the backend) and not 200 (an empty list would be a
      // claim about the items); the backend honours this 404 only with the body.
      expect(res.status).toBe(contract.status);
      const body = (await res.json()) as { code: string; visibility: string };
      expect(body.code).toBe(contract.body.code);
      expect(body.visibility).toBe(contract.body.visibility);
    } finally {
      await ctx.close();
    }
  });

  it('answers the shared incomplete-list contract for a short read (T228)', async () => {
    // Same file as the backend's client test. Status and visibility are those of
    // any unreadable inventory; only `code` names the reason.
    const contract = JSON.parse(
      readFileSync(
        resolve(__dirname, '../../contracts/inventory/incomplete.response.json'),
        'utf8',
      ),
    ) as { status: number; body: Record<string, string> };
    const { service } = inventoryServiceReturning({
      visibility: 'UNAVAILABLE',
      error: new InventoryShortReadError(219, 220),
    });

    const ctx = await startInventoryApp(service);
    try {
      const res = await fetch(`${ctx.url}/api/inventory/${VALID_STEAM_ID}`);
      expect(res.status).toBe(contract.status);
      expect(await res.json()).toEqual(contract.body);
    } finally {
      await ctx.close();
    }
  });

  it('distinguishes UNAVAILABLE from a PUBLIC-but-empty inventory', async () => {
    const { service } = inventoryServiceReturning({
      visibility: 'PUBLIC',
      inventory: { items: [], totalCount: 0, tradeableCount: 0 },
    });

    const ctx = await startInventoryApp(service);
    try {
      const res = await fetch(`${ctx.url}/api/inventory/${VALID_STEAM_ID}`);
      // 08 §2.3 money-safety core: "read, and the item is absent" is evidence
      // and answers 200/PUBLIC; "could not read" answers 503/UNAVAILABLE. A
      // consumer must never confuse the two, on either channel.
      expect(res.status).toBe(200);
      const body = (await res.json()) as { visibility: string; totalCount: number };
      expect(body.visibility).toBe('PUBLIC');
      expect(body.totalCount).toBe(0);
    } finally {
      await ctx.close();
    }
  });

  it('rejects an invalid SteamID64 with 400 without calling the service', async () => {
    const getInventory = vi.fn();
    const service = { getInventory, invalidate: vi.fn() } as unknown as InventoryService;

    const ctx = await startInventoryApp(service);
    try {
      const res = await fetch(`${ctx.url}/api/inventory/not-a-steam-id`);
      expect(res.status).toBe(400);
      expect(getInventory).not.toHaveBeenCalled();
    } finally {
      await ctx.close();
    }
  });

  it('returns 503 when InventoryService is not initialized', async () => {
    const app = express();
    app.use(express.json());
    app.use(correlationMiddleware);
    app.use(presentKey, buildRouter({ internalKey: TEST_INTERNAL_KEY }));
    const server = await new Promise<import('http').Server>((resolve) => {
      const s = app.listen(0, () => resolve(s));
    });
    try {
      const port = (server.address() as AddressInfo).port;
      const res = await fetch(`http://127.0.0.1:${port}/api/inventory/${VALID_STEAM_ID}`);
      expect(res.status).toBe(503);
    } finally {
      await new Promise<void>((resolve) => server.close(() => resolve()));
    }
  });
});

describe('GET /api/inventory/:steamId?refresh (T120 — 08 §2.3)', () => {
  it.each([
    ['refresh=true', true],
    ['refresh=TRUE', true],
    ['refresh=1', true],
    ['refresh=false', false],
    ['refresh=0', false],
  ])('maps ?%s to refresh=%s', async (query, expected) => {
    const { service, getInventory } = inventoryServiceReturning({
      visibility: 'PUBLIC',
      inventory: INVENTORY_PAYLOAD,
    });

    const ctx = await startInventoryApp(service);
    try {
      const res = await fetch(`${ctx.url}/api/inventory/${VALID_STEAM_ID}?${query}`);
      expect(res.status).toBe(200);
      expect(getInventory).toHaveBeenCalledWith(VALID_STEAM_ID, { refresh: expected });
    } finally {
      await ctx.close();
    }
  });

  it.each([['refresh=yes'], ['refresh='], ['refresh=2'], ['refresh=true&refresh=false']])(
    'rejects ?%s with 400 without calling the service',
    async (query) => {
      const { service, getInventory } = inventoryServiceReturning({
        visibility: 'PUBLIC',
        inventory: INVENTORY_PAYLOAD,
      });

      const ctx = await startInventoryApp(service);
      try {
        const res = await fetch(`${ctx.url}/api/inventory/${VALID_STEAM_ID}?${query}`);
        // An unrecognized value fails loud rather than defaulting to the cached
        // read: a delivery-verification caller that silently receives
        // two-minute-old data is the exact failure 08 §2.3 added the flag for.
        expect(res.status).toBe(400);
        const body = (await res.json()) as { error: string };
        expect(body.error).toMatch(/refresh/);
        expect(getInventory).not.toHaveBeenCalled();
      } finally {
        await ctx.close();
      }
    },
  );

  it('bypasses the cache end-to-end against a real InventoryService', async () => {
    // Route + service wired together (no service double): proves the query
    // parameter actually reaches the cache decision rather than only the mock.
    const cache = new InMemoryInventoryCache();
    let calls = 0;
    const fetcher: InventoryFetcher = {
      async fetch() {
        calls += 1;
        return { items: [] as never, totalInventoryCount: 0 };
      },
    };
    const service = new InventoryService(fetcher, cache);

    const ctx = await startInventoryApp(service);
    try {
      await fetch(`${ctx.url}/api/inventory/${VALID_STEAM_ID}`);
      await fetch(`${ctx.url}/api/inventory/${VALID_STEAM_ID}`);
      expect(calls).toBe(1);

      await fetch(`${ctx.url}/api/inventory/${VALID_STEAM_ID}?refresh=true`);
      expect(calls).toBe(2);
    } finally {
      await ctx.close();
    }
  });
});

describe('DELETE /api/inventory/:steamId/cache (T67)', () => {
  it('invokes the service and returns 204', async () => {
    const invalidate = vi.fn().mockResolvedValue(undefined);
    const service = { invalidate, getInventory: vi.fn() } as unknown as InventoryService;

    const ctx = await startInventoryApp(service);
    try {
      const res = await fetch(`${ctx.url}/api/inventory/${VALID_STEAM_ID}/cache`, {
        method: 'DELETE',
      });
      expect(res.status).toBe(204);
      expect(invalidate).toHaveBeenCalledWith(VALID_STEAM_ID);
    } finally {
      await ctx.close();
    }
  });

  it('rejects an invalid SteamID64 with 400', async () => {
    const invalidate = vi.fn();
    const service = { invalidate, getInventory: vi.fn() } as unknown as InventoryService;

    const ctx = await startInventoryApp(service);
    try {
      const res = await fetch(`${ctx.url}/api/inventory/abc/cache`, { method: 'DELETE' });
      expect(res.status).toBe(400);
      expect(invalidate).not.toHaveBeenCalled();
    } finally {
      await ctx.close();
    }
  });
});

// ---------------------------------------------------------------------------
// WP6 — GET /api/trade-hold/:steamId (08 §2.2 trade-hold / MA check)
// ---------------------------------------------------------------------------

async function startTradeHoldApp(
  service: TradeHoldService,
): Promise<{ url: string; close: () => Promise<void> }> {
  const app = express();
  app.use(express.json());
  app.use(correlationMiddleware);
  app.use(presentKey, buildRouter({ internalKey: TEST_INTERNAL_KEY, tradeHoldService: service }));
  const server = await new Promise<import('http').Server>((resolve) => {
    const s = app.listen(0, () => resolve(s));
  });
  const port = (server.address() as AddressInfo).port;
  return {
    url: `http://127.0.0.1:${port}`,
    close: () => new Promise((resolve) => server.close(() => resolve())),
  };
}

describe('GET /api/trade-hold/:steamId (WP6)', () => {
  it('returns the trade-hold result on success', async () => {
    const getTradeHold = vi.fn().mockResolvedValue({ active: true, escrowEndDurationSeconds: 0 });
    const service = { getTradeHold } as unknown as TradeHoldService;

    const ctx = await startTradeHoldApp(service);
    try {
      const res = await fetch(`${ctx.url}/api/trade-hold/${VALID_STEAM_ID}?accessToken=tok123`);
      expect(res.status).toBe(200);
      expect(await res.json()).toEqual({ active: true, escrowEndDurationSeconds: 0 });
      expect(getTradeHold).toHaveBeenCalledWith(VALID_STEAM_ID, 'tok123');
    } finally {
      await ctx.close();
    }
  });

  it('rejects an invalid SteamID64 with 400 without calling the service', async () => {
    const getTradeHold = vi.fn();
    const service = { getTradeHold } as unknown as TradeHoldService;

    const ctx = await startTradeHoldApp(service);
    try {
      const res = await fetch(`${ctx.url}/api/trade-hold/not-a-steam-id?accessToken=tok123`);
      expect(res.status).toBe(400);
      expect(getTradeHold).not.toHaveBeenCalled();
    } finally {
      await ctx.close();
    }
  });

  it('rejects a missing accessToken with 400 without calling the service', async () => {
    const getTradeHold = vi.fn();
    const service = { getTradeHold } as unknown as TradeHoldService;

    const ctx = await startTradeHoldApp(service);
    try {
      const res = await fetch(`${ctx.url}/api/trade-hold/${VALID_STEAM_ID}`);
      expect(res.status).toBe(400);
      const body = (await res.json()) as { error: string };
      expect(body.error).toMatch(/accessToken/);
      expect(getTradeHold).not.toHaveBeenCalled();
    } finally {
      await ctx.close();
    }
  });

  it('returns 503 STEAM_API_KEY_MISSING when the key is not configured', async () => {
    const getTradeHold = vi.fn().mockRejectedValue(new SteamApiKeyMissingError());
    const service = { getTradeHold } as unknown as TradeHoldService;

    const ctx = await startTradeHoldApp(service);
    try {
      const res = await fetch(`${ctx.url}/api/trade-hold/${VALID_STEAM_ID}?accessToken=tok123`);
      expect(res.status).toBe(503);
      const body = (await res.json()) as { code: string };
      expect(body.code).toBe('STEAM_API_KEY_MISSING');
    } finally {
      await ctx.close();
    }
  });

  it('returns 503 on a Steam upstream failure', async () => {
    const getTradeHold = vi.fn().mockRejectedValue(new SteamApiError('upstream', 429));
    const service = { getTradeHold } as unknown as TradeHoldService;

    const ctx = await startTradeHoldApp(service);
    try {
      const res = await fetch(`${ctx.url}/api/trade-hold/${VALID_STEAM_ID}?accessToken=tok123`);
      expect(res.status).toBe(503);
      const body = (await res.json()) as { code: string };
      expect(body.code).toBe('STEAM_API_ERROR');
    } finally {
      await ctx.close();
    }
  });

  it('returns 503 when TradeHoldService is not initialized', async () => {
    const app = express();
    app.use(express.json());
    app.use(correlationMiddleware);
    app.use(presentKey, buildRouter({ internalKey: TEST_INTERNAL_KEY }));
    const server = await new Promise<import('http').Server>((resolve) => {
      const s = app.listen(0, () => resolve(s));
    });
    try {
      const port = (server.address() as AddressInfo).port;
      const res = await fetch(
        `http://127.0.0.1:${port}/api/trade-hold/${VALID_STEAM_ID}?accessToken=tok123`,
      );
      expect(res.status).toBe(503);
    } finally {
      await new Promise<void>((resolve) => server.close(() => resolve()));
    }
  });
});

// ---------------------------------------------------------------------------
// 08 §2.2a — GET /api/account-limited/:steamId (limited-account check)
// ---------------------------------------------------------------------------

async function startLimitedAccountApp(
  service: LimitedAccountService,
): Promise<{ url: string; close: () => Promise<void> }> {
  const app = express();
  app.use(express.json());
  app.use(correlationMiddleware);
  app.use(
    presentKey,
    buildRouter({ internalKey: TEST_INTERNAL_KEY, limitedAccountService: service }),
  );
  const server = await new Promise<import('http').Server>((resolve) => {
    const s = app.listen(0, () => resolve(s));
  });
  const port = (server.address() as AddressInfo).port;
  return {
    url: `http://127.0.0.1:${port}`,
    close: () => new Promise((resolve) => server.close(() => resolve())),
  };
}

describe('GET /api/account-limited/:steamId (08 §2.2a)', () => {
  it('returns the limited-account result on success', async () => {
    const isLimited = vi.fn().mockResolvedValue({ limited: true, samples: 1, source: 'live' });
    const service = { isLimited } as unknown as LimitedAccountService;

    const ctx = await startLimitedAccountApp(service);
    try {
      const res = await fetch(`${ctx.url}/api/account-limited/${VALID_STEAM_ID}`);
      expect(res.status).toBe(200);
      expect(await res.json()).toEqual({ limited: true, samples: 1, source: 'live' });
      expect(isLimited).toHaveBeenCalledWith(VALID_STEAM_ID);
    } finally {
      await ctx.close();
    }
  });

  it('needs no accessToken — the seller-side gate holds none', async () => {
    const isLimited = vi.fn().mockResolvedValue({ limited: false, samples: 3, source: 'live' });
    const service = { isLimited } as unknown as LimitedAccountService;

    const ctx = await startLimitedAccountApp(service);
    try {
      const res = await fetch(`${ctx.url}/api/account-limited/${VALID_STEAM_ID}`);
      expect(res.status).toBe(200);
      expect(isLimited).toHaveBeenCalledTimes(1);
    } finally {
      await ctx.close();
    }
  });

  it('rejects an invalid SteamID64 with 400 without calling the service', async () => {
    const isLimited = vi.fn();
    const service = { isLimited } as unknown as LimitedAccountService;

    const ctx = await startLimitedAccountApp(service);
    try {
      const res = await fetch(`${ctx.url}/api/account-limited/not-a-steam-id`);
      expect(res.status).toBe(400);
      expect(isLimited).not.toHaveBeenCalled();
    } finally {
      await ctx.close();
    }
  });

  it('maps an unreadable profile to 503 STEAM_PROFILE_UNREADABLE (fail-closed)', async () => {
    const isLimited = vi
      .fn()
      .mockRejectedValue(new SteamProfileUnreadableError('no field', 'html'));
    const service = { isLimited } as unknown as LimitedAccountService;

    const ctx = await startLimitedAccountApp(service);
    try {
      const res = await fetch(`${ctx.url}/api/account-limited/${VALID_STEAM_ID}`);
      expect(res.status).toBe(503);
      const body = (await res.json()) as { code: string };
      expect(body.code).toBe('STEAM_PROFILE_UNREADABLE');
    } finally {
      await ctx.close();
    }
  });

  it('returns 503 when LimitedAccountService is not initialized', async () => {
    const app = express();
    app.use(express.json());
    app.use(correlationMiddleware);
    app.use(presentKey, buildRouter({ internalKey: TEST_INTERNAL_KEY }));
    const server = await new Promise<import('http').Server>((resolve) => {
      const s = app.listen(0, () => resolve(s));
    });
    try {
      const port = (server.address() as AddressInfo).port;
      const res = await fetch(`http://127.0.0.1:${port}/api/account-limited/${VALID_STEAM_ID}`);
      expect(res.status).toBe(503);
    } finally {
      await new Promise<void>((resolve) => server.close(() => resolve()));
    }
  });

  it('DELETE .../cache invalidates and returns 204', async () => {
    const invalidate = vi.fn();
    const service = { invalidate, isLimited: vi.fn() } as unknown as LimitedAccountService;

    const ctx = await startLimitedAccountApp(service);
    try {
      const res = await fetch(`${ctx.url}/api/account-limited/${VALID_STEAM_ID}/cache`, {
        method: 'DELETE',
      });
      expect(res.status).toBe(204);
      expect(invalidate).toHaveBeenCalledWith(VALID_STEAM_ID);
    } finally {
      await ctx.close();
    }
  });
});

// ---------------------------------------------------------------------------
// T133 — the surface is READ-ONLY
// ---------------------------------------------------------------------------

/**
 * Pins what this sidecar does NOT serve any more. Asserted as live 404s rather
 * than by reading routes.ts, because a 404 is what a stale caller actually
 * receives — a source grep would still pass if the route came back under a
 * different spelling.
 *
 * The two webhook publishers behind `/trade-offers/send` were also the last
 * things emitting `/api/v1/webhooks/steam/*`, which is why
 * `SidecarWebhookRouteContractTests.RetiredWithBotCustodyLayer` could go empty
 * in the same task.
 */
describe('retired custody surface (T133)', () => {
  const RETIRED: ReadonlyArray<{ method: string; path: string }> = [
    { method: 'POST', path: '/api/trade-offers/send' },
    { method: 'GET', path: '/api/trade-offers/123/status' },
    { method: 'GET', path: '/api/bots/status' },
  ];

  it.each(RETIRED)('$method $path is not served', async ({ method, path }) => {
    const app = express();
    app.use(express.json());
    app.use(correlationMiddleware);
    app.use(presentKey, buildRouter({ internalKey: TEST_INTERNAL_KEY }));
    const server = await new Promise<import('http').Server>((resolve) => {
      const s = app.listen(0, () => resolve(s));
    });
    try {
      const port = (server.address() as AddressInfo).port;
      const res = await fetch(`http://127.0.0.1:${port}${path}`, {
        method,
        headers: method === 'POST' ? { 'Content-Type': 'application/json' } : undefined,
        body: method === 'POST' ? '{}' : undefined,
      });
      expect(res.status).toBe(404);
    } finally {
      await new Promise<void>((resolve) => server.close(() => resolve()));
    }
  });

  it('still serves the read-only routes and /health', async () => {
    resetHealthCacheForTests();
    const app = express();
    app.use(express.json());
    app.use(correlationMiddleware);
    app.use(
      presentKey,
      buildRouter({
        internalKey: TEST_INTERNAL_KEY,
        // WP5 — stub the outbound probe. /health now really reaches Steam, and a
        // unit test must not: it would be slow, flaky, and would report the
        // network rather than the route.
        health: { fetchImpl: () => Promise.resolve({ ok: true, status: 200 }) },
      }),
    );
    const server = await new Promise<import('http').Server>((resolve) => {
      const s = app.listen(0, () => resolve(s));
    });
    try {
      const port = (server.address() as AddressInfo).port;
      const base = `http://127.0.0.1:${port}`;

      // 503 (dependency absent), NOT 404 — the routes exist.
      expect((await fetch(`${base}/api/inventory/${VALID_STEAM_ID}`)).status).toBe(503);
      expect((await fetch(`${base}/api/trade-hold/${VALID_STEAM_ID}?accessToken=tok`)).status).toBe(
        503,
      );
      expect((await fetch(`${base}/api/account-limited/${VALID_STEAM_ID}`)).status).toBe(503);

      // /health is healthy WITHOUT any Steam credential — the point of T133.
      const health = await fetch(`${base}/health`);
      expect(health.status).toBe(200);
      const body = (await health.json()) as {
        status: string;
        checks: Array<{ name: string }>;
      };
      expect(body.status).toBe('healthy');
      expect(body.checks.map((c) => c.name)).not.toContain('bot-session');
    } finally {
      await new Promise<void>((resolve) => server.close(() => resolve()));
    }
  });
});

// ---------------------------------------------------------------------------
// T161 — the internal key guards every /api route (05 §3.4, fail closed)
// ---------------------------------------------------------------------------

describe('internal key on the built router (T161)', () => {
  async function startBareApp(): Promise<{ url: string; close: () => Promise<void> }> {
    resetHealthCacheForTests();
    const app = express();
    app.use(express.json());
    app.use(correlationMiddleware);
    // No presentKey here: requests carry only what the test sends.
    app.use(
      buildRouter({
        internalKey: TEST_INTERNAL_KEY,
        health: { fetchImpl: () => Promise.resolve({ ok: true, status: 200 }) },
      }),
    );
    const server = await new Promise<import('http').Server>((resolve) => {
      const s = app.listen(0, () => resolve(s));
    });
    const port = (server.address() as AddressInfo).port;
    return {
      url: `http://127.0.0.1:${port}`,
      close: () => new Promise((resolve) => server.close(() => resolve())),
    };
  }

  it.each([
    ['no header', undefined],
    ['a wrong key', 'wrong-key-'.padEnd(64, 'w')],
    ['a prefix of the key', TEST_INTERNAL_KEY.slice(0, 32)],
  ])('refuses /api with %s (401)', async (_label, key) => {
    const ctx = await startBareApp();
    try {
      for (const path of [
        `/api/inventory/${VALID_STEAM_ID}`,
        `/api/trade-hold/${VALID_STEAM_ID}?accessToken=tok`,
        `/api/account-limited/${VALID_STEAM_ID}`,
      ]) {
        const res = await fetch(`${ctx.url}${path}`, {
          headers: key === undefined ? undefined : { 'X-Internal-Key': key },
        });
        expect(res.status, path).toBe(401);
      }
    } finally {
      await ctx.close();
    }
  });

  it('lets the right key through to the route, and /health needs none', async () => {
    const ctx = await startBareApp();
    try {
      const res = await fetch(`${ctx.url}/api/inventory/${VALID_STEAM_ID}`, {
        headers: { 'X-Internal-Key': TEST_INTERNAL_KEY },
      });
      // 503 = the route ran (no inventory service wired), not 401.
      expect(res.status).toBe(503);
      expect((await fetch(`${ctx.url}/health`)).status).toBe(200);
    } finally {
      await ctx.close();
    }
  });

  it('cannot be built without a key', () => {
    expect(() => buildRouter({ internalKey: '' })).toThrow(/needs a key/);
  });
});
