"use client";

import type { ReactNode } from "react";
import { MaintenanceGate } from "@/components/landing/MaintenanceGate";
import { SuspendedHeader } from "@/components/layout/SuspendedHeader";
import { useUnreadCount } from "@/lib/hooks/useUnreadCount";
import { useAuthStore } from "@/lib/stores/auth-store";
import { MarketFooter } from "./MarketFooter";
import { MarketHeader } from "./MarketHeader";

/**
 * T208 — S24–S31 sayfa çerçevesi. Kısıtlı oturumda başlık P2P'deki gibi
 * "Suspended Header"dır (04 §7.8); sayfanın kendisi gezilebilir.
 */
export function MarketShell({ children }: { children: ReactNode }) {
  const isAuthenticated = useAuthStore((s) => s.isAuthenticated);
  const isSuspended = useAuthStore((s) => s.isSuspended);
  const unread = useUnreadCount(isAuthenticated && !isSuspended);

  return (
    <div className="flex min-h-screen flex-col bg-bg">
      {isAuthenticated && isSuspended ? (
        <SuspendedHeader />
      ) : (
        <MarketHeader unreadNotifications={unread.data?.unreadCount ?? 0} />
      )}
      <MaintenanceGate>
        {() => (
          <main id="main" className="mx-auto w-full max-w-7xl flex-1 px-4 py-6 sm:px-6 sm:py-8">
            {children}
          </main>
        )}
      </MaintenanceGate>
      <MarketFooter />
    </div>
  );
}
