export class SidecarError extends Error {
  constructor(
    message: string,
    public readonly code: string,
    public readonly retryable: boolean,
  ) {
    super(message);
    this.name = 'SidecarError';
  }
}

export class SteamApiError extends SidecarError {
  constructor(
    message: string,
    public readonly statusCode?: number,
  ) {
    super(message, 'STEAM_API_ERROR', true);
    this.name = 'SteamApiError';
  }
}

/**
 * T185 — Steam Community answered 429, or the block window that answer opened
 * is still running (08 §11.3). Distinct from the platform account's
 * `RATE_LIMITED`: the two queues have separate limits (08 §2.6).
 */
export class SteamRateLimitedError extends SidecarError {
  constructor(
    message: string,
    /** Seconds left in the block window; the queue sets it when it sees the 429. */
    public retryAfterSeconds: number = 240,
  ) {
    super(message, 'STEAM_RATE_LIMITED', true);
    this.name = 'SteamRateLimitedError';
  }
}
