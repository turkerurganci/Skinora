import { ApiError } from "./client";

/**
 * T172i (tur Düşük 14) — React Query's default retry re-sent a request that
 * had already failed for good: a 404 for a missing transaction went out twice
 * and the "not found" card appeared only after the second miss. A 4xx answer
 * (bad id, no access, validation) is deterministic and is not retried; a 408 /
 * 429 or a network / 5xx failure gets the one retry it had before.
 */
export function shouldRetryQuery(failureCount: number, error: unknown): boolean {
  if (failureCount >= 1) return false;
  if (error instanceof ApiError) {
    const status = error.status;
    if (status >= 400 && status < 500 && status !== 408 && status !== 429) return false;
  }
  return true;
}
