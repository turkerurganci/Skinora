import { describe, it, expect, vi, afterEach } from "vitest";
import { cleanup, render, screen } from "@testing-library/react";
import { NextIntlClientProvider } from "next-intl";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import en from "@/i18n/messages/en.json";
import tr from "@/i18n/messages/tr.json";
import es from "@/i18n/messages/es.json";
import zh from "@/i18n/messages/zh.json";
import { PRIVACY_SECTIONS, SUPPORT_SECTIONS, TERMS_SECTIONS } from "@/lib/legal/sections";
import { BuyerExchangeNotice } from "@/components/masak/BuyerExchangeNotice";
import { MasakHelpSection } from "@/components/masak/MasakHelpSection";
import { LegalPage } from "./LegalPage";

/**
 * T229 — the texts as they read once the owner approves them without the
 * operator's details (`LEGAL_TEXT_APPROVED`, closed in the repo). Mocks only
 * the switch; the operator record stays as it is today: empty.
 */
vi.mock("@/lib/legal/operator", async (importOriginal) => {
  const actual = await importOriginal<typeof import("@/lib/legal/operator")>();
  const info = actual.OPERATOR_INFO;
  return {
    ...actual,
    LEGAL_TEXT_APPROVED: true,
    operatorMode: () => actual.operatorMode(info, true),
    operatorMessageValues: (pending: string) =>
      actual.operatorMessageValues(pending, info, actual.operatorMode(info, true)),
  };
});
vi.mock("@/components/layout/Footer", () => ({ Footer: () => null }));
vi.mock("@/components/layout/Header", () => ({ Header: () => null }));

const LOCALES = { tr, en, es, zh };
const PAGES = [
  ["legal.terms", TERMS_SECTIONS],
  ["legal.privacy", PRIVACY_SECTIONS],
  ["legal.support", SUPPORT_SECTIONS],
] as const;
/** Words that only a draft may contain: the marker, a raw value, the trial launch. */
const DRAFT_ONLY =
  /\[[^\]]*\]|\{|\}|undefined|TASLAK|deneme yayını|DRAFT|trial launch|BORRADOR|lanzamiento de prueba|草案|试运行/;

function wrap(node: React.ReactNode, locale: keyof typeof LOCALES) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <NextIntlClientProvider locale={locale} messages={LOCALES[locale]} timeZone="UTC">
        {node}
      </NextIntlClientProvider>
    </QueryClientProvider>,
  );
}

afterEach(cleanup);

describe("legal pages published without the operator's details", () => {
  describe.each(Object.keys(LOCALES) as (keyof typeof LOCALES)[])("%s", (locale) => {
    it.each(PAGES)("%s: no DRAFT notice, no marker, no dangling sentence", (namespace, keys) => {
      wrap(<LegalPage namespace={namespace} sectionKeys={keys} />, locale);
      expect(screen.queryByTestId("legal-draft-notice")).toBeNull();
      const main = document.querySelector("main")!;
      expect(main.textContent).not.toMatch(DRAFT_ONLY);
      // A removed sentence leaves no doubled space or punctuation behind.
      expect(main.textContent).not.toMatch(/ {2}|\.\.|。。|: \.|：。/);
      const block = screen.getByTestId("legal-operator-block");
      expect(block.querySelectorAll("dt")).toHaveLength(1);
      expect(block).toHaveTextContent("support@getskinora.com");
      expect(block).toHaveTextContent(LOCALES[locale].legal.operator.contactHeading);
    });

    it("the MASAK notes drop the line that needs the legal name and address", () => {
      wrap(<BuyerExchangeNotice variant="full" />, locale);
      expect(screen.queryByTestId("masak-buyer-entity")).toBeNull();
      expect(screen.getByTestId("masak-buyer-declare")).toBeInTheDocument();
      cleanup();
      wrap(<MasakHelpSection />, locale);
      expect(screen.queryByTestId("masak-seller-entity")).toBeNull();
      expect(document.body.textContent).not.toMatch(DRAFT_ONLY);
    });
  });

  it.each([
    ["tr", "Uygulanacak hukuk"],
    ["en", "Governing law"],
    ["es", "Ley aplicable"],
    ["zh", "适用法律"],
  ] as const)(
    "%s: the heading drops the court together with the sentence (T231)",
    (locale, text) => {
      wrap(<LegalPage namespace="legal.terms" sectionKeys={TERMS_SECTIONS} showContents />, locale);
      // The heading and its line in the contents list; both are numbered.
      for (const at of ["#governingLaw h2", 'a[href="#governingLaw"]']) {
        expect(document.querySelector(at)!.textContent).toMatch(new RegExp(`^\\d+\\.?${text}$`));
      }
    },
  );

  it("terms (TR): the law stays, the court clause is gone, the consumer's rights stay", () => {
    wrap(<LegalPage namespace="legal.terms" sectionKeys={TERMS_SECTIONS} />, "tr");
    const law = document.getElementById("governingLaw");
    expect(law).toHaveTextContent(
      "Bu Sözleşme'ye Türkiye Cumhuriyeti hukuku uygulanır. Tüketici olarak hareket eden",
    );
    expect(law).not.toHaveTextContent("yetkilidir");
    expect(document.querySelector("main")).not.toHaveTextContent("İşletmeci:");
  });
});
