import { describe, expect, it, vi } from 'vitest';
import {
  PLATFORM_REQUEST_ALLOWLIST,
  PlatformHttpClient,
  PlatformRequestNotAllowedError,
  assertPlatformRequestAllowed,
} from './PlatformHttpClient.js';

/**
 * T172g — acceptance criterion 2 / plan §2 "Teklif gönderme yolunun
 * olmadığının testi" (1): the only client that carries the platform session
 * sends GET partnerinventory and nothing else. A refused request never reaches
 * fetch. No real Steam: fetch is a fake.
 */
const COOKIES = { sessionId: 'aabbccddeeff001122334455', steamLoginSecure: 'fake%7C%7Cjwt' };
const READ_URL =
  'https://steamcommunity.com/tradeoffer/new/partnerinventory/?sessionid=x&partner=76561199053273410&appid=730&contextid=16&token=AbC-12_x';

function fakeFetch(status = 200, body = '{"success":true}', headers: Record<string, string> = {}) {
  return vi.fn(async (_url: string | URL | Request, _init?: RequestInit) => {
    return new Response(body, { status, headers });
  });
}

describe('PlatformHttpClient allowlist (T172g)', () => {
  it('the allowlist is exactly GET /tradeoffer/new/partnerinventory/ on steamcommunity.com', () => {
    expect(PLATFORM_REQUEST_ALLOWLIST).toEqual([
      {
        method: 'GET',
        origin: 'https://steamcommunity.com',
        path: '/tradeoffer/new/partnerinventory/',
      },
    ]);
    expect(Object.isFrozen(PLATFORM_REQUEST_ALLOWLIST)).toBe(true);
  });

  it.each([
    ['POST', 'https://steamcommunity.com/tradeoffer/new/send'],
    ['POST', 'https://steamcommunity.com/tradeoffer/1234567890/cancel'],
    ['GET', 'https://steamcommunity.com/tradeoffer/1234567890/cancel'],
    ['POST', 'https://steamcommunity.com/tradeoffer/1234567890/accept'],
    ['POST', 'https://steamcommunity.com/tradeoffer/new/partnerinventory/'],
    ['GET', 'https://steamcommunity.com/tradeoffer/new/?partner=1093007682&token=x'],
    ['GET', 'https://steamcommunity.com/tradeoffer/new/send'],
    ['GET', 'https://steamcommunity.com/inventory/76561199053273410/730/2'],
    ['GET', 'http://steamcommunity.com/tradeoffer/new/partnerinventory/'],
    ['GET', 'https://evil.example/tradeoffer/new/partnerinventory/'],
    ['GET', 'https://steamcommunity.com.evil.example/tradeoffer/new/partnerinventory/'],
    ['GET', 'https://user:pw@steamcommunity.com/tradeoffer/new/partnerinventory/'],
    ['DELETE', READ_URL],
    ['get', READ_URL],
  ])('refuses %s %s before anything is sent', async (method, url) => {
    const fetchImpl = fakeFetch();
    const client = new PlatformHttpClient({ fetchImpl: fetchImpl as unknown as typeof fetch });
    await expect(client.request(method, url, COOKIES)).rejects.toBeInstanceOf(
      PlatformRequestNotAllowedError,
    );
    expect(fetchImpl).not.toHaveBeenCalled();
  });

  it('the refusal does not echo the query (trade token)', () => {
    try {
      assertPlatformRequestAllowed('POST', READ_URL);
      throw new Error('expected a refusal');
    } catch (err) {
      expect((err as Error).message).not.toContain('AbC-12_x');
    }
  });

  it('sends GET partnerinventory with the cookies, no redirect following', async () => {
    const fetchImpl = fakeFetch(200, '{"success":true}', { 'content-type': 'application/json' });
    const client = new PlatformHttpClient({ fetchImpl: fetchImpl as unknown as typeof fetch });
    const res = await client.request('GET', READ_URL, COOKIES);
    expect(res).toEqual({
      status: 200,
      location: null,
      contentType: 'application/json',
      body: '{"success":true}',
    });
    const [url, init] = fetchImpl.mock.calls[0];
    expect(String(url)).toBe(READ_URL);
    expect(init?.method).toBe('GET');
    expect(init?.redirect).toBe('manual');
    expect((init?.headers as Record<string, string>).Cookie).toBe(
      'sessionid=aabbccddeeff001122334455; steamLoginSecure=fake%7C%7Cjwt',
    );
  });

  it('reports a redirect instead of following it', async () => {
    const fetchImpl = fakeFetch(302, '', { location: 'https://steamcommunity.com/login/home/' });
    const client = new PlatformHttpClient({ fetchImpl: fetchImpl as unknown as typeof fetch });
    const res = await client.request('GET', READ_URL, COOKIES);
    expect(res.status).toBe(302);
    expect(res.location).toBe('https://steamcommunity.com/login/home/');
  });
});
