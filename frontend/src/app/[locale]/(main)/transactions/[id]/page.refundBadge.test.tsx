import { Suspense } from "react";
import { describe, it, expect, vi, afterEach } from "vitest";
import { cleanup, render, screen } from "@testing-library/react";
import { NextIntlClientProvider } from "next-intl";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { StatusBadge } from "@/components/common";
import en from "@/i18n/messages/en.json";
import es from "@/i18n/messages/es.json";
import tr from "@/i18n/messages/tr.json";
import zh from "@/i18n/messages/zh.json";
import type {
  TransactionDetailCancelInfo,
  TransactionDetailResponse,
} from "@/lib/api/transactions";
import { StablecoinType, TransactionStatus } from "@/types/enums";
import TransactionDetailPage from "./page";

/**
 * T231 (⚠ PARA görünürlüğü) — the badge of a REFUNDED transaction says
 * "refunded" only once the refund is final on chain. It reads the same
 * `cancelInfo.refundStatus` as the cancellation box below it (T229).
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

const LOCALES = { tr, en, es, zh };
type Locale = keyof typeof LOCALES;
type Role = "buyer" | "seller" | null;

afterEach(cleanup);

function wrap(node: React.ReactNode, locale: Locale) {
  return render(
    <QueryClientProvider client={new QueryClient()}>
      <NextIntlClientProvider locale={locale} messages={LOCALES[locale]} timeZone="UTC">
        {node}
      </NextIntlClientProvider>
    </QueryClientProvider>,
  );
}

/** What 07 §7.5 sends; without a role (signed out) there is no `cancelInfo`. */
function badgeOnPage(
  locale: Locale,
  role: Role,
  refundStatus: TransactionDetailCancelInfo["refundStatus"],
  status: TransactionStatus = TransactionStatus.REFUNDED,
) {
  const party = { displayName: "Ali" };
  const data = {
    id: "00000000-0000-0000-0000-000000000231",
    status,
    userRole: role,
    item: { name: "AK-47 | Redline" },
    price: "100.00",
    stablecoin: StablecoinType.USDT,
    seller: party,
    buyer: role && party,
    cancelInfo: role && {
      cancelledBy: "ADMIN",
      reason: "test",
      cancelledAt: "2027-01-01T10:00:00Z",
      paymentRefunded: refundStatus === "CONFIRMED",
      refundStatus,
      statusAtCancellation: TransactionStatus.ITEM_DELIVERED,
    },
    availableActions: {},
  } as unknown as TransactionDetailResponse;
  useTransactionDetail.mockReturnValue({ data, isLoading: false, isError: false, error: null });
  const params = Object.assign(Promise.resolve({ id: data.id }), {
    status: "fulfilled",
    value: { id: data.id },
  });
  wrap(
    <Suspense fallback={null}>
      <TransactionDetailPage params={params} />
    </Suspense>,
    locale,
  );
  const text = screen.getByTestId("tx-status-badge").textContent;
  cleanup();
  return text;
}

describe.each(Object.keys(LOCALES) as Locale[])("REFUNDED badge on the page (%s)", (locale) => {
  const messages = LOCALES[locale];

  it.each(["buyer", "seller"] as const)("%s: follows cancelInfo.refundStatus", (role) => {
    const done = messages.statusRole[role].REFUNDED;
    expect(badgeOnPage(locale, role, "CONFIRMED")).toBe(done);
    for (const state of ["NOT_OPENED", "PENDING", "FAILED"] as const) {
      const text = badgeOnPage(locale, role, state);
      expect(text).toBe(messages.statusRefund[state]);
      expect(text).not.toBe(done);
    }
  });

  it("a signed-out viewer is not told where the refund stands, so nothing is claimed", () => {
    const text = badgeOnPage(locale, null, undefined);
    expect(text).toBe(messages.statusRefund.UNKNOWN);
    expect(text).not.toBe(messages.status.REFUNDED);
  });

  it("other cancellations and the lists keep their label", () => {
    const status = TransactionStatus.CANCELLED_SELLER;
    expect(badgeOnPage(locale, "buyer", "PENDING", status)).toBe(messages.statusRole.buyer[status]);
    wrap(<StatusBadge status={TransactionStatus.REFUNDED} role="buyer" testId="row" />, locale);
    expect(screen.getByTestId("row")).toHaveTextContent(messages.statusRole.buyer.REFUNDED);
  });
});
