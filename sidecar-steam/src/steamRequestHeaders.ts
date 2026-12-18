import type { Agent, ClientRequest } from 'node:http';
import https from 'node:https';

/**
 * T172q — the ONE place the language header of every request this service
 * sends to Steam comes from (08 §2.5a).
 *
 * <para>
 * WHY (manager measurement, trial VPS, 2026-12-18 21:53–22:14Z, inside the
 * `skinora-steam-sidecar` container, one public IP): the inventory URL with
 * this service's own headers (Node `fetch`) got 9/9 **429** (body `null`);
 * the same request with only `Accept-Language: en-US` added got 2/2 **200**;
 * only a browser `User-Agent` added: 0/2. The same URL from curl (host) and
 * wget (container) got 200 every time. The profile XML read went 5/5 429 in
 * the same window and the platform account's partnerinventory read came back
 * `RATE_LIMITED`. Node's `fetch` (undici) sends `accept-language: *` when the
 * caller names none (measured locally in `steamRequestHeaders.test.ts`); the
 * trial deployment sat on a home IP until 2026-12-13, so this was never seen
 * before the server move.
 * </para>
 *
 * <para>
 * The value is the measured one — do not change it without a new measurement
 * from the server IP. It is set unconditionally (any caller-supplied
 * Accept-Language, whatever its case, is replaced), so no call site can drift.
 * </para>
 */
export const STEAM_ACCEPT_LANGUAGE = 'en-US';

const ACCEPT_LANGUAGE = 'Accept-Language';

/**
 * `headers` plus the Steam language header. Used by every `fetch` call to a
 * Steam host (inventory, profile XML, partnerinventory, trade-hold, liveness
 * probe). Other headers pass through untouched.
 */
export function withSteamRequestHeaders(
  headers: Readonly<Record<string, string>> = {},
): Record<string, string> {
  const result: Record<string, string> = {};
  for (const [name, value] of Object.entries(headers)) {
    if (name.toLowerCase() !== ACCEPT_LANGUAGE.toLowerCase()) result[name] = value;
  }
  result[ACCEPT_LANGUAGE] = STEAM_ACCEPT_LANGUAGE;
  return result;
}

/**
 * `addRequest` is how Node's `ClientRequest` hands itself to its agent — from
 * its constructor, before any header is written (headers go out on the first
 * `write`/`end`). It is not in `@types/node`; `agent-base` and the proxy
 * agents override it the same way.
 */
interface AgentRequestHook {
  addRequest(request: ClientRequest, options: unknown): void;
}

/**
 * Makes `agent` put the Steam language header on every request it carries.
 *
 * <para>
 * For `steam-session` (platform session cookie refresh and the owner's login
 * tool): the library builds its own HTTP client and offers no header option,
 * only `agent` (steam-session 1.9.4 `LoginSession` options; its default is
 * `new https.Agent({ keepAlive: true })`). The agent is the one public seam
 * every one of its HTTP requests passes through — Web API calls, the
 * `finalizelogin` POST and the cookie transfers alike.
 * </para>
 *
 * <para>
 * A request whose headers are already on the wire is left alone rather than
 * failed: Node would throw `ERR_HTTP_HEADERS_SENT` and the session refresh
 * would break. The wire test in `steamRequestHeaders.test.ts` shows the header
 * does arrive, so a Node change that moved the write earlier turns that test
 * red instead of silently dropping the header.
 * </para>
 */
export function applySteamRequestHeaders<T extends Agent>(agent: T): T {
  const hook = agent as unknown as AgentRequestHook;
  const addRequest = hook.addRequest.bind(agent);
  hook.addRequest = (request, options) => {
    if (!request.headersSent) request.setHeader(ACCEPT_LANGUAGE, STEAM_ACCEPT_LANGUAGE);
    addRequest(request, options);
  };
  return agent;
}

/** The `agent` handed to every `steam-session` `LoginSession` (same keep-alive as its default). */
export function createSteamHttpsAgent(): https.Agent {
  return applySteamRequestHeaders(new https.Agent({ keepAlive: true }));
}
