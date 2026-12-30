import { afterEach, describe, expect, it, vi } from "vitest";
import { cleanup, render, screen } from "@testing-library/react";
import { NextIntlClientProvider } from "next-intl";
import en from "@/i18n/messages/en.json";
import es from "@/i18n/messages/es.json";
import tr from "@/i18n/messages/tr.json";
import zh from "@/i18n/messages/zh.json";
import { MARKETPLACE_TEXT_IN_FORCE } from "@/lib/legal/operator";
import { PRIVACY_SECTIONS, TERMS_SECTIONS, visibleSections } from "@/lib/legal/sections";
import { LegalPage } from "./LegalPage";

vi.mock("@/components/layout/Footer", () => ({ Footer: () => null }));
vi.mock("@/components/layout/Header", () => ({ Header: () => null }));
vi.mock("./OperatorInfoBlock", () => ({ OperatorInfoBlock: () => null }));

afterEach(cleanup);

/** T208 kriter 10 — pazar yeri bölümü taslaktır ve yalnız pazar yeri açıkken çizilir. */
describe("legal texts of the marketplace", () => {
  it("are part of the pages only while the marketplace is open", () => {
    for (const keys of [TERMS_SECTIONS, PRIVACY_SECTIONS]) {
      expect(visibleSections(keys, true)).toEqual([...keys]);
      expect(visibleSections(keys, false)).toEqual(keys.filter((k) => k !== "marketplace"));
      expect(visibleSections(keys, false)).toHaveLength(keys.length - 1);
    }
  });

  it.each([["tr", tr] as const, ["en", en] as const, ["es", es] as const, ["zh", zh] as const])(
    "are marked as a draft until the owner puts them in force (%s)",
    (locale, messages) => {
      expect(MARKETPLACE_TEXT_IN_FORCE).toBe(false);
      for (const [namespace, keys] of [
        ["legal.terms", TERMS_SECTIONS],
        ["legal.privacy", PRIVACY_SECTIONS],
      ] as const) {
        render(
          <NextIntlClientProvider locale={locale} messages={messages} timeZone="UTC">
            <LegalPage namespace={namespace} sectionKeys={visibleSections(keys, true)} />
          </NextIntlClientProvider>,
        );
        expect(screen.getByTestId("legal-marketplace-draft")).toHaveTextContent(
          messages.legal.marketplaceDraft,
        );
        cleanup();
      }
    },
  );

  it("say that the buyer's SteamID stays in the transaction record", () => {
    expect(tr.legal.privacy.sections.dataRetention.body).toContain(
      "alıcısı olduğunuz işlemlerde Steam ID'niz işlem kaydından silinmez",
    );
    for (const messages of [tr, en, es, zh]) {
      expect(messages.legal.privacy.sections.dataRetention.body).toMatch(/Steam ?ID/);
      expect(messages.legal.privacy.sections.marketplace.body).toMatch(/Steam ?ID/);
    }
  });
});
