import express from 'express';
import type { AddressInfo } from 'node:net';
import { afterEach, describe, expect, it } from 'vitest';
import { healthCheckFactory, resetHealthCacheForTests } from './HealthController.js';

/**
 * WP5 (`SidecarHealthChecksArePlacebo`) — `/health` used to answer a hardcoded
 * `healthy`. It now probes Steam, which matters because `PlatformHealthProbeJob`
 * freezes active transaction timeouts on this signal's degraded edge (02 §3.3):
 * a constant `healthy` meant the outage could never be detected and the freeze
 * could never fire.
 */
async function serve(
  fetchImpl: (
    url: string,
    init?: { signal?: AbortSignal; headers?: Record<string, string> },
  ) => Promise<{ ok: boolean; status: number }>,
  communityHealth?: { isUnhealthy(): boolean },
) {
  const app = express();
  app.get('/health', healthCheckFactory({ fetchImpl, communityHealth }));
  const server = await new Promise<import('http').Server>((resolve) => {
    const s = app.listen(0, () => resolve(s));
  });
  const port = (server.address() as AddressInfo).port;
  return {
    url: `http://127.0.0.1:${port}/health`,
    close: () => new Promise<void>((resolve) => server.close(() => resolve())),
  };
}

describe('steam sidecar /health', () => {
  afterEach(() => resetHealthCacheForTests());

  it('reports healthy with 200 when Steam answers', async () => {
    const s = await serve(() => Promise.resolve({ ok: true, status: 200 }));
    try {
      const res = await fetch(s.url);
      expect(res.status).toBe(200);
      const body = (await res.json()) as { status: string; checks: Array<{ name: string }> };
      expect(body.status).toBe('healthy');
      expect(body.checks.map((c) => c.name)).toContain('steam-api');
    } finally {
      await s.close();
    }
  });

  it('T172q: the Steam probe carries Accept-Language: en-US', async () => {
    const seen: { url: string; headers?: Record<string, string> }[] = [];
    const s = await serve((url, init) => {
      seen.push({ url, headers: init?.headers });
      return Promise.resolve({ ok: true, status: 200 });
    });
    try {
      await fetch(s.url);
      expect(seen).toHaveLength(1);
      expect(seen[0].url).toBe('https://api.steampowered.com/ISteamWebAPIUtil/GetServerInfo/v1/');
      expect(seen[0].headers).toEqual({ 'Accept-Language': 'en-US' });
    } finally {
      await s.close();
    }
  });

  it('reports unhealthy with 503 when Steam is unreachable', async () => {
    // The case the whole change exists for — before WP5 this still answered 200
    // healthy and the platform never learned Steam was down.
    const s = await serve(() => Promise.reject(new Error('ENOTFOUND')));
    try {
      const res = await fetch(s.url);
      expect(res.status).toBe(503);
      const body = (await res.json()) as {
        status: string;
        checks: Array<{ name: string; status: string; message?: string }>;
      };
      expect(body.status).toBe('unhealthy');
      expect(body.checks[0].status).toBe('unhealthy');
      expect(body.checks[0].message).toContain('ENOTFOUND');
    } finally {
      await s.close();
    }
  });

  it('reports unhealthy when Steam answers with an error status', async () => {
    const s = await serve(() => Promise.resolve({ ok: false, status: 503 }));
    try {
      const res = await fetch(s.url);
      expect(res.status).toBe(503);
      const body = (await res.json()) as { checks: Array<{ message?: string }> };
      expect(body.checks[0].message).toContain('503');
    } finally {
      await s.close();
    }
  });

  it('does not report configuration gaps as health', async () => {
    // Liveness only, on purpose. A missing STEAM_API_KEY is a steady state of a
    // supported deployment; reporting it here would leave the sidecar
    // permanently non-healthy and — after WP1 — every Steam-bound timeout
    // frozen forever. That is the trap T133 removed with the bot-session check.
    const s = await serve(() => Promise.resolve({ ok: true, status: 200 }));
    try {
      const body = (await (await fetch(s.url)).json()) as { checks: Array<{ name: string }> };
      const names = body.checks.map((c) => c.name);
      expect(names).toEqual(['steam-api']);
      expect(names).not.toContain('steam-api-key');
      expect(names).not.toContain('bot-session');
    } finally {
      await s.close();
    }
  });

  it('caches the probe so a polling loop does not become its own load source', async () => {
    let calls = 0;
    const s = await serve(() => {
      calls++;
      return Promise.resolve({ ok: true, status: 200 });
    });
    try {
      await fetch(s.url);
      await fetch(s.url);
      await fetch(s.url);
      expect(calls).toBe(1);
    } finally {
      await s.close();
    }
  });

  // --- 08 §2.2a — Steam Community, ikinci ve bağımsız arıza yüzeyi ---

  it('community sağlığı verilmezse kontrol HİÇ raporlanmaz — bilmediğini iddia etmez', async () => {
    const s = await serve(() => Promise.resolve({ ok: true, status: 200 }));
    try {
      const body = (await (await fetch(s.url)).json()) as { checks: Array<{ name: string }> };
      expect(body.checks.map((c) => c.name)).not.toContain('steam-community');
    } finally {
      await s.close();
    }
  });

  it('Web API ayakta ama community çökmüşse SAĞLIKSIZ döner', async () => {
    // Bu turun açtığı açık: 08 §2.2a kapısı community'ye bağlı, ama /health
    // yalnız Web API'ye bakıyordu. O hâliyle community kesintisinde kapı her
    // işlemi reddederken PlatformHealthProbeJob timeout'ları dondurmuyordu.
    const s = await serve(() => Promise.resolve({ ok: true, status: 200 }), {
      isUnhealthy: () => true,
    });
    try {
      const res = await fetch(s.url);
      expect(res.status).toBe(503);
      const body = (await res.json()) as {
        status: string;
        checks: Array<{ name: string; status: string }>;
      };
      expect(body.status).toBe('unhealthy');
      const community = body.checks.find((c) => c.name === 'steam-community');
      expect(community?.status).toBe('unhealthy');
    } finally {
      await s.close();
    }
  });

  it('community sağlıklıyken genel durum sağlıklı kalır', async () => {
    const s = await serve(() => Promise.resolve({ ok: true, status: 200 }), {
      isUnhealthy: () => false,
    });
    try {
      const res = await fetch(s.url);
      expect(res.status).toBe(200);
      const body = (await res.json()) as { status: string; checks: Array<{ name: string }> };
      expect(body.status).toBe('healthy');
      expect(body.checks.map((c) => c.name)).toContain('steam-community');
    } finally {
      await s.close();
    }
  });
});

/**
 * T172g — `steam-platform-session` (plan §1, contract §4): healthy or degraded,
 * NEVER unhealthy — an unhealthy /health is a 503, which the backend reads as a
 * Steam outage and uses to freeze every transaction timeout.
 */
describe('steam sidecar /health — platform session (T172g)', () => {
  afterEach(() => resetHealthCacheForTests());

  async function servePlatform(session: {
    healthCheck(): { status: 'healthy' | 'degraded'; message: string };
  }) {
    const app = express();
    app.get(
      '/health',
      healthCheckFactory({
        fetchImpl: () => Promise.resolve({ ok: true, status: 200 }),
        communityHealth: { isUnhealthy: () => false },
        platformSession: session,
      }),
    );
    const server = await new Promise<import('http').Server>((resolve) => {
      const s = app.listen(0, () => resolve(s));
    });
    const port = (server.address() as AddressInfo).port;
    return {
      url: `http://127.0.0.1:${port}/health`,
      close: () => new Promise<void>((resolve) => server.close(() => resolve())),
    };
  }

  type Body = { status: string; checks: Array<{ name: string; status: string; message: string }> };

  it('session down → 200 + degraded (never 503)', async () => {
    const s = await servePlatform({
      healthCheck: () => ({ status: 'degraded', message: 'platform session down: x' }),
    });
    try {
      const res = await fetch(s.url);
      expect(res.status).toBe(200);
      const body = (await res.json()) as Body;
      expect(body.status).toBe('degraded');
      expect(body.checks.find((c) => c.name === 'steam-platform-session')).toEqual({
        name: 'steam-platform-session',
        status: 'degraded',
        message: 'platform session down: x',
      });
    } finally {
      await s.close();
    }
  });

  it('session up → healthy', async () => {
    const s = await servePlatform({
      healthCheck: () => ({ status: 'healthy', message: 'platform session up' }),
    });
    try {
      const res = await fetch(s.url);
      expect(res.status).toBe(200);
      expect(((await res.json()) as Body).status).toBe('healthy');
    } finally {
      await s.close();
    }
  });

  it('a session that claims "unhealthy" is clamped to degraded — still 200', async () => {
    const s = await servePlatform({
      healthCheck: () =>
        ({ status: 'unhealthy', message: 'x' }) as unknown as {
          status: 'healthy' | 'degraded';
          message: string;
        },
    });
    try {
      const res = await fetch(s.url);
      expect(res.status).toBe(200);
      const body = (await res.json()) as Body;
      expect(body.status).toBe('degraded');
      expect(body.checks.find((c) => c.name === 'steam-platform-session')?.status).toBe('degraded');
    } finally {
      await s.close();
    }
  });

  it('with the real session: not configured and down are 200 + degraded', async () => {
    const { PlatformSession } = await import('../platform/PlatformSession.js');
    for (const session of [
      new PlatformSession({ refreshToken: null, refreshTokenExpiresAt: null }),
      new PlatformSession({
        refreshToken: null,
        refreshTokenExpiresAt: null,
        invalidReason: 'CREDENTIAL_INVALID',
      }),
    ]) {
      const s = await servePlatform(session);
      try {
        const res = await fetch(s.url);
        expect(res.status).toBe(200);
        expect(((await res.json()) as Body).status).toBe('degraded');
      } finally {
        await s.close();
      }
    }
  });
});
