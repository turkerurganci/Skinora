import { logout as logoutRequest } from "@/lib/api/auth";
import { whenRefreshSettled } from "@/lib/api/client";
import { forgetNetwork, forgetSettledAttempts } from "@/lib/market/purchaseAttempt";
import { forgetSellDraft } from "@/lib/market/sellDraft";
import { useAuthStore } from "@/lib/stores/auth-store";
import { endVisitOnSignOut } from "@/lib/telemetry/tracker";
import { userIdOf } from "./accessToken";
import { setTokenRenewalPaused } from "./tokenRenewal";

/**
 * Ends the session on BOTH sides: revokes the refresh token server-side (A8)
 * and clears the local access token.
 *
 * F7a — every sign-out path must go through here. The store's `logout()` only
 * drops the localStorage token; on its own it leaves the HttpOnly refresh
 * cookie valid for its full lifetime, so the session was never actually
 * terminated (`Session-LogoutDoesNotRevokeRefreshToken`).
 *
 * The server call is BEST-EFFORT and its failure is swallowed on purpose: if
 * the network is down, the token already expired, or the rate limiter rejects
 * the call, the user must still end up signed out locally. Refusing to clear
 * local state on a failed revoke would strand them in a session they asked to
 * leave — a worse outcome than a refresh token that expires on its own.
 *
 * T172s — a token renewal may be running in the background. It is waited for
 * and no new one starts, so the cookie being revoked is the last one issued.
 *
 * T210 — what the marketplace kept in this browser for the account goes too: the
 * draft of S27, the network ticked on S28 and the order attempts. An attempt whose
 * result nobody knows stays (ids and amounts, up to 24 hours): without it the next
 * press after signing in again would be a new request, and the order that may be
 * there already would get a second one. A session that merely runs out goes another
 * way (`logout()` alone) and keeps all of it.
 *
 * `useAuthStore.getState().logout()` is used rather than a hook so this is
 * callable from event handlers and non-React code alike.
 */
export async function signOut(): Promise<void> {
  const userId = userIdOf(useAuthStore.getState().accessToken ?? null);
  setTokenRenewalPaused(true);
  try {
    await whenRefreshSettled();
    await logoutRequest();
  } catch {
    // Best-effort — see above.
  } finally {
    endVisitOnSignOut();
    useAuthStore.getState().logout();
    // After `logout()`: the page that writes them is gone by now.
    forgetSellDraft();
    forgetNetwork();
    forgetSettledAttempts(userId);
    setTokenRenewalPaused(false);
  }
}
