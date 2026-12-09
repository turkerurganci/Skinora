import { beforeEach, describe, expect, it, vi } from 'vitest';
import express from 'express';
import type { AddressInfo } from 'net';

const requestLog = vi.hoisted(() => {
  const calls: unknown[] = [];
  const record =
    () =>
    (...args: unknown[]) => {
      calls.push(args);
    };
  return {
    calls,
    logger: { info: record(), warn: record(), error: record(), debug: record() },
  };
});

vi.mock('../logger.js', () => ({
  logger: requestLog.logger,
  loggerForRequest: () => ({ logger: requestLog.logger, correlationId: 'test-correlation-id' }),
}));

// The prom-client registry is process-wide and routes.test.ts already
// registers the real metrics in this fork; this suite does not need them.
vi.mock('../metrics.js', () => ({
  metricsHandler: (_req: unknown, res: { end: (s: string) => void }) => res.end(''),
}));

import { buildRouter } from './routes.js';
import { correlationMiddleware, maskSecretQuery } from './middleware.js';
import {
  PartnerInventoryFetcher,
  type PartnerInventoryReader,
  type PartnerInventoryResult,
} from '../platform/PartnerInventoryFetcher.js';
import type { PlatformHttpResponse } from '../platform/PlatformHttpClient.js';
import type { Logger } from '../logger.js';

/**
 * T172g — `GET /api/partner-inventory/:steamId?token=` (contract §1–§2, plan §7
 * "rota"): behind the internal key, SteamID64 + token format checks, 200 /
 * 422 / 503 by result, and the trade token in no log line or error body.
 */
const KEY = 'test-internal-key-'.padEnd(64, 'k');
const BUYER = '76561199053273410';
const TOKEN = 'AbC-12_x';

beforeEach(() => {
  requestLog.calls.length = 0;
});

async function serve(reader?: PartnerInventoryReader) {
  const app = express();
  app.use(correlationMiddleware);
  app.use(buildRouter({ internalKey: KEY, partnerInventoryReader: reader }));
  const server = await new Promise<import('http').Server>((resolve) => {
    const s = app.listen(0, () => resolve(s));
  });
  const port = (server.address() as AddressInfo).port;
  return {
    get: (path: string, key: string | null = KEY) =>
      fetch(`http://127.0.0.1:${port}${path}`, {
        headers: key === null ? {} : { 'X-Internal-Key': key },
      }),
    close: () => new Promise<void>((resolve) => server.close(() => resolve())),
  };
}

function readerReturning(result: PartnerInventoryResult) {
  const read = vi.fn(async () => result);
  return { reader: { read } as PartnerInventoryReader, read };
}

const READ: PartnerInventoryResult = {
  result: 'READ',
  contexts: [
    { contextId: 16, assets: [{ assetId: '54796879915', assetProperties: [] }] },
    { contextId: 2, assets: [] },
  ],
};

describe('GET /api/partner-inventory/:steamId (T172g)', () => {
  it('requires the internal key', async () => {
    const { reader, read } = readerReturning(READ);
    const s = await serve(reader);
    try {
      expect((await s.get(`/api/partner-inventory/${BUYER}?token=${TOKEN}`, null)).status).toBe(
        401,
      );
      expect(
        (await s.get(`/api/partner-inventory/${BUYER}?token=${TOKEN}`, 'w'.repeat(64))).status,
      ).toBe(401);
      expect(read).not.toHaveBeenCalled();
    } finally {
      await s.close();
    }
  });

  it('200 + READ with both contexts', async () => {
    const { reader, read } = readerReturning(READ);
    const s = await serve(reader);
    try {
      const res = await s.get(`/api/partner-inventory/${BUYER}?token=${TOKEN}`);
      expect(res.status).toBe(200);
      expect(await res.json()).toEqual(READ);
      expect(read).toHaveBeenCalledWith(BUYER, TOKEN);
    } finally {
      await s.close();
    }
  });

  it('422 + INVALID_LINK', async () => {
    const { reader } = readerReturning({
      result: 'INVALID_LINK',
      code: 'TRADE_LINK_INVALID',
      error: 'x',
    });
    const s = await serve(reader);
    try {
      const res = await s.get(`/api/partner-inventory/${BUYER}?token=${TOKEN}`);
      expect(res.status).toBe(422);
      expect(await res.json()).toEqual({
        result: 'INVALID_LINK',
        code: 'TRADE_LINK_INVALID',
        error: 'x',
      });
    } finally {
      await s.close();
    }
  });

  it.each([
    'STEAM_UNAVAILABLE',
    'RATE_LIMITED',
    'PLATFORM_SESSION_DOWN',
    'PLATFORM_SESSION_NOT_CONFIGURED',
  ] as const)('503 + UNREADABLE %s', async (code) => {
    const { reader } = readerReturning({ result: 'UNREADABLE', code, error: 'x' });
    const s = await serve(reader);
    try {
      const res = await s.get(`/api/partner-inventory/${BUYER}?token=${TOKEN}`);
      expect(res.status).toBe(503);
      expect(await res.json()).toEqual({ result: 'UNREADABLE', code, error: 'x' });
    } finally {
      await s.close();
    }
  });

  it('no reader wired → 503 PLATFORM_SESSION_NOT_CONFIGURED', async () => {
    const s = await serve(undefined);
    try {
      const res = await s.get(`/api/partner-inventory/${BUYER}?token=${TOKEN}`);
      expect(res.status).toBe(503);
      expect(await res.json()).toMatchObject({
        result: 'UNREADABLE',
        code: 'PLATFORM_SESSION_NOT_CONFIGURED',
      });
    } finally {
      await s.close();
    }
  });

  it.each([
    ['a bad SteamID', `/api/partner-inventory/123?token=${TOKEN}`],
    ['no token', `/api/partner-inventory/${BUYER}`],
    ['an empty token', `/api/partner-inventory/${BUYER}?token=`],
    ['a 21-character token', `/api/partner-inventory/${BUYER}?token=${'a'.repeat(21)}`],
    ['a token with a bad character', `/api/partner-inventory/${BUYER}?token=ab%2Bcd`],
    ['two tokens', `/api/partner-inventory/${BUYER}?token=a&token=b`],
  ])('400 for %s, the reader not called', async (_label, path) => {
    const { reader, read } = readerReturning(READ);
    const s = await serve(reader);
    try {
      const res = await s.get(path);
      expect(res.status).toBe(400);
      expect(read).not.toHaveBeenCalled();
    } finally {
      await s.close();
    }
  });

  it('a thrown reader (programming error) → 500, read as unreadable by the backend', async () => {
    const s = await serve({
      read: async () => {
        throw new Error(`boom ${TOKEN}`);
      },
    });
    try {
      const res = await s.get(`/api/partner-inventory/${BUYER}?token=${TOKEN}`);
      expect(res.status).toBe(500);
      const body = await res.text();
      expect(body).not.toContain(TOKEN);
      expect(JSON.stringify(requestLog.calls)).not.toContain(TOKEN);
    } finally {
      await s.close();
    }
  });

  it('the trade token reaches no log line and no error body (real fetcher, every outcome)', async () => {
    const fetcherLogs: unknown[] = [];
    const log = {
      info: (...a: unknown[]) => fetcherLogs.push(a),
      warn: (...a: unknown[]) => fetcherLogs.push(a),
      error: (...a: unknown[]) => fetcherLogs.push(a),
      debug: () => {},
    } as unknown as Logger;
    const answers: PlatformHttpResponse[] = [
      { status: 429, location: null, contentType: 'application/json', body: '{}' },
      {
        status: 200,
        location: null,
        contentType: 'text/html',
        body: 'Trade Offers can only be sent to friends.',
      },
      { status: 502, location: null, contentType: 'text/html', body: 'bad gateway' },
    ];
    const fetcher = new PartnerInventoryFetcher({
      session: {
        state: 'up',
        cookies: () => ({ sessionId: 'aabbccddeeff001122334455', steamLoginSecure: 'x' }),
        refreshAfterRejection: async () => false,
        recordRejectedAfterRefresh: () => {},
        recordPageAccepted: () => {},
      },
      queue: { run: (fn) => fn(), recordRateLimited: () => {}, recordAccepted: () => {} },
      http: { request: async () => answers.shift()! },
      log,
    });
    const s = await serve(fetcher);
    try {
      const bodies: string[] = [];
      for (let i = 0; i < 3; i++) {
        const res = await s.get(`/api/partner-inventory/${BUYER}?token=${TOKEN}`);
        bodies.push(await res.text());
      }
      const everything = JSON.stringify([requestLog.calls, fetcherLogs, bodies]);
      expect(requestLog.calls.length).toBeGreaterThan(0);
      expect(fetcherLogs.length).toBe(3);
      expect(everything).not.toContain(TOKEN);
      expect(everything).toContain('token=***');
    } finally {
      await s.close();
    }
  });
});

describe('maskSecretQuery (T172g)', () => {
  it.each([
    ['/api/partner-inventory/1?token=abc', '/api/partner-inventory/1?token=***'],
    ['/api/x?a=1&token=abc&b=2', '/api/x?a=1&token=***&b=2'],
    ['/api/trade-hold/1?accessToken=abc', '/api/trade-hold/1?accessToken=***'],
    ['/api/x?TOKEN=abc', '/api/x?TOKEN=***'],
    ['/api/x?mytoken=abc', '/api/x?mytoken=abc'],
    ['/health', '/health'],
  ])('%s → %s', (input, expected) => {
    expect(maskSecretQuery(input)).toBe(expected);
  });
});
