import { refreshAccessToken } from "@/lib/api/client";
import { ACCESS_TOKEN_STORAGE_KEY, useAuthStore } from "@/lib/stores/auth-store";
import { isExpired } from "./accessToken";

/**
 * T172s — renews an expired access token when the visitor comes back to a tab
 * that was left open.
 *
 * The API client renews it only after a request is refused, and coming back to
 * an open page makes no request: a signed-in visitor could read for minutes
 * while the server saw a stranger. This asks for the renewal itself, quietly —
 * a failure changes nothing on the screen, the next request handles it as
 * before (sign-in page).
 */

/** A click may be leaving the page or signing out; most are gone by then. */
export const RENEWAL_DELAY_MS = 1_000;
/** The network is often not up yet when a laptop wakes. */
export const RETRY_AFTER_MS = 20_000;
/** A refused cookie must not be sent over and over (05 §6.1 reuse detection). */
export const MAX_ATTEMPTS_PER_TOKEN = 3;

const ACTIVITY_EVENTS = ["pointerdown", "keydown", "scroll", "touchstart"] as const;

function readToken(): string | null {
  try {
    return window.localStorage.getItem(ACCESS_TOKEN_STORAGE_KEY);
  } catch {
    return null;
  }
}

let paused = false;

/** While signing out: a renewal started now would outlive the session. */
export function setTokenRenewalPaused(value: boolean): void {
  paused = value;
}

/** Starts listening; the returned function stops it. */
export function startTokenRenewal(): () => void {
  let timer: ReturnType<typeof setTimeout> | null = null;
  let running = false;
  let attemptedToken: string | null = null;
  let attempts = 0;
  let lastAttemptAt = -Infinity;
  // A renewed token that already looks expired means this device's clock is wrong.
  let clockIsWrong = false;

  const mayRenew = (token: string | null): token is string => {
    if (paused || clockIsWrong || running || !isExpired(token, Date.now())) return false;
    // Offline attempts would use up the few there are.
    if (navigator.onLine === false) return false;
    if (token !== attemptedToken) return true;
    return attempts < MAX_ATTEMPTS_PER_TOKEN && Date.now() - lastAttemptAt >= RETRY_AFTER_MS;
  };

  const renew = async () => {
    timer = null;
    // Another tab or a request may have renewed it during the delay.
    const token = readToken();
    if (!mayRenew(token)) return;
    attempts = token === attemptedToken ? attempts + 1 : 1;
    attemptedToken = token;
    lastAttemptAt = Date.now();
    running = true;
    try {
      const renewed = await refreshAccessToken();
      if (renewed) useAuthStore.getState().setAccessToken(renewed);
      clockIsWrong = renewed !== null && isExpired(renewed, Date.now());
    } finally {
      running = false;
    }
  };

  const onActivity = () => {
    if (timer !== null || document.visibilityState === "hidden") return;
    if (mayRenew(readToken())) timer = setTimeout(() => void renew(), RENEWAL_DELAY_MS);
  };

  const options = { capture: true, passive: true } as const;
  document.addEventListener("visibilitychange", onActivity);
  window.addEventListener("online", onActivity);
  for (const name of ACTIVITY_EVENTS) document.addEventListener(name, onActivity, options);

  return () => {
    if (timer !== null) clearTimeout(timer);
    document.removeEventListener("visibilitychange", onActivity);
    window.removeEventListener("online", onActivity);
    for (const name of ACTIVITY_EVENTS) document.removeEventListener(name, onActivity, options);
  };
}
