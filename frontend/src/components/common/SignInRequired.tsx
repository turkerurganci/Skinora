"use client";

import { useAuthStore } from "@/lib/stores/auth-store";
import { ErrorState } from "./ErrorState";
import { Skeleton } from "./LoadingState";

export interface SignInRequiredProps {
  title?: string;
  message?: string;
  className?: string;
}

/**
 * Oturum gerektiren sayfaların "giriş yap" durumu (T172i). Oturum henüz
 * okunmadıysa (SSR ve ilk boyama) iskelet gösterir; okunduysa ve kullanıcı
 * anonimse giriş bağlantılı ErrorState. Böylece oturumu açık kullanıcı her
 * yenilemede "Giriş yapmalısın" kartının yanıp sönmesini görmez; anonim
 * ziyaretçi de "yetkin yok" yerine "giriş yap" görür (tur bulgusu 1).
 */
export function SignInRequired({ title, message, className }: SignInRequiredProps) {
  const isAuthReady = useAuthStore((s) => s.isAuthReady);
  return (
    <div className={className ?? "mx-auto w-full max-w-2xl px-4 py-16"}>
      {isAuthReady ? (
        <ErrorState kind="unauthorized" title={title} message={message} hideNavigation />
      ) : (
        <div className="space-y-3" data-testid="auth-pending">
          <Skeleton className="h-8 w-48" />
          <Skeleton className="h-24 w-full" />
          <Skeleton className="h-24 w-full" />
        </div>
      )}
    </div>
  );
}
