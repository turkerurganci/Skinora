import { describe, it, expect, vi, beforeEach, afterEach } from "vitest";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { NextIntlClientProvider } from "next-intl";
import messages from "@/i18n/messages/tr.json";
import { Header } from "./Header";

/**
 * F7a — `Session-NoSignOutInMainHeader`.
 *
 * Sıradan kullanıcı oturumunu arayüzden kapatamıyordu: `logout()`'un üç
 * çağıranı da bu başlığın DIŞINDAYDI (admin başlığı · askıya alınmış başlık ·
 * hesap kapatma sonrası). Altyapı hazırdı — `nav.signOut` dört dilde vardı —
 * eksik olan yalnız düğmeydi. Ortak bilgisayarda gerçek bir sorun.
 *
 * T172i — çıkış hesap menüsüne taşındı; anonim ziyaretçi oturum açmış
 * başlığını görmüyor (tur Orta 1).
 */

const { replace } = vi.hoisted(() => ({ replace: vi.fn() }));
vi.mock("next/navigation", () => ({
  useRouter: () => ({ replace, push: vi.fn() }),
  usePathname: () => "/tr/dashboard",
  useSearchParams: () => new URLSearchParams(),
  useParams: () => ({ locale: "tr" }),
  redirect: vi.fn(),
  permanentRedirect: vi.fn(),
  notFound: vi.fn(),
}));

const { signOut } = vi.hoisted(() => ({ signOut: vi.fn() }));
vi.mock("@/lib/auth/signOut", () => ({ signOut }));

const authState = vi.hoisted(() => ({ isAuthenticated: true, isAdmin: false }));
vi.mock("@/lib/stores/auth-store", () => ({
  useAuthStore: (selector: (s: Record<string, unknown>) => unknown) =>
    selector({
      displayName: "tester",
      avatarUrl: null,
      isAuthenticated: authState.isAuthenticated,
      isAdmin: authState.isAdmin,
    }),
}));

function renderHeader() {
  return render(
    <NextIntlClientProvider locale="tr" messages={messages}>
      <Header />
    </NextIntlClientProvider>,
  );
}

function openMenu() {
  fireEvent.click(screen.getByTestId("user-menu"));
}

beforeEach(() => {
  authState.isAuthenticated = true;
  authState.isAdmin = false;
  replace.mockClear();
  signOut.mockReset();
  signOut.mockResolvedValue(undefined);
});

afterEach(cleanup);

describe("Header — çıkış", () => {
  it("sıradan kullanıcı için hesap menüsünde çıkış düğmesi vardır", () => {
    renderHeader();
    openMenu();
    expect(screen.getByTestId("sign-out")).toBeInTheDocument();
  });

  it("düğme çevrilmiş metni taşır (tr: Çıkış)", () => {
    renderHeader();
    openMenu();
    expect(screen.getByTestId("sign-out")).toHaveTextContent(messages.nav.signOut);
  });

  it("tıklanınca signOut çağrılır — yalnız yerel temizlik değil", async () => {
    renderHeader();
    openMenu();
    fireEvent.click(screen.getByTestId("sign-out"));
    await waitFor(() => expect(signOut).toHaveBeenCalledTimes(1));
  });

  it("çıkıştan SONRA ana sayfaya gönderilir, oturum içi bir sayfada bırakılmaz", async () => {
    renderHeader();
    openMenu();
    fireEvent.click(screen.getByTestId("sign-out"));
    await waitFor(() => expect(replace).toHaveBeenCalledWith("/tr"));
  });
});

/**
 * T172m — backlog `FE-AdminPanelLinkInMainHeader`: süper admin girişten sonra
 * paneli bulamadı, adresi elle yazdı. Görünme kuralı AdminGuard ile aynı
 * (`isAdmin` = `isAdminRole(me.role)`, AuthInitializer); admin olmayanda bağlantı
 * hiç render edilmez — yalnız gizlenmez.
 */
describe("Header — yönetici paneli bağlantısı (T172m)", () => {
  it("admin rolünde başlıkta ve telefon menüsünde /tr/admin/dashboard bağlantısı vardır", () => {
    authState.isAdmin = true;
    renderHeader();

    const desktop = screen.getByTestId("nav-admin-panel");
    expect(desktop).toHaveAttribute("href", "/tr/admin/dashboard");
    expect(desktop).toHaveTextContent(messages.nav.adminPanel);

    openMenu();
    const mobile = screen.getByTestId("nav-admin-panel-mobile");
    expect(mobile).toHaveAttribute("href", "/tr/admin/dashboard");
    expect(mobile).toHaveTextContent(messages.nav.adminPanel);
  });

  it("admin olmayan kullanıcıda bağlantı DOM'da hiç yoktur (menü açıkken de)", () => {
    authState.isAdmin = false;
    renderHeader();
    expect(screen.queryByTestId("nav-admin-panel")).toBeNull();

    openMenu();
    expect(screen.queryByTestId("nav-admin-panel-mobile")).toBeNull();
    expect(screen.queryByText(messages.nav.adminPanel)).toBeNull();
    expect(document.querySelector('a[href="/tr/admin/dashboard"]')).toBeNull();
  });

  it("anonim ziyaretçide bağlantı yoktur", () => {
    authState.isAuthenticated = false;
    authState.isAdmin = true;
    renderHeader();
    expect(screen.queryByTestId("nav-admin-panel")).toBeNull();
  });
});

describe("Header — anonim ziyaretçi (T172i, tur Orta 1)", () => {
  it("bildirim, profil, ayarlar ve çıkış göstermez; giriş düğmesi gösterir", () => {
    authState.isAuthenticated = false;
    renderHeader();
    expect(screen.queryByTestId("nav-notifications")).toBeNull();
    expect(screen.queryByTestId("user-menu")).toBeNull();
    expect(screen.queryByTestId("sign-out")).toBeNull();
    expect(screen.getByTestId("header-sign-in")).toHaveTextContent(messages.nav.signIn);
  });
});
