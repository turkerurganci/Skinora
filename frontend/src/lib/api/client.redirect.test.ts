import { describe, expect, it } from "vitest";
import { buildLoginRedirect } from "./client";

// T172i — tur Orta 26: oturum düşünce kullanıcı bağlamını kaybediyordu
// (`/auth/login`'e çıplak, yerelsiz yönlendirme; returnUrl yok).
describe("buildLoginRedirect", () => {
  it("yerel ayarı korur, dönüş adresini ve sebebi taşır", () => {
    expect(buildLoginRedirect("/tr/transactions/abc", "?tab=pay")).toBe(
      "/tr/auth/login?returnUrl=%2Ftr%2Ftransactions%2Fabc%3Ftab%3Dpay&reason=expired",
    );
  });

  it("yerel ayarsız yolda varsayılan dile düşer", () => {
    expect(buildLoginRedirect("/dashboard", "")).toBe(
      "/en/auth/login?returnUrl=%2Fdashboard&reason=expired",
    );
  });
});
