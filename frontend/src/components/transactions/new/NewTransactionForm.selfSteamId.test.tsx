import { describe, it, expect, vi, beforeEach, afterEach } from "vitest";
import { cleanup, render, screen } from "@testing-library/react";
import { NextIntlClientProvider } from "next-intl";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import en from "@/i18n/messages/en.json";
import tr from "@/i18n/messages/tr.json";
import es from "@/i18n/messages/es.json";
import zh from "@/i18n/messages/zh.json";
import { BlockchainNetwork, BuyerIdentificationMethod, StablecoinType } from "@/types/enums";
import type { EligibilityResponse, TransactionParamsResponse } from "@/lib/api/transactions";
import { WIZARD_DRAFT_STORAGE_KEY } from "@/lib/transactions/wizardDraft";
import { NewTransactionForm } from "./NewTransactionForm";

/**
 * T172i K1 — step 3 refuses the seller's own Steam ID before submit (the
 * backend refuses it too: 422 SELF_TRADE_NOT_ALLOWED / 403 NOT_A_PARTY).
 */

const OWN_STEAM_ID = "76561198000000001";
const OTHER_STEAM_ID = "76561198000000002";

vi.mock("@/lib/api/transactions", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@/lib/api/transactions")>()),
  createTransaction: vi.fn(),
}));
vi.mock("@/lib/hooks/useMyProfile", () => ({
  useMyProfile: () => ({
    isLoading: false,
    isError: false,
    data: {
      steamId: "76561198000000001",
      wallets: [
        {
          network: "TRON",
          type: "PAYOUT",
          address: "TUEZSdKsoDHQMeZwihtdoBiN46zxhGWYdH",
          changedAt: null,
        },
      ],
    },
    refetch: vi.fn(),
  }),
}));
vi.mock("@/lib/hooks/useSteamInventory", () => ({
  useSteamInventory: () => ({
    data: undefined,
    isLoading: false,
    isError: false,
    refetch: vi.fn(),
  }),
}));
vi.mock("next/navigation", async (importOriginal) => ({
  ...(await importOriginal<typeof import("next/navigation")>()),
  useRouter: () => ({ push: vi.fn(), replace: vi.fn() }),
  usePathname: () => "/en/transactions/new",
  useSearchParams: () => new URLSearchParams("step=3"),
}));

const ELIGIBLE: EligibilityResponse = {
  eligible: true,
  mobileAuthenticatorActive: true,
  concurrentLimit: { current: 0, max: 5 },
  cancelCooldown: { active: false, expiresAt: null },
  newAccountLimit: { isNewAccount: false, current: null, max: null },
};

const PARAMS: TransactionParamsResponse = {
  minPrice: "1.00",
  maxPrice: "10000.00",
  commissionRate: 0.02,
  paymentTimeout: { minHours: 1, maxHours: 72, defaultHours: 24 },
  openLinkEnabled: true,
  supportedStablecoins: [StablecoinType.USDT],
  supportedNetworks: [BlockchainNetwork.TRON],
};

function seedDraft(buyerSteamId: string) {
  window.sessionStorage.setItem(
    WIZARD_DRAFT_STORAGE_KEY,
    JSON.stringify({
      item: { assetId: "1", name: "AK-47 | Redline", tradeable: true },
      stablecoin: "USDT",
      price: "20.00",
      paymentTimeoutHours: 24,
      method: BuyerIdentificationMethod.STEAM_ID,
      buyerSteamId,
    }),
  );
}

function renderForm(messages: object = en, locale: "en" | "tr" | "es" | "zh" = "en") {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <NextIntlClientProvider locale={locale} messages={messages}>
        <NewTransactionForm eligibility={ELIGIBLE} params={PARAMS} />
      </NextIntlClientProvider>
    </QueryClientProvider>,
  );
}

function nextButton(label: string) {
  return screen.getByRole("button", { name: label });
}

beforeEach(() => window.sessionStorage.clear());
afterEach(cleanup);

describe("NewTransactionForm — own Steam ID (T172i K1)", () => {
  it("shows the warning and keeps step 3 closed for the seller's own Steam ID", async () => {
    seedDraft(OWN_STEAM_ID);
    renderForm();
    expect(await screen.findByText("You cannot enter your own Steam ID.")).toBeTruthy();
    expect(screen.getByDisplayValue(OWN_STEAM_ID).getAttribute("aria-invalid")).toBe("true");
    expect((nextButton(en.newTransaction.nav.next) as HTMLButtonElement).disabled).toBe(true);
  });

  it("lets another Steam ID through", async () => {
    seedDraft(OTHER_STEAM_ID);
    renderForm();
    await screen.findByDisplayValue(OTHER_STEAM_ID);
    expect(screen.queryByText("You cannot enter your own Steam ID.")).toBeNull();
    expect((nextButton(en.newTransaction.nav.next) as HTMLButtonElement).disabled).toBe(false);
  });

  it.each([
    ["tr", tr],
    ["es", es],
    ["zh", zh],
  ] as const)("the warning is translated (%s)", async (locale, messages) => {
    seedDraft(OWN_STEAM_ID);
    renderForm(messages, locale);
    const text = messages.newTransaction.step3.buyer.steamId.errors.self;
    expect(text).not.toBe(en.newTransaction.step3.buyer.steamId.errors.self);
    expect(await screen.findByText(text)).toBeTruthy();
  });
});
