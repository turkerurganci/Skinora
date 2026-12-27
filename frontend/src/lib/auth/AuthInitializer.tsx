"use client";

import { useEffect, useRef } from "react";
import { useLocale } from "next-intl";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { updateLanguage, type SupportedLanguage } from "@/lib/api/settings";
import { getMe } from "@/lib/api/auth";
import { isAdminRole } from "@/lib/auth/roles";
import { useAuthStore } from "@/lib/stores/auth-store";
import { startTokenRenewal } from "./tokenRenewal";

/**
 * Hydrates session state on app mount (T105a). The access token survives a
 * page refresh in localStorage (apiClient reads the same key), but the Zustand
 * store resets to its defaults, so we re-seed it here and then fetch
 * `/auth/me`. The `isSuspended` flag drives the restricted session
 * (MainShell → SuspendedHeader, 04 §6.7 / S03d) — without this hydration a
 * suspended user would see the normal session after a refresh.
 *
 * Renders nothing; it only writes to the auth store.
 */
export function AuthInitializer() {
  const accessToken = useAuthStore((s) => s.accessToken);
  const setAccessToken = useAuthStore((s) => s.setAccessToken);
  const setProfile = useAuthStore((s) => s.setProfile);
  const markAuthReady = useAuthStore((s) => s.markAuthReady);

  useEffect(() => {
    if (accessToken) return;
    if (typeof window === "undefined") return;
    const stored = window.localStorage.getItem("access_token");
    if (stored) setAccessToken(stored);
    else markAuthReady();
  }, [accessToken, setAccessToken, markAuthReady]);

  // T172s — a tab left open makes no request when the visitor returns to it.
  useEffect(() => startTokenRenewal(), []);

  const { data } = useQuery({
    queryKey: ["auth", "me"],
    queryFn: getMe,
    enabled: !!accessToken,
    staleTime: 60_000,
  });

  useEffect(() => {
    if (!data) return;
    // WP13 — populate isAdmin from the /auth/me role claim. Previously the store
    // field stayed false for everyone; the admin route guard and any role-aware
    // UI now have a reliable signal (backend stays authoritative).
    setProfile({
      isSuspended: data.isSuspended,
      isAdmin: isAdminRole(data.role),
      // T172i — başlıktaki avatar ve panel selamlaması yenilemeden sonra da dolu kalsın.
      displayName: data.displayName,
      avatarUrl: data.avatarUrl,
    });
  }, [data, setProfile]);

  // T172i Orta 7 — bildirimler kullanıcının kayıtlı dilinde üretilir (varsayılan
  // "en"); arayüz TR iken bildirimler İngilizce geliyordu. Kayıtlı dil, oturum
  // açık kullanıcının gördüğü arayüz diline eşitlenir (oturum başına bir kez).
  const locale = useLocale() as SupportedLanguage;
  const queryClient = useQueryClient();
  const syncedFor = useRef<string | null>(null);
  useEffect(() => {
    if (!data || !data.language || data.language === locale) return;
    const key = `${data.id}:${locale}`;
    if (syncedFor.current === key) return;
    syncedFor.current = key;
    updateLanguage(locale)
      .then(() => {
        queryClient.setQueryData(["auth", "me"], { ...data, language: locale });
        void queryClient.invalidateQueries({ queryKey: ["users", "me", "settings"] });
      })
      .catch(() => {
        // Sessiz: bir sonraki sayfa açılışında yeniden denenir.
        syncedFor.current = null;
      });
  }, [data, locale, queryClient]);

  return null;
}
