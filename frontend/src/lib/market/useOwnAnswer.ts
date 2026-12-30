"use client";

import { keepPreviousData, useQuery } from "@tanstack/react-query";
import { useRouter } from "next/navigation";
import { useAuthStore } from "@/lib/stores/auth-store";
import type { MarketAccess } from "./types";

type Answer = { kind: MarketAccess["kind"] | "notFound" };

export interface OwnAnswer<T> {
  /** What to draw; null while a signed-in visitor of a refused country is asked for again. */
  access: T | null;
  /** The answer on screen belongs to the address before this one. */
  stale: boolean;
  retry: () => void;
}

/**
 * T209 — the page's server does not know who is signed in (the session lives in
 * the browser), so two things can only be learnt by asking again from here:
 *   - the country rule does not apply to a signed-in user (07 §13.3);
 *   - which offers are the visitor's own (`always`).
 * Until the browser's answer comes, and when it does not come, the server's
 * answer stays on screen — unless that answer was the country refusal.
 */
export function useOwnAnswer<T extends Answer>({
  server,
  queryKey,
  ask,
  always = false,
  enabled = true,
}: {
  server: T;
  queryKey: readonly unknown[];
  ask: () => Promise<T>;
  always?: boolean;
  enabled?: boolean;
}): OwnAnswer<T> {
  const router = useRouter();
  const isAuthenticated = useAuthStore((s) => s.isAuthenticated);
  const refused = server.kind === "blocked";
  const asking = enabled && isAuthenticated && (always || refused);
  const own = useQuery({
    queryKey: ["market", ...queryKey],
    queryFn: ask,
    enabled: asking,
    retry: false,
    // Prices and offers change; a page that is opened again is asked again.
    staleTime: 0,
    // Only the refused visitor has nothing else to look at meanwhile.
    placeholderData: refused ? keepPreviousData : undefined,
  });

  if (!asking) return { access: server, stale: false, retry: () => router.refresh() };
  const retry = () => {
    if (!refused) router.refresh();
    void own.refetch();
  };
  if (refused) return { access: own.data ?? null, stale: own.isPlaceholderData, retry };
  const useful = own.data && own.data.kind !== "failed";
  return { access: useful ? own.data! : server, stale: false, retry };
}
