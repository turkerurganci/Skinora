import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, renderHook } from "@testing-library/react";
import type { Asked } from "@/lib/api/marketTrade";
import type { PriceHint } from "./sell";
import { usePriceHints } from "./usePriceHints";

/** T210 — S27's guide prices share one rate limit with everything the page reads. */

const api = vi.hoisted(() => ({ fetchPriceHints: vi.fn() }));
vi.mock("@/lib/api/marketTrade", () => ({ fetchPriceHints: api.fetchPriceHints }));

/** When each request went out. */
let sent: { at: number; ids: string[] }[];
const hint = (assetId: string, steamPriceStatus: string): PriceHint => ({
  assetId,
  cheapestPrice: null,
  steamPrice: null,
  steamPriceStatus,
});
const ids = (count: number) => Array.from({ length: count }, (_, i) => String(i + 1));
/** The most requests in any minute. */
const perMinute = () =>
  Math.max(...sent.map(({ at }) => sent.filter((s) => s.at >= at && s.at < at + 60_000).length));

beforeEach(() => {
  vi.useFakeTimers();
  sent = [];
  api.fetchPriceHints.mockImplementation(async (asked: string[]): Promise<Asked<PriceHint[]>> => {
    sent.push({ at: Date.now(), ids: asked });
    return { kind: "ok", data: asked.map((id) => hint(id, "PENDING")) };
  });
});
afterEach(() => vi.useRealTimers());

describe("usePriceHints", () => {
  it("100 items whose price never comes, seen four rows a second: half the limit at most", async () => {
    const { result } = renderHook(() => usePriceHints());
    for (const id of ids(100)) {
      act(() => result.current.see(id));
      await act(() => vi.advanceTimersByTimeAsync(250));
    }
    await act(() => vi.advanceTimersByTimeAsync(120_000));
    expect(sent.length).toBeGreaterThan(5);
    // `user-read` is 60 a minute (05 §12.4).
    expect(perMinute()).toBeLessThanOrEqual(30);
    // Nobody is left out, nobody is asked more than 1 + 5 times, and it ends.
    for (const id of ids(100)) {
      const times = sent.filter((s) => s.ids.includes(id)).length;
      expect(times, id).toBe(6);
      expect(result.current.hints[id], id).toMatchObject({ steamPriceStatus: "UNANSWERED" });
    }
    const all = sent.length;
    await act(() => vi.advanceTimersByTimeAsync(60_000));
    expect(sent).toHaveLength(all);
  });

  it("rows that come into view together are one request", async () => {
    const { result } = renderHook(() => usePriceHints());
    act(() => ids(12).forEach((id) => result.current.see(id)));
    await act(() => vi.advanceTimersByTimeAsync(1_000));
    expect(sent.map((s) => s.ids)).toEqual([ids(12)]);
  });

  it("the button's question keeps to the same pace and gets its answer", async () => {
    const { result } = renderHook(() => usePriceHints());
    act(() => result.current.see("1"));
    await act(() => vi.advanceTimersByTimeAsync(200));
    let learnt: Record<string, unknown> | null = null;
    void result.current.learn(["1", "2", "3"]).then((all) => (learnt = all));
    await act(() => vi.advanceTimersByTimeAsync(5_000));
    expect(Object.keys(learnt ?? {}).sort()).toEqual(["1", "2", "3"]);
    expect(sent[1].at - sent[0].at).toBeGreaterThanOrEqual(2_000);
  });

  it("a refusal with a time stops all of them for that long", async () => {
    const { result } = renderHook(() => usePriceHints());
    api.fetchPriceHints.mockImplementationOnce(async (asked: string[]) => {
      sent.push({ at: Date.now(), ids: asked });
      return {
        kind: "refused",
        refusal: { code: "RATE_LIMIT_EXCEEDED", until: Date.now() + 30_000 },
      };
    });
    act(() => result.current.see("1"));
    await act(() => vi.advanceTimersByTimeAsync(1_000));
    expect(result.current.hints["1"]).toBe("failed");
    act(() => result.current.see("2"));
    await act(() => vi.advanceTimersByTimeAsync(25_000));
    expect(sent).toHaveLength(1);
    await act(() => vi.advanceTimersByTimeAsync(6_000));
    expect(sent).toHaveLength(2);
  });

  it("waits while it is paused and goes on afterwards", async () => {
    const { result, rerender } = renderHook(({ paused }) => usePriceHints(paused), {
      initialProps: { paused: true },
    });
    act(() => result.current.see("1"));
    await act(() => vi.advanceTimersByTimeAsync(30_000));
    expect(sent).toHaveLength(0);
    rerender({ paused: false });
    await act(() => vi.advanceTimersByTimeAsync(1_000));
    expect(sent).toHaveLength(1);
  });

  it("asks for nothing once the page is gone", async () => {
    const { result, unmount } = renderHook(() => usePriceHints());
    act(() => result.current.see("1"));
    await act(() => vi.advanceTimersByTimeAsync(1_000));
    unmount();
    await vi.advanceTimersByTimeAsync(30_000);
    expect(sent).toHaveLength(1);
  });
});
