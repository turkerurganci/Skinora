import { spawn } from 'node:child_process';
import { existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { createServer } from 'node:net';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { afterAll, describe, expect, it } from 'vitest';

/**
 * T161 — the entry point, started the way production starts it (environment
 * only), must refuse to start without its internal key (05 §3.4).
 *
 * <para>
 * Before T161 an empty INTERNAL_KEY made the auth middleware skip the check
 * ("dev mode"), so a container started without it answered every /api route —
 * inventories, trade-hold probes, limited-account checks — to whoever reached
 * its port. Unit tests build the router with a key in hand; this file checks
 * the one place that decides whether the process listens at all.
 * </para>
 */
const SIDECAR_ROOT = resolve(__dirname, '../..');
const TSX_CLI = resolve(SIDECAR_ROOT, 'node_modules/tsx/dist/cli.mjs');
const LISTENING = 'Steam sidecar listening';
/** T171a — production reads the key only from its Docker secret file. */
const FILE_KEY = 'test-file-internal-key-'.padEnd(64, 'f');
const dir = mkdtempSync(join(tmpdir(), 'steam-secrets-'));
const files = {
  key: join(dir, 'steam_sidecar_internal_key'),
  short: join(dir, 'short'),
  directory: join(dir, 'made-by-docker'),
  none: join(dir, 'none'),
  steamApiKey: join(dir, 'steam_api_key'),
  redisPassword: join(dir, 'redis_password'),
  blank: join(dir, 'blank'),
  fakeSteamPreload: join(dir, 'fake-steam-webapi.mjs'),
};
/** T171b — the Steam Web API key and the Redis password come from files too. */
const STEAM_KEY = 'TESTSTEAMKEY'.padEnd(32, '7');
const REDIS_PASSWORD = 'test-redis-password-'.padEnd(40, 'r');
writeFileSync(files.key, FILE_KEY);
writeFileSync(files.steamApiKey, STEAM_KEY + '\n');
writeFileSync(files.redisPassword, REDIS_PASSWORD + '\n');
writeFileSync(files.short, 'test-short-key');
writeFileSync(files.blank, '\n');
// Loaded with --import into the service (NODE_OPTIONS): answers Steam Web API
// calls itself and records the x-webapi-key header to FAKE_STEAM_RECORD.
writeFileSync(
  files.fakeSteamPreload,
  [
    "import { appendFileSync } from 'node:fs';",
    'const record = process.env.FAKE_STEAM_RECORD;',
    'const real = globalThis.fetch;',
    'globalThis.fetch = async (input, init) => {',
    "  const url = typeof input === 'string' ? input : String(input.url ?? input);",
    "  if (record && url.startsWith('https://api.steampowered.com/')) {",
    "    appendFileSync(record, (new Headers(init?.headers).get('x-webapi-key') ?? '') + '\\n');",
    "    return new Response('{}', { status: 503 });",
    '  }',
    '  return real(input, init);',
    '};',
    '',
  ].join('\n'),
);
mkdirSync(files.directory);
afterAll(() => rmSync(dir, { recursive: true, force: true }));

function freePort(): Promise<number> {
  return new Promise((done, fail) => {
    const server = createServer();
    server.once('error', fail);
    server.listen(0, '127.0.0.1', () => {
      const address = server.address();
      server.close(() => done(typeof address === 'object' && address ? address.port : 0));
    });
  });
}

interface Startup {
  line?: Record<string, unknown>;
  exitCode?: number | null;
  output: string;
  hookError?: unknown;
}

/**
 * Starts the entry point and resolves once it listens (or exits). `whileListening`
 * runs against the live process before it is stopped (S4-4 wiring checks).
 */
function start(
  env: Record<string, string>,
  whileListening?: () => Promise<void>,
): Promise<Startup> {
  return new Promise((done) => {
    const child = spawn(process.execPath, [TSX_CLI, 'src/index.ts'], {
      cwd: SIDECAR_ROOT,
      env: {
        ...Object.fromEntries(
          Object.entries(process.env).filter(([name]) => !name.startsWith('INTERNAL_KEY')),
        ),
        NODE_ENV: 'test',
        PORT: '0',
        LOKI_URL: 'http://127.0.0.1:9',
        REDIS_URL: '',
        STEAM_API_KEY: '',
        STEAM_API_KEY_FILE: files.none,
        REDIS_PASSWORD_FILE: files.none,
        INTERNAL_KEY: 'test-internal-key-'.padEnd(64, 'k'),
        // T172g — hermetic: no platform token unless a case sets one (a valid
        // token would make the process log in to Steam).
        STEAM_PLATFORM_REFRESH_TOKEN: '',
        STEAM_PLATFORM_REFRESH_TOKEN_FILE: files.none,
        STEAM_MARKET_REFRESH_TOKEN: '',
        STEAM_MARKET_REFRESH_TOKEN_FILE: files.none,
        ...env,
      },
    });
    let output = '';
    let settled = false;
    const finish = (result: Startup) => {
      if (settled) return;
      settled = true;
      clearTimeout(timer);
      child.kill();
      done(result);
    };
    const timer = setTimeout(() => finish({ output }), 20_000);
    let listening = false;
    child.stdout.on('data', (chunk: Buffer) => {
      output += chunk.toString();
      for (const raw of output.split('\n')) {
        if (!raw.includes(LISTENING)) continue;
        try {
          const line = JSON.parse(raw) as Record<string, unknown>;
          if (!whileListening) {
            finish({ line, output });
          } else if (!listening) {
            listening = true;
            void whileListening().then(
              () => finish({ line, output }),
              (err: unknown) => finish({ line, output, hookError: err }),
            );
          }
        } catch {
          // The line has not fully arrived yet.
        }
      }
    });
    child.stderr.on('data', (chunk: Buffer) => (output += chunk.toString()));
    child.on('close', (code) => finish({ exitCode: code, output }));
  });
}

describe('sidecar startup — the internal key is required (T161)', () => {
  it.each([
    ['unset', { INTERNAL_KEY: '' }, 'INTERNAL_KEY_MISSING'],
    ['blank', { INTERNAL_KEY: '   ' }, 'INTERNAL_KEY_MISSING'],
    [
      'shorter than 32 characters',
      { INTERNAL_KEY: 'test-short-'.padEnd(31, 'k') },
      'INTERNAL_KEY_TOO_SHORT',
    ],
  ])(
    'refuses to start when the key is %s',
    async (_label, env, code) => {
      const startup = await start(env);

      expect(startup.line, startup.output).toBeUndefined();
      // Exited on its own — a process still running at the timeout has no code.
      expect(startup.exitCode ?? 0).toBeGreaterThan(0);
      expect(startup.output).toContain(code);
    },
    30_000,
  );

  it('starts and listens with a key', async () => {
    const startup = await start({});

    expect(startup.line, startup.output).toBeDefined();
    expect(JSON.stringify(startup.line)).toContain(LISTENING);
  }, 30_000);
});

/**
 * T171a — production (NODE_ENV=production) reads the internal key only from
 * its Docker secret file (DEFERRED_BACKLOG `SharedSecretsInPlainEnv`).
 */
describe('sidecar startup — the internal key comes from its secret file in production (T171a)', () => {
  const production = { NODE_ENV: 'production', INTERNAL_KEY: '', INTERNAL_KEY_FILE: files.key };

  it('starts from the file and logs the source only', async () => {
    const startup = await start(production);

    expect(startup.line, startup.output).toBeDefined();
    expect(startup.output).toContain('"internalKeySource":"file"');
    expect(startup.output).not.toContain(FILE_KEY);
  }, 30_000);

  it.each([
    [
      'the key as a plain variable',
      { INTERNAL_KEY: 'test-env-key-'.padEnd(64, 'e') },
      'SHARED_SECRET_IN_ENV',
    ],
    ['no key file', { INTERNAL_KEY_FILE: files.none }, 'INTERNAL_KEY_MISSING'],
    ['a short key file', { INTERNAL_KEY_FILE: files.short }, 'INTERNAL_KEY_TOO_SHORT'],
    [
      'a directory where the file should be',
      { INTERNAL_KEY_FILE: files.directory },
      'SHARED_SECRET_UNREADABLE',
    ],
  ])(
    'refuses to start with %s',
    async (_label, env, code) => {
      const startup = await start({ ...production, ...env });

      expect(startup.line, startup.output).toBeUndefined();
      expect(startup.exitCode ?? 0).toBeGreaterThan(0);
      expect(startup.output).toContain(code);
      expect(startup.output).not.toContain(FILE_KEY);
      expect(startup.output).not.toContain('test-env-key-');
      expect(startup.output).not.toContain('test-short-key');
    },
    30_000,
  );
});

/**
 * T171b — the Steam Web API key and the Redis password (DEFERRED_BACKLOG
 * `ThirdPartyCredentialsInPlainEnv`): in production only from their Docker
 * secret files; the Redis URL carries no password; never echoed.
 */
describe('sidecar startup — provider credentials come from their secret files in production (T171b)', () => {
  const production = {
    NODE_ENV: 'production',
    INTERNAL_KEY: '',
    INTERNAL_KEY_FILE: files.key,
    STEAM_API_KEY_FILE: files.steamApiKey,
    REDIS_PASSWORD_FILE: files.redisPassword,
    // A closed port: the cache never connects, the process still listens.
    REDIS_URL: 'redis://127.0.0.1:9',
  };

  it('starts from the files and logs the sources only', async () => {
    const startup = await start(production);

    expect(startup.line, startup.output).toBeDefined();
    expect(startup.output).toContain('"steamApiKeySource":"file"');
    expect(startup.output).toContain('"redisPasswordSource":"file"');
    expect(startup.output).not.toContain(STEAM_KEY);
    expect(startup.output).not.toContain(REDIS_PASSWORD);
  }, 30_000);

  it.each([
    ['the Steam key as a plain variable', { STEAM_API_KEY: STEAM_KEY }, 'CREDENTIAL_IN_ENV'],
    [
      'a Redis URL that carries the password',
      { REDIS_PASSWORD_FILE: files.none, REDIS_URL: `redis://:${REDIS_PASSWORD}@127.0.0.1:9` },
      'CREDENTIAL_IN_ENV',
    ],
    [
      'a directory where the Redis password file should be',
      { REDIS_PASSWORD_FILE: files.directory },
      'CREDENTIAL_UNREADABLE',
    ],
    [
      'a directory where the Steam key file should be',
      { STEAM_API_KEY_FILE: files.directory },
      'CREDENTIAL_UNREADABLE',
    ],
    // S4-3 — REDIS_URL set, no password: stop instead of a NOAUTH cache.
    [
      'a Redis URL and no Redis password file',
      { REDIS_PASSWORD_FILE: files.none },
      'CREDENTIAL_MISSING',
    ],
    [
      'a Redis URL and an empty Redis password file',
      { REDIS_PASSWORD_FILE: files.blank },
      'CREDENTIAL_MISSING',
    ],
  ])(
    'refuses to start with %s',
    async (_label, env, code) => {
      const startup = await start({ ...production, ...env });

      expect(startup.line, startup.output).toBeUndefined();
      expect(startup.exitCode ?? 0).toBeGreaterThan(0);
      expect(startup.output).toContain(code);
      expect(startup.output).not.toContain(STEAM_KEY);
      expect(startup.output).not.toContain(REDIS_PASSWORD);
    },
    30_000,
  );

  // T171b validation S4-4 (S5/S6): index.ts hands the loaded values on to the
  // trade-hold service and the Redis client. A preload stands in for the Steam
  // Web API (records the x-webapi-key header it was called with) and a TCP
  // listener for Redis (records what the client sends — AUTH comes first).
  it('the file key reaches the Steam Web API call and the file password reaches Redis', async () => {
    const received: Buffer[] = [];
    const redis = createServer((socket) => {
      socket.on('error', () => {});
      socket.on('data', (chunk: Buffer) => {
        received.push(chunk);
        socket.write('+OK\r\n');
      });
    });
    await new Promise<void>((done) => redis.listen(0, '127.0.0.1', () => done()));
    const redisAddress = redis.address();
    const redisPort = typeof redisAddress === 'object' && redisAddress ? redisAddress.port : 0;
    const httpPort = await freePort();
    const record = join(dir, 'steam-webapi-keys');
    const wire = () => Buffer.concat(received).toString('latin1');
    // RESP on the wire; ioredis sends the command name in lower case.
    const authed = () => /\r\nauth\r\n/i.test(wire());

    try {
      const startup = await start(
        {
          ...production,
          PORT: String(httpPort),
          REDIS_URL: `redis://127.0.0.1:${redisPort}`,
          FAKE_STEAM_RECORD: record,
          NODE_OPTIONS:
            `${process.env.NODE_OPTIONS ?? ''} --import=${pathToFileURL(files.fakeSteamPreload).href}`.trim(),
        },
        async () => {
          await fetch(
            `http://127.0.0.1:${httpPort}/api/trade-hold/76561198000000123?accessToken=tok123`,
            { headers: { 'X-Internal-Key': FILE_KEY } },
          );
          const deadline = Date.now() + 10_000;
          while (!authed() && Date.now() < deadline) {
            await new Promise((r) => setTimeout(r, 100));
          }
        },
      );

      expect(startup.hookError, startup.output).toBeUndefined();
      expect(startup.line, startup.output).toBeDefined();
      const keys = existsSync(record) ? readFileSync(record, 'utf8').split('\n') : [];
      expect(keys, 'x-webapi-key the Steam call carried').toContain(STEAM_KEY);
      expect(authed(), 'the Redis client authenticates').toBe(true);
      expect(wire(), 'with the file password').toContain(REDIS_PASSWORD);
      expect(startup.output).not.toContain(STEAM_KEY);
      expect(startup.output).not.toContain(REDIS_PASSWORD);
    } finally {
      redis.close();
    }
  }, 40_000);
});

/**
 * T172g — the platform account's refresh token (config/platformCredentials.ts):
 * a deployment mistake (variable in production, directory at the mount) stops
 * the service like every other secret; a missing or invalid / expired token
 * does NOT (owner decision K6) — the service listens, the session is
 * not configured / down, /health says degraded (200). No case here installs a
 * valid token: that would make the process log in to Steam.
 */
describe('sidecar startup — the platform refresh token (T172g)', () => {
  const production = { NODE_ENV: 'production', INTERNAL_KEY: '', INTERNAL_KEY_FILE: files.key };
  const part = (v: unknown) => Buffer.from(JSON.stringify(v)).toString('base64url');
  const EXPIRED_TOKEN = `${part({ typ: 'JWT' })}.${part({
    sub: '76561198592067949',
    aud: ['web', 'renew', 'derive'],
    exp: 1_700_000_000,
  })}.c2lnbmF0dXJl`;
  const expiredFile = join(dir, 'steam_platform_refresh_token_expired');
  writeFileSync(expiredFile, EXPIRED_TOKEN + '\n');
  // /health probes the Steam Web API: answer it here (200), and refuse any
  // other outbound request, so nothing reaches the real Steam.
  const offlinePreload = join(dir, 'offline-steam.mjs');
  writeFileSync(
    offlinePreload,
    [
      'const real = globalThis.fetch;',
      'globalThis.fetch = async (input, init) => {',
      "  const url = typeof input === 'string' ? input : String(input.url ?? input);",
      "  if (url.startsWith('https://api.steampowered.com/')) return new Response('{}', { status: 200 });",
      "  if (!url.startsWith('http://127.0.0.1')) throw new Error('offline test: ' + url);",
      '  return real(input, init);',
      '};',
      '',
    ].join('\n'),
  );

  async function healthWhileListening(env: Record<string, string>) {
    const port = await freePort();
    let health: { status: number; body: string } | undefined;
    const offline = {
      NODE_OPTIONS:
        `${process.env.NODE_OPTIONS ?? ''} --import=${pathToFileURL(offlinePreload).href}`.trim(),
    };
    const startup = await start(
      { ...production, ...env, ...offline, PORT: String(port) },
      async () => {
        const res = await fetch(`http://127.0.0.1:${port}/health`);
        health = { status: res.status, body: await res.text() };
      },
    );
    return { startup, health };
  }

  it('no token file: listens, session not configured, /health 200 with the check degraded', async () => {
    const { startup, health } = await healthWhileListening({});
    expect(startup.hookError, startup.output).toBeUndefined();
    expect(startup.line, startup.output).toBeDefined();
    expect(startup.output).toContain('PLATFORM_SESSION_NOT_CONFIGURED');
    expect(health?.status).not.toBe(503);
    const check = (
      JSON.parse(health?.body ?? '{}') as { checks?: Array<{ name: string; status: string }> }
    ).checks?.find((c) => c.name === 'steam-platform-session');
    expect(check?.status).toBe('degraded');
  }, 30_000);

  it('an expired token: listens (K6), logs the refusal, never the token', async () => {
    const { startup, health } = await healthWhileListening({
      STEAM_PLATFORM_REFRESH_TOKEN_FILE: expiredFile,
    });
    expect(startup.line, startup.output).toBeDefined();
    expect(startup.output).toContain('PLATFORM_REFRESH_TOKEN_INVALID');
    expect(startup.output).toContain('CREDENTIAL_INVALID');
    expect(startup.output).not.toContain(EXPIRED_TOKEN);
    expect(health?.body).toContain('steam-platform-session');
    expect(health?.body).not.toContain(EXPIRED_TOKEN);
  }, 30_000);

  it.each([
    [
      'the token as a plain variable',
      { STEAM_PLATFORM_REFRESH_TOKEN: EXPIRED_TOKEN },
      'CREDENTIAL_IN_ENV',
    ],
    [
      'a directory where the token file should be',
      { STEAM_PLATFORM_REFRESH_TOKEN_FILE: files.directory },
      'CREDENTIAL_UNREADABLE',
    ],
  ])(
    'refuses to start with %s',
    async (_label, env, code) => {
      const startup = await start({ ...production, ...env });
      expect(startup.line, startup.output).toBeUndefined();
      expect(startup.exitCode ?? 0).toBeGreaterThan(0);
      expect(startup.output).toContain(code);
      expect(startup.output).not.toContain(EXPIRED_TOKEN);
    },
    30_000,
  );
});

/**
 * T187 — the marketplace's own reading account is optional: whatever is wrong
 * with its file, the service listens. The preload replaces Steam (login and
 * `fetch`), so the installed token never leaves the process.
 */
describe('sidecar startup — the marketplace reading account (T187)', () => {
  const production = { NODE_ENV: 'production', INTERNAL_KEY: '', INTERNAL_KEY_FILE: files.key };
  const ACCOUNT = '76561198000000099';
  const SELLER = '76561198000000001';
  const BUYER = '76561198000000002';
  const part = (v: unknown) => Buffer.from(JSON.stringify(v)).toString('base64url');
  const tokenFile = (name: string, sub: string, exp: number) => {
    const path = join(dir, name);
    writeFileSync(
      path,
      `${part({ typ: 'JWT' })}.${part({ sub, aud: ['web', 'derive'], exp })}.c2lnbmF0dXJl\n`,
    );
    return path;
  };
  const valid = tokenFile('market-valid', ACCOUNT, 4_000_000_000);
  const expired = tokenFile('market-expired', ACCOUNT, 1_700_000_000);
  const impossibleExpiry = tokenFile('market-impossible-expiry', ACCOUNT, 1e15);
  const record = join(dir, 'market-requests');
  const preload = join(dir, 'fake-steam-market.mjs');
  writeFileSync(
    preload,
    [
      "import { appendFileSync } from 'node:fs';",
      "import { createRequire } from 'node:module';",
      `const require = createRequire(${JSON.stringify(join(SIDECAR_ROOT, 'package.json'))});`,
      "require('steam-session').LoginSession.prototype.getWebCookies = async function () {",
      "  return ['steamLoginSecure=market-cookie; Domain=steamcommunity.com', 'sessionid=abc123'];",
      '};',
      'const real = globalThis.fetch;',
      'globalThis.fetch = async (input, init) => {',
      '  const url = String(input);',
      "  if (url.startsWith('http://127.0.0.1')) return real(input, init);",
      "  const cookie = new Headers(init?.headers).get('cookie') ? 'account' : 'anonymous';",
      `  appendFileSync(${JSON.stringify(record)}, cookie + ' ' + new URL(url).pathname + '\\n');`,
      "  if (url.includes('/profiles/')) {",
      "    return new Response('<profile><isLimitedAccount>0</isLimitedAccount></profile>');",
      '  }',
      '  return new Response(\'{"success":1,"total_inventory_count":1,"assets":[{"assetid":"1","classid":"1","instanceid":"0"}],"descriptions":[{"classid":"1","instanceid":"0"}]}\');',
      '};',
      '',
    ].join('\n'),
  );

  async function reserveAndRead(env: Record<string, string>) {
    rmSync(record, { force: true });
    const port = await freePort();
    const base = `http://127.0.0.1:${port}`;
    const headers = { 'X-Internal-Key': FILE_KEY, 'Content-Type': 'application/json' };
    let status = 0;
    let metrics = '';
    const startup = await start(
      {
        ...production,
        ...env,
        PORT: String(port),
        NODE_OPTIONS:
          `${process.env.NODE_OPTIONS ?? ''} --import=${pathToFileURL(preload).href}`.trim(),
      },
      async () => {
        const reservation = (await (
          await fetch(`${base}/api/inventory-queue/reservations`, {
            method: 'POST',
            headers,
            body: JSON.stringify({
              queueClass: 'MARKET_BUY',
              inventory: SELLER,
              tradeCheck: BUYER,
              tradeSamples: 1,
              marketLimitPerMinute: 4,
            }),
          })
        ).json()) as { reservationId: string };
        const id = reservation.reservationId;
        status = (await fetch(`${base}/api/inventory/${SELLER}?reservationId=${id}`, { headers }))
          .status;
        await fetch(`${base}/api/account-limited/${BUYER}?reservationId=${id}`, { headers });
        metrics = await (await fetch(`${base}/metrics`)).text();
      },
    );
    expect(startup.hookError, startup.output).toBeUndefined();
    expect(startup.line, startup.output).toBeDefined();
    return { startup, status, metrics, requests: readFileSync(record, 'utf8').trim().split('\n') };
  }

  it('installed: the inventory goes out with the account, the trade check without it; no log or metric names it', async () => {
    const run = await reserveAndRead({ STEAM_MARKET_REFRESH_TOKEN_FILE: valid });
    expect(run.status).toBe(200);
    expect(run.requests).toEqual([
      `account /inventory/${SELLER}/730/2`,
      `anonymous /profiles/${BUYER}`,
    ]);
    expect(run.startup.output).toContain('"marketAccountTokenSource":"file"');
    expect(run.metrics).toContain('skinora_steam_market_account_session_up 1');
    expect(run.metrics).toContain(
      'skinora_steam_market_account_reads_total{class="MARKET_BUY",result="read"} 1',
    );
    // The platform account's own gauge is untouched by the second account.
    expect(run.metrics).toContain('skinora_steam_platform_session_up 0');
    for (const text of [run.startup.output, run.metrics]) {
      expect(text).not.toContain(ACCOUNT);
      expect(text).not.toContain('market-cookie');
      expect(text).not.toContain(readFileSync(valid, 'utf8').trim());
    }
  }, 30_000);

  it.each([
    ['no file', files.none, false],
    ['an empty file', files.blank, false],
    ['a directory where the file should be', files.directory, true],
    ['an expired token', expired, true],
    ['a token whose expiry is no date', impossibleExpiry, true],
  ])(
    '%s: listens and reads anonymously',
    async (_label, path, reported) => {
      const run = await reserveAndRead({ STEAM_MARKET_REFRESH_TOKEN_FILE: path });
      expect(run.status).toBe(200);
      expect(run.requests).toEqual([
        `anonymous /inventory/${SELLER}/730/2`,
        `anonymous /profiles/${BUYER}`,
      ]);
      expect(run.startup.output.includes('MARKET_ACCOUNT_TOKEN_REFUSED')).toBe(reported);
      expect(run.startup.output).not.toContain(ACCOUNT);
      expect(run.metrics).not.toContain('skinora_steam_market_account_session_up');
    },
    30_000,
  );

  it('the platform account installed in both files: refused as the second one, the service listens', async () => {
    const run = await reserveAndRead({
      STEAM_PLATFORM_REFRESH_TOKEN_FILE: valid,
      STEAM_MARKET_REFRESH_TOKEN_FILE: valid,
    });
    expect(run.status).toBe(200);
    expect(run.requests).toEqual([
      `anonymous /inventory/${SELLER}/730/2`,
      `anonymous /profiles/${BUYER}`,
    ]);
    expect(run.startup.output).toContain('MARKET_ACCOUNT_TOKEN_REFUSED');
    expect(run.metrics).toContain('skinora_steam_platform_session_up 1');
    expect(run.metrics).not.toContain('skinora_steam_market_account_session_up');
  }, 30_000);

  // Both logins hang; the preload shortens a 30 s timer to 50 ms.
  it('a login that never answers is cut off for this account only, not for the platform account', async () => {
    const hanging = join(dir, 'hanging-login.mjs');
    writeFileSync(
      hanging,
      [
        "import { createRequire } from 'node:module';",
        `const require = createRequire(${JSON.stringify(join(SIDECAR_ROOT, 'package.json'))});`,
        "require('steam-session').LoginSession.prototype.getWebCookies = () => new Promise(() => {});",
        'const real = globalThis.setTimeout;',
        'globalThis.setTimeout = (fn, ms, ...args) => real(fn, ms === 30_000 ? 50 : ms, ...args);',
        '',
      ].join('\n'),
    );
    const startup = await start(
      {
        ...production,
        STEAM_MARKET_REFRESH_TOKEN_FILE: valid,
        STEAM_PLATFORM_REFRESH_TOKEN_FILE: tokenFile('platform-valid', BUYER, 4_000_000_000),
        NODE_OPTIONS:
          `${process.env.NODE_OPTIONS ?? ''} --import=${pathToFileURL(hanging).href}`.trim(),
      },
      () => new Promise((done) => setTimeout(done, 1_000)),
    );
    const failed = startup.output
      .split('\n')
      .filter((line) => line.includes('PLATFORM_SESSION_REFRESH_FAILED'));
    expect(failed, startup.output).toHaveLength(1);
    expect(failed[0]).toContain('"steamAccount":"market"');
  }, 30_000);

  it('the token as a plain variable stops the service, like every other secret', async () => {
    const startup = await start({ ...production, STEAM_MARKET_REFRESH_TOKEN: 'plain-token' });
    expect(startup.line, startup.output).toBeUndefined();
    expect(startup.output).toContain('CREDENTIAL_IN_ENV');
    expect(startup.output).not.toContain('plain-token');
  }, 30_000);
});
