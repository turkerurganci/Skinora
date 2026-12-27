import type { ApiResponse, ApiErrorDetail } from "@/types/api";
import { useAuthStore } from "@/lib/stores/auth-store";
import { trackError } from "@/lib/telemetry/tracker";

const API_BASE_URL = process.env.NEXT_PUBLIC_API_URL ?? "/api/v1";

/**
 * Structured API error thrown when the backend returns success: false.
 */
export class ApiError extends Error {
  constructor(
    public readonly error: ApiErrorDetail,
    public readonly traceId: string,
    public readonly status: number,
    /**
     * Parsed `Retry-After` response header in seconds (WP13). Set on rate-limit
     * 429s emitted by the platform RateLimitMiddleware; null when the header is
     * absent. Lets callers render a live cooldown countdown.
     */
    public readonly retryAfterSeconds: number | null = null,
  ) {
    super(error.message);
    this.name = "ApiError";
  }

  /** Validation field errors (if any). */
  get details(): Record<string, string[]> | null {
    return this.error.details;
  }

  get code(): string {
    return this.error.code;
  }
}

/** Parse a `Retry-After` header (delta-seconds form) into a positive integer. */
function parseRetryAfter(header: string | null): number | null {
  if (!header) return null;
  const seconds = Number(header);
  return Number.isFinite(seconds) && seconds > 0 ? Math.ceil(seconds) : null;
}

/**
 * Returns the stored access token (client-side only). The auth store is the
 * single writer of this key (WP11 — see auth-store.ts).
 */
function getAccessToken(): string | null {
  if (typeof window === "undefined") return null;
  return localStorage.getItem("access_token");
}

/**
 * In-flight refresh promise — concurrent 401s share a single rotation so we
 * don't hammer /auth/refresh or trip the refresh-token reuse detector, which
 * mass-revokes on a replayed token (05 §6.1).
 */
let refreshInFlight: Promise<string | null> | null = null;

/**
 * WP11 — rotates the HttpOnly refresh cookie for a fresh access token
 * (A9, 07 §4.10). Anonymous + cookie-based, so this is a raw credentialed fetch
 * that must NOT route through {@link apiClient} (which would recurse on its own
 * 401 handling). Returns the new access token, or null when the session cannot
 * be refreshed (missing/expired/reused cookie). Rotation is serialised across
 * tabs ({@link withRefreshLock}).
 */
export function refreshAccessToken(): Promise<string | null> {
  if (!refreshInFlight) {
    refreshInFlight = withRefreshLock(rotateRefreshCookie).finally(() => {
      refreshInFlight = null;
    });
  }
  return refreshInFlight;
}

/** Web Locks name shared by every tab of this origin. */
export const REFRESH_LOCK_NAME = "skinora-auth-refresh";

/**
 * T172i (DEFERRED_BACKLOG MultiTabSessionRevoked) — `refreshInFlight` only
 * joins refreshes inside one tab. Two tabs refreshing at once sent the same
 * refresh cookie twice; the server reads the second as a replayed token and
 * revokes every session (05 §6.1). A Web Lock serialises the rotation across
 * tabs: the second tab waits, and when it runs the cookie jar already holds the
 * rotated cookie. If the first tab already stored a new access token, the
 * second one takes it without rotating again. Browsers without Web Locks keep
 * the per-tab behaviour.
 */
async function withRefreshLock(rotate: () => Promise<string | null>): Promise<string | null> {
  const run = () => unlessSignedOut(rotate);
  if (typeof navigator === "undefined" || !navigator.locks?.request) return run();
  const tokenBefore = getAccessToken();
  return await navigator.locks.request(REFRESH_LOCK_NAME, async () => {
    const tokenNow = getAccessToken();
    if (tokenNow && tokenNow !== tokenBefore) return tokenNow;
    const rotated = await run();
    // T172i doğrulama S4-7 — the new token is stored BEFORE the lock is
    // released. Storing it afterwards (in the caller) left a window in which a
    // waiting tab took the lock, still saw the old token and rotated a second
    // time.
    if (rotated) useAuthStore.getState().setAccessToken(rotated);
    return rotated;
  });
}

/**
 * T172s — a rotated token is dropped if `localStorage` changed meanwhile:
 * the visitor signed out (null) or another account signed in (its token). A
 * late answer must never bring the old session back.
 */
async function unlessSignedOut(rotate: () => Promise<string | null>): Promise<string | null> {
  const before = getAccessToken();
  const rotated = await rotate();
  const current = getAccessToken();
  return current === before ? rotated : current;
}

/**
 * Longest a sign-out waits here for a running rotation. When the server refuses
 * the access token too, the sign-out request itself waits for the rotation, as
 * any request does; that wait has no limit of its own.
 */
export const REFRESH_SETTLE_MS = 5_000;

/**
 * T172s — resolves when no tab is rotating the refresh cookie. Signing out in
 * the middle of a rotation would either leave the freshly issued cookie valid
 * or make the server read the rotation as a replay and close every session.
 */
export async function whenRefreshSettled(): Promise<void> {
  let timer: ReturnType<typeof setTimeout> | undefined;
  const limit = new Promise<void>((resolve) => {
    timer = setTimeout(resolve, REFRESH_SETTLE_MS);
  });
  const settled = async () => {
    await refreshInFlight;
    if (typeof navigator !== "undefined" && navigator.locks?.request) {
      await navigator.locks.request(REFRESH_LOCK_NAME, async () => undefined);
    }
  };
  try {
    await Promise.race([settled().catch(() => undefined), limit]);
  } finally {
    clearTimeout(timer);
  }
}

/**
 * One POST /auth/refresh; null when the session cannot be refreshed.
 * `keepalive`: closing the tab must not cut the answer off. The server would
 * have rotated the cookie, the browser would still hold the old one, and the
 * next visit would look like a stolen token (05 §6.1).
 */
async function rotateRefreshCookie(): Promise<string | null> {
  try {
    const response = await fetch(`${API_BASE_URL}/auth/refresh`, {
      method: "POST",
      credentials: "include",
      keepalive: true,
    });
    if (!response.ok) return null;
    const body = (await response.json()) as ApiResponse<{
      accessToken: string;
      expiresIn: number;
    }>;
    if (!body.success || !body.data?.accessToken) return null;
    return body.data.accessToken;
  } catch {
    return null;
  }
}

function redirectToLogin(): void {
  if (typeof window === "undefined") return;
  // Avoid a redirect loop when a page in the auth flow itself returns 401.
  if (window.location.pathname.includes("/auth/")) return;
  // Intentional hard navigation: this runs outside React (no router), after the
  // session was cleared, and a full reload drops every cached query/store.
  // T172i (tur Orta 26) — kullanıcı oturumu düşünce bulunduğu yere geri döner
  // ve giriş ekranı "oturumun sona erdi" der; ödeme ekranındaki alıcı adresi
  // kaybetmez.
  window.location.assign(buildLoginRedirect(window.location.pathname, window.location.search));
}

/** `/tr/transactions/x?y` → `/tr/auth/login?returnUrl=%2Ftr%2Ftransactions%2Fx%3Fy&reason=expired`. */
export function buildLoginRedirect(pathname: string, search: string): string {
  const first = pathname.split("/")[1] ?? "";
  const locale = /^(en|tr|es|zh)$/.test(first) ? first : "en";
  const query = new URLSearchParams({ returnUrl: pathname + search, reason: "expired" });
  return `/${locale}/auth/login?${query.toString()}`;
}

/**
 * Fetch wrapper that unwraps the ApiResponse<T> envelope.
 * Throws ApiError on non-success responses.
 *
 * WP11 — sends credentials (so the refresh cookie flows on same-site requests)
 * and, on a 401, rotates the refresh cookie once and retries the original
 * request. If the refresh fails the session is cleared and the browser is sent
 * to the login page.
 */
export async function apiClient<T>(url: string, options?: RequestInit): Promise<T> {
  const response = await authorizedFetch(url, options);
  const body: ApiResponse<T> = await response.json();

  if (!body.success || body.error) throw toApiError(body, response);

  return body.data as T;
}

export interface ApiDownload {
  blob: Blob;
  /** The server stopped at its row limit (`X-Export-Truncated`). */
  truncated: boolean;
}

/** T172s — file response (CSV export) behind the same session handling. */
export async function apiDownload(url: string): Promise<ApiDownload> {
  const response = await authorizedFetch(url);
  if (!response.ok) {
    const body = (await response.json().catch(() => null)) as ApiResponse<unknown> | null;
    throw toApiError(body, response);
  }
  return {
    blob: await response.blob(),
    truncated: response.headers.get("X-Export-Truncated") === "true",
  };
}

function toApiError(body: ApiResponse<unknown> | null, response: Response): ApiError {
  const error = body?.error ?? { code: "UNKNOWN", message: "Unknown error", details: null };
  // T172s — the visit log keeps the code of every error a visitor runs into.
  trackError(error.code);
  return new ApiError(
    error,
    body?.traceId ?? "",
    response.status,
    parseRetryAfter(response.headers.get("Retry-After")),
  );
}

async function authorizedFetch(
  url: string,
  options?: RequestInit,
  isRetry = false,
): Promise<Response> {
  const token = getAccessToken();

  const headers: Record<string, string> = {
    "Content-Type": "application/json",
    ...(options?.headers as Record<string, string>),
  };

  if (token) {
    headers["Authorization"] = `Bearer ${token}`;
  }

  let response: Response;
  try {
    response = await fetch(`${API_BASE_URL}${url}`, {
      ...options,
      headers,
      credentials: "include",
    });
  } catch (error) {
    // Leaving the page aborts running requests; that is not a visitor's error.
    if (!(error instanceof DOMException)) trackError("NETWORK_ERROR");
    throw error;
  }

  // 401 → rotate the refresh cookie once, then retry. The refresh endpoint
  // itself and already-retried requests are excluded to prevent recursion.
  if (response.status === 401 && !isRetry && url !== "/auth/refresh") {
    const newToken = await refreshAccessToken();
    if (newToken) {
      useAuthStore.getState().setAccessToken(newToken);
      return authorizedFetch(url, options, true);
    }
    // Refresh failed → session is over; clear it and bounce to login.
    useAuthStore.getState().logout();
    redirectToLogin();
  }

  return response;
}
