"use client";

import { useEffect, useState } from "react";

/**
 * Belirli aralıkla yenilenen "şimdi" (ms). Süresi dolan işlemi panelde
 * sayfa yenilenmeden "senin hamlen"den çıkarmak için.
 */
export function useNow(intervalMs = 15_000): number {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    const id = window.setInterval(() => setNow(Date.now()), intervalMs);
    return () => window.clearInterval(id);
  }, [intervalMs]);
  return now;
}
