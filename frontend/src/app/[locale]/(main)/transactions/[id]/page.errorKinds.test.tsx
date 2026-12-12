import { Suspense } from "react";
import { describe, it, expect, vi, beforeEach, afterEach } from "vitest";
import { cleanup, render, screen } from "@testing-library/react";
import { NextIntlClientProvider } from "next-intl";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import messages from "@/i18n/messages/en.json";
import { ApiError } from "@/lib/api/client";
import TransactionDetailPage from "./page";

/**
 * T172i S3-2 (tur Orta 4 ve 5) — işlem sayfasında hata türü metni belirler:
 * 429 ile çevrimdışı aynı genel cümleyi vermez. Önce sayfa başlığı ve metni
 * elle "genel hata" diye veriyordu; bileşen türü bilse de ekrana çıkmıyordu.
 */

vi.mock("next/navigation", () => ({
  useRouter: () => ({ replace: vi.fn(), push: vi.fn(), back: vi.fn(), refresh: vi.fn() }),
  usePathname: () => "/en/transactions/tx-1",
  useSearchParams: () => new URLSearchParams(),
  useParams: () => ({ locale: "en" }),
  redirect: vi.fn(),
  permanentRedirect: vi.fn(),
  notFound: vi.fn(),
}));

const { useTransactionDetail } = vi.hoisted(() => ({ useTransactionDetail: vi.fn() }));
vi.mock("@/lib/hooks/useTransactionDetail", () => ({ useTransactionDetail }));
vi.mock("@/lib/hooks/useMyProfile", () => ({
  useMyProfile: () => ({ data: undefined, isLoading: false, isError: false }),
}));
vi.mock("@/lib/hooks/useTransactionRealtime", () => ({ useTransactionRealtime: vi.fn() }));

function failWith(error: unknown) {
  useTransactionDetail.mockReturnValue({
    data: undefined,
    error,
    isLoading: false,
    isError: true,
    refetch: vi.fn(),
  });
}

function apiError(status: number, retryAfterSeconds: number | null = null) {
  return new ApiError(
    { code: "X", message: "x", details: null } as never,
    "trace",
    status,
    retryAfterSeconds,
  );
}

async function renderPage() {
  // React `use` bir sözü önceden çözülmüş işaretlenmişse beklemeden okur.
  const params = Object.assign(Promise.resolve({ id: "tx-1" }), {
    status: "fulfilled",
    value: { id: "tx-1" },
  });
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={queryClient}>
      <NextIntlClientProvider locale="en" messages={messages}>
        <Suspense fallback={null}>
          <TransactionDetailPage params={params} />
        </Suspense>
      </NextIntlClientProvider>
    </QueryClientProvider>,
  );
  return screen.findByRole("alert");
}

beforeEach(() => useTransactionDetail.mockReset());
afterEach(cleanup);

describe("TransactionDetailPage — hata türleri", () => {
  it("429 hız sınırı metnini gösterir", async () => {
    failWith(apiError(429, 30));
    const alert = await renderPage();
    expect(alert).toHaveAttribute("data-error-kind", "rateLimited");
    expect(screen.getByText(messages.errorState.rateLimited.title)).toBeInTheDocument();
    expect(screen.queryByText(messages.errorState.offline.title)).not.toBeInTheDocument();
  });

  it("çevrimdışında bağlantı metnini gösterir, 429 metnini değil", async () => {
    failWith(new TypeError("Failed to fetch"));
    const alert = await renderPage();
    expect(alert).toHaveAttribute("data-error-kind", "offline");
    expect(screen.getByText(messages.errorState.offline.title)).toBeInTheDocument();
    expect(screen.queryByText(messages.errorState.rateLimited.title)).not.toBeInTheDocument();
  });

  it("500'de sunucu metnini gösterir", async () => {
    failWith(apiError(500));
    const alert = await renderPage();
    expect(alert).toHaveAttribute("data-error-kind", "server");
    expect(screen.getByText(messages.errorState.server.title)).toBeInTheDocument();
  });

  it("404'te sayfanın kendi bulunamadı metnini verir", async () => {
    failWith(apiError(404));
    const alert = await renderPage();
    expect(alert).toHaveAttribute("data-error-kind", "notFound");
    expect(screen.getByText(messages.transactionDetail.errors.notFound.title)).toBeInTheDocument();
  });
});
