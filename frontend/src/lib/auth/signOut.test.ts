import { describe, it, expect, vi, beforeEach } from "vitest";

/**
 * F7a — `Session-LogoutDoesNotRevokeRefreshToken`.
 *
 * Buradaki iddia "logout çağrıldı mı" değil, OTURUMUN İKİ TARAFININ DA
 * kapandığı. Önceki hâlde arayüzdeki "Sign out" yalnız localStorage'daki access
 * token'ı siliyordu; HttpOnly refresh cookie'si sunucuda 7 gün geçerli kalıyor
 * ve aynı tarayıcıdan `POST /auth/refresh` yeni bir oturum üretebiliyordu.
 * A8'in üretimde hiçbir çağıranı yoktu.
 *
 * İkinci iddia da en az onun kadar önemli: sunucu çağrısı BAŞARISIZ olsa bile
 * yerel oturum kapanmalı. Aksi hâlde ağ koptuğunda kullanıcı çıkmak istediği
 * oturumun içinde mahsur kalır.
 */

const { logoutRequest } = vi.hoisted(() => ({ logoutRequest: vi.fn() }));
vi.mock("@/lib/api/auth", () => ({ logout: logoutRequest }));

const { storeLogout, session } = vi.hoisted(() => ({
  storeLogout: vi.fn(),
  session: { accessToken: null as string | null },
}));
vi.mock("@/lib/stores/auth-store", () => ({
  useAuthStore: { getState: () => ({ logout: storeLogout, accessToken: session.accessToken }) },
}));

const { signOut } = await import("./signOut");
const { attemptFor, attemptsOn, rememberNetwork, settleAttempt, startAttempt } =
  await import("@/lib/market/purchaseAttempt");
const { writeSellDraft } = await import("@/lib/market/sellDraft");

beforeEach(() => {
  logoutRequest.mockReset();
  storeLogout.mockReset();
});

/**
 * T210 — pazar yerinin tarayıcıda tuttukları: satış taslağı, seçilen ağ, sipariş
 * denemeleri. Çıkışta silinir; yalnız sonucu bilinmeyen sipariş isteği kalır.
 */
describe("signOut ve pazar yeri", () => {
  const LISTING = "7c9e6679-7425-40de-944b-e07fc1f90ae7";
  const terms = (totalAmount: string) => ({
    price: "50.00",
    commissionRate: 0.02,
    commissionAmount: "1.00",
    networkFeeAmount: "0.00",
    totalAmount,
  });
  const tokenOf = (sub: string) => `h.${btoa(JSON.stringify({ sub }))}.s`;

  beforeEach(() => {
    localStorage.clear();
    sessionStorage.clear();
    logoutRequest.mockResolvedValue(undefined);
    session.accessToken = tokenOf("u1");
    storeLogout.mockImplementation(() => (session.accessToken = null));
  });

  it("taslak, seçilen ağ ve sonucu bilinen denemeler silinir", async () => {
    writeSellDraft({
      userId: "u1",
      step: "price",
      items: [{ assetId: "11", price: "50" }],
      networks: null,
    });
    rememberNetwork(LISTING, "TRON");
    settleAttempt(attemptFor("u1", LISTING, "TRON", terms("51.00")), "placed", "o1");
    await signOut();
    expect({ ...sessionStorage }).toEqual({});
    expect(attemptsOn("u1", LISTING)).toEqual([]);
  });

  it("sonucu bilinmeyen istek kalır: yeniden girince aynı kimlikle sorulur", async () => {
    const { attempt } = startAttempt(attemptFor("u1", LISTING, "TRON", terms("51.00")));
    await signOut();
    expect(attemptFor("u1", LISTING, "TRON", terms("51.00")).id).toBe(attempt.id);
  });

  it("başka hesabın denemesine dokunulmaz", async () => {
    attemptFor("u2", LISTING, "TRON", terms("51.00"));
    await signOut();
    expect(attemptsOn("u2", LISTING)).toHaveLength(1);
  });
});

describe("signOut", () => {
  it("sunucudaki oturumu da kapatır — A8 çağrılır", async () => {
    logoutRequest.mockResolvedValue(undefined);
    await signOut();
    expect(logoutRequest).toHaveBeenCalledTimes(1);
    expect(storeLogout).toHaveBeenCalledTimes(1);
  });

  it("A8 patlasa bile yerel oturum kapanır — kullanıcı mahsur kalmaz", async () => {
    logoutRequest.mockRejectedValue(new Error("network down"));
    await expect(signOut()).resolves.toBeUndefined();
    expect(storeLogout).toHaveBeenCalledTimes(1);
  });

  it("yerel temizlik sunucu cevabından SONRA yapılır — çağrı tokensiz gitmez", async () => {
    const order: string[] = [];
    logoutRequest.mockImplementation(async () => {
      order.push("a8");
    });
    storeLogout.mockImplementation(() => {
      order.push("local");
    });
    await signOut();
    expect(order).toEqual(["a8", "local"]);
  });
});
