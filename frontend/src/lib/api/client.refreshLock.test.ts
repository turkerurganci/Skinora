import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { REFRESH_LOCK_NAME, refreshAccessToken } from "./client";

/**
 * T172i (DEFERRED_BACKLOG MultiTabSessionRevoked) — the refresh rotation runs
 * under a cross-tab Web Lock, and a tab that waited for the lock takes the
 * token another tab already stored instead of replaying the old cookie.
 */

type LockCallback = () => Promise<unknown>;

function installSerialLocks() {
  let tail: Promise<unknown> = Promise.resolve();
  const names: string[] = [];
  const request = vi.fn((name: string, cb: LockCallback) => {
    names.push(name);
    const run = tail.then(() => cb());
    tail = run.catch(() => undefined);
    return run;
  });
  Object.defineProperty(navigator, "locks", { value: { request }, configurable: true });
  return { request, names };
}

function okRefresh(token: string) {
  return new Response(
    JSON.stringify({ success: true, data: { accessToken: token, expiresIn: 900 }, error: null }),
    { status: 200, headers: { "Content-Type": "application/json" } },
  );
}

describe("refreshAccessToken cross-tab lock", () => {
  beforeEach(() => {
    localStorage.clear();
  });
  afterEach(() => {
    vi.restoreAllMocks();
    Reflect.deleteProperty(navigator, "locks");
  });

  it("rotates inside the shared lock", async () => {
    const { names } = installSerialLocks();
    const fetchMock = vi.spyOn(globalThis, "fetch").mockResolvedValue(okRefresh("new-1"));

    await expect(refreshAccessToken()).resolves.toBe("new-1");
    expect(names).toEqual([REFRESH_LOCK_NAME]);
    expect(fetchMock).toHaveBeenCalledTimes(1);
  });

  it("takes the token another tab stored while it waited, without a second rotation", async () => {
    localStorage.setItem("access_token", "old");
    let release!: () => void;
    const held = new Promise<void>((r) => (release = r));
    // Another tab holds the lock and stores its fresh token before releasing.
    const request = vi.fn(async (_name: string, cb: LockCallback) => {
      await held;
      return cb();
    });
    Object.defineProperty(navigator, "locks", { value: { request }, configurable: true });
    const fetchMock = vi.spyOn(globalThis, "fetch").mockResolvedValue(okRefresh("never"));

    const pending = refreshAccessToken();
    localStorage.setItem("access_token", "from-other-tab");
    release();

    await expect(pending).resolves.toBe("from-other-tab");
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it("stores the rotated token before releasing the lock, so a waiting tab does not rotate again", async () => {
    localStorage.setItem("access_token", "old");
    const { request } = installSerialLocks();
    const fetchMock = vi
      .spyOn(globalThis, "fetch")
      .mockImplementation(async () => okRefresh(`new-${fetchMock.mock.calls.length}`));

    // Tab A rotates; its caller has not stored the token yet when the lock is
    // released. Tab B (another refresh that started with the old token) waits
    // on the same lock.
    const tabA = refreshAccessToken();
    const tabBStarted = request(REFRESH_LOCK_NAME, async () =>
      localStorage.getItem("access_token"),
    );

    await expect(tabA).resolves.toBe("new-1");
    // When tab B gets the lock the store already holds tab A's token.
    await expect(tabBStarted).resolves.toBe("new-1");
    expect(fetchMock).toHaveBeenCalledTimes(1);
  });

  it("without Web Locks it still refreshes (per-tab behaviour)", async () => {
    const fetchMock = vi.spyOn(globalThis, "fetch").mockResolvedValue(okRefresh("new-2"));
    await expect(refreshAccessToken()).resolves.toBe("new-2");
    expect(fetchMock).toHaveBeenCalledTimes(1);
  });
});
