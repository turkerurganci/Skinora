import http, { type ClientRequest, type IncomingHttpHeaders } from 'node:http';
import https from 'node:https';
import { createServer as createTcpServer, type AddressInfo, type Server } from 'node:net';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { steamSessionWebCookies } from './platform/PlatformSession.js';
import {
  STEAM_ACCEPT_LANGUAGE,
  applySteamRequestHeaders,
  createSteamHttpsAgent,
  withSteamRequestHeaders,
} from './steamRequestHeaders.js';
import { createLoginSession } from './tools/platformLogin.js';

/**
 * T172q — the language header of every request the steam service sends to
 * Steam (steamRequestHeaders.ts). Nothing here leaves 127.0.0.1: the `fetch`
 * and agent checks talk to a local server, and the steam-session checks
 * re-point the library's `https.request` at a local socket that is closed at
 * once.
 */

/** A local HTTP server that records the headers of every request it gets. */
async function recordingServer(): Promise<{
  url: string;
  seen: IncomingHttpHeaders[];
  close: () => Promise<void>;
}> {
  const seen: IncomingHttpHeaders[] = [];
  const server = http.createServer((req, res) => {
    seen.push(req.headers);
    res.end('{}');
  });
  await new Promise<void>((done) => server.listen(0, '127.0.0.1', () => done()));
  const { port } = server.address() as AddressInfo;
  return {
    url: `http://127.0.0.1:${port}/`,
    seen,
    close: () =>
      new Promise<void>((done) => {
        server.closeAllConnections();
        server.close(() => done());
      }),
  };
}

/** A local TCP port that drops every connection — a request to it fails fast. */
async function droppingPort(): Promise<{ port: number; close: () => Promise<void> }> {
  const server: Server = createTcpServer((socket) => socket.destroy());
  await new Promise<void>((done) => server.listen(0, '127.0.0.1', () => done()));
  const { port } = server.address() as AddressInfo;
  return { port, close: () => new Promise<void>((done) => server.close(() => done())) };
}

describe('withSteamRequestHeaders (T172q)', () => {
  it('the value is the measured one', () => {
    expect(STEAM_ACCEPT_LANGUAGE).toBe('en-US');
  });

  it('adds Accept-Language: en-US and passes every other header through unchanged', () => {
    const input = { Referer: 'https://steamcommunity.com/x', Cookie: 'a=b', 'x-webapi-key': 'k' };
    expect(withSteamRequestHeaders(input)).toEqual({ ...input, 'Accept-Language': 'en-US' });
    expect(input).not.toHaveProperty('Accept-Language');
    expect(withSteamRequestHeaders()).toEqual({ 'Accept-Language': 'en-US' });
  });

  it('replaces a caller-supplied Accept-Language whatever its case (one header, en-US)', () => {
    expect(withSteamRequestHeaders({ 'accept-language': '*', 'ACCEPT-LANGUAGE': 'tr' })).toEqual({
      'Accept-Language': 'en-US',
    });
  });
});

describe('Node fetch on the wire (T172q — why the header is set explicitly)', () => {
  const servers: { close: () => Promise<void> }[] = [];
  afterEach(async () => {
    await Promise.all(servers.splice(0).map((s) => s.close()));
  });

  it('without a header Node fetch (undici) sends `accept-language: *`; with ours it sends en-US only', async () => {
    const server = await recordingServer();
    servers.push(server);

    await (await fetch(server.url)).text();
    await (await fetch(server.url, { headers: withSteamRequestHeaders({ Accept: '*/*' }) })).text();

    expect(server.seen[0]['accept-language']).toBe('*');
    expect(server.seen[1]['accept-language']).toBe('en-US');
  });
});

describe('applySteamRequestHeaders — the agent hook (T172q)', () => {
  const servers: { close: () => Promise<void> }[] = [];
  afterEach(async () => {
    await Promise.all(servers.splice(0).map((s) => s.close()));
  });

  function get(url: string, agent: http.Agent, headers: Record<string, string> = {}) {
    return new Promise<void>((done, fail) => {
      const req = http.request(url, { agent, headers }, (res) => {
        res.resume();
        res.on('end', () => done());
      });
      req.on('error', fail);
      req.end();
    });
  }

  it('every request through the agent reaches the server with Accept-Language: en-US', async () => {
    const server = await recordingServer();
    servers.push(server);
    const agent = applySteamRequestHeaders(new http.Agent({ keepAlive: true }));

    await get(server.url, agent);
    await get(server.url, agent, {
      'accept-language': '*',
      referer: 'https://steamcommunity.com/',
    });
    agent.destroy();

    expect(server.seen.map((h) => h['accept-language'])).toEqual(['en-US', 'en-US']);
    expect(server.seen[1].referer).toBe('https://steamcommunity.com/');
  });

  it('a plain agent sends none (the hook is what adds it)', async () => {
    const server = await recordingServer();
    servers.push(server);
    const agent = new http.Agent();

    await get(server.url, agent);
    agent.destroy();

    expect(server.seen[0]['accept-language']).toBeUndefined();
  });

  it('createSteamHttpsAgent: an https agent with keep-alive whose requests carry en-US', async () => {
    const dropping = await droppingPort();
    servers.push(dropping);
    const agent = createSteamHttpsAgent();
    expect(agent).toBeInstanceOf(https.Agent);
    expect((agent as unknown as { keepAlive: boolean }).keepAlive).toBe(true);

    const req = https.request({ host: '127.0.0.1', port: dropping.port, agent, path: '/' });
    req.on('error', () => {});
    expect(req.getHeader('accept-language')).toBe('en-US');
    req.destroy();
    agent.destroy();
  });
});

/**
 * The two places a steam-session LoginSession is built: the platform session's
 * cookie refresh (`steamSessionWebCookies`) and the owner's login tool
 * (`createLoginSession`). The library's own HTTP client calls
 * `https.request`; the spy below keeps its options (agent, headers) and only
 * re-points host/port at a local socket that drops the connection.
 */
describe('steam-session requests carry the header (T172q)', () => {
  let dropping: { port: number; close: () => Promise<void> } | undefined;
  afterEach(async () => {
    vi.restoreAllMocks();
    await dropping?.close();
    dropping = undefined;
  });

  async function capture(run: () => Promise<unknown>) {
    dropping = await droppingPort();
    const port = dropping.port;
    const realRequest = https.request;
    const sent: { target: string; request: ClientRequest }[] = [];
    vi.spyOn(https, 'request').mockImplementation(((
      options: https.RequestOptions,
      callback?: (res: http.IncomingMessage) => void,
    ) => {
      const request = realRequest(
        { ...options, host: '127.0.0.1', hostname: undefined, port },
        callback,
      );
      sent.push({ target: `${String(options.host)}${String(options.path)}`, request });
      return request;
    }) as typeof https.request);
    await expect(run()).rejects.toThrow();
    return sent;
  }

  const part = (v: unknown) => Buffer.from(JSON.stringify(v)).toString('base64url');
  const REFRESH_TOKEN = `${part({ typ: 'JWT', alg: 'EdDSA' })}.${part({
    sub: '76561198592067949',
    aud: ['web', 'renew', 'derive'],
    exp: 4_000_000_000,
  })}.c2lnbmF0dXJl`;

  it('the platform session cookie refresh (finalizelogin) sends Accept-Language: en-US', async () => {
    const sent = await capture(() => steamSessionWebCookies(REFRESH_TOKEN));
    expect(sent.length).toBeGreaterThan(0);
    expect(sent[0].target).toBe('login.steampowered.com/jwt/finalizelogin');
    for (const s of sent) expect(s.request.getHeader('accept-language')).toBe('en-US');
  });

  it('the login tool (credentials start) sends Accept-Language: en-US', async () => {
    const session = createLoginSession();
    const sent = await capture(() =>
      session.startWithCredentials({ accountName: 'nobody', password: 'your_password' }),
    );
    session.cancelLoginAttempt();
    expect(sent.length).toBeGreaterThan(0);
    expect(sent[0].target).toMatch(/^api\.steampowered\.com\/IAuthenticationService\//);
    for (const s of sent) expect(s.request.getHeader('accept-language')).toBe('en-US');
  });
});
