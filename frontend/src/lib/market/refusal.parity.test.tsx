import { readFileSync } from "node:fs";
import { resolve } from "node:path";
import { afterEach, describe, expect, it } from "vitest";
import { cleanup, render, screen } from "@testing-library/react";
import { NextIntlClientProvider, useTranslations } from "next-intl";
import en from "@/i18n/messages/en.json";
import es from "@/i18n/messages/es.json";
import tr from "@/i18n/messages/tr.json";
import zh from "@/i18n/messages/zh.json";
import { RefusalText } from "@/components/market/RefusalText";
import { CHECKOUT_CODES } from "./checkout";
import { readRefusal } from "./refusal";
import {
  HIDDEN_REASONS,
  PUBLISH_OUTCOMES,
  REVIEW_REASONS,
  ROW_REASONS,
  SELL_ERRORS,
  SELLER_BLOCKERS,
  UNSELLABLE_REASONS,
} from "./sell";

/**
 * T210 — S27 and S28 write a text of their own for every code 07 gives them. The
 * lists are compared with the document itself: a code added to a table without a
 * text on the screen, or the other way round, fails here.
 */

afterEach(cleanup);

const api = readFileSync(resolve(process.cwd(), "../Docs/07_API_DESIGN.md"), "utf8");
const part = (from: string, to: string) => {
  const start = api.indexOf(from);
  const end = api.indexOf(to, start + from.length);
  expect(start, from).toBeGreaterThan(0);
  expect(end, to).toBeGreaterThan(start);
  return api.slice(start, end);
};
const codesIn = (text: string) => [...text.matchAll(/`([A-Z][A-Z0-9_]{3,})`/g)].map((m) => m[1]);
/** Codes in the first cell of each table row. */
const tableCodes = (text: string) =>
  text
    .split("\n")
    .filter((line) => line.startsWith("| `"))
    .flatMap((line) => codesIn(line.split("|")[1]));
const sorted = (codes: Iterable<string>) => [...new Set(codes)].sort();

const SELLING = part("### 13.5 ", "### 13.6 ");
const ORDERING = part("#### MK5 ", "**`nextOffer`:**");
// What every marketplace endpoint may answer (07 §2, §13.1), outside the tables.
const COMMON = ["RATE_LIMIT_EXCEEDED", "VALIDATION_ERROR", "ACCOUNT_SUSPENDED"];

describe("codes of 07 §13.5–§13.7", () => {
  it("S28 knows exactly the refusals of MK5 and MK19", () => {
    expect(sorted(Object.keys(CHECKOUT_CODES))).toEqual(
      sorted([...tableCodes(ORDERING), ...COMMON, "REQUEST_ID_REUSED"]),
    );
    expect(ORDERING).toContain("`REQUEST_ID_REUSED`");
  });

  it("S27 knows exactly the blockers of the seller", () => {
    expect(sorted(SELLER_BLOCKERS)).toEqual(sorted(tableCodes(part("### 13.5 ", "#### MK6 "))));
  });

  it("S27 knows exactly the other refusals of MK6 and MK8", () => {
    const errors = SELLING.split("\n").filter((line) => line.startsWith("- **Hatalar:**"));
    expect(errors).toHaveLength(2);
    expect(sorted(SELL_ERRORS)).toEqual(
      sorted([...errors.flatMap(codesIn), ...COMMON, "NETWORK_NOT_SELLABLE"]),
    );
    expect(SELLING).toContain("422 `NETWORK_NOT_SELLABLE`");
  });

  it("why an item cannot be chosen, what became of it and why", () => {
    const line = (text: string, start: string) =>
      text.split("\n").find((l) => l.startsWith(start)) ?? "";
    expect(sorted(UNSELLABLE_REASONS)).toEqual(
      sorted(codesIn(line(SELLING, "- `unsellableReason`:"))),
    );
    const outcomes = part("| `outcome` | Ek alan |", "- 201 değil 200");
    expect(sorted(PUBLISH_OUTCOMES)).toEqual(sorted(tableCodes(outcomes)));
    expect(sorted(ROW_REASONS)).toEqual(
      sorted(codesIn(line(outcomes, "| `NOT_PUBLISHED`")).slice(1)),
    );
    expect(sorted(REVIEW_REASONS)).toEqual(
      sorted(codesIn(line(outcomes, "| `IN_REVIEW`")).slice(1)),
    );
    const hidden = part("**Gizlenme nedenleri", "Yalnız `NO_RESPONSE`");
    // "MK13" and "T191" are not codes; everything else in the two rows is.
    expect(sorted(HIDDEN_REASONS)).toEqual(sorted(codesIn(hidden)));
  });
});

const LANGUAGES = { tr, en, es, zh };

describe.each(Object.entries(LANGUAGES))("texts in %s", (locale, messages) => {
  const { marketSell, marketCheckout } = messages;

  it("every code has its own text", () => {
    const own = (texts: Record<string, string>, codes: readonly string[]) => {
      for (const code of codes) {
        expect(texts[code], code).toBeTruthy();
        expect(texts[code], code).not.toBe(texts.other);
      }
      expect(sorted(Object.keys(texts).filter((key) => key !== "other"))).toEqual(sorted(codes));
    };
    own(marketCheckout.refusal, Object.keys(CHECKOUT_CODES));
    own(marketSell.refusal, [...SELLER_BLOCKERS, ...SELL_ERRORS]);
    own(marketSell.unsellable, UNSELLABLE_REASONS);
    own(marketSell.notPublished, ROW_REASONS);
    own(marketSell.hidden, HIDDEN_REASONS);
    own(marketSell.review, REVIEW_REASONS);
    own(marketSell.result.outcome, PUBLISH_OUTCOMES);
  });

  function Text({ area, code, details }: { area: "s" | "c"; code: string; details: unknown }) {
    const sell = useTranslations("marketSell.refusal");
    const checkout = useTranslations("marketCheckout.refusal");
    return <RefusalText t={area === "s" ? sell : checkout} refusal={readRefusal(code, details)} />;
  }
  const show = (area: "s" | "c", code: string, details: unknown = null) => {
    cleanup();
    render(
      <NextIntlClientProvider
        locale={locale as "tr"}
        messages={messages}
        onError={(error) => {
          throw error;
        }}
      >
        <p data-testid="text">
          <Text area={area} code={code} details={details} />
        </p>
      </NextIntlClientProvider>,
    );
    return screen.getByTestId("text").textContent ?? "";
  };

  it("every text can be written with and without details", () => {
    const full = {
      retryAfterSeconds: 90,
      limit: 3,
      remainingDays: 4,
      network: "TRON",
      bannedUntil: new Date(Date.now() + 3 * 3_600_000 + 30_000).toISOString(),
    };
    const all = [
      ...Object.keys(CHECKOUT_CODES).map((code) => ["c", code] as const),
      ...[...SELLER_BLOCKERS, ...SELL_ERRORS].map((code) => ["s", code] as const),
    ];
    for (const [area, code] of all) {
      for (const details of [null, full]) {
        const text = show(area, code, details);
        expect(text.length, code).toBeGreaterThan(3);
        expect(text, code).not.toMatch(/[{}<>]|refusal\.|undefined|null|NaN/);
        expect(text, code).not.toContain(code);
      }
    }
  });

  it("an unknown code is never written, a general text is", () => {
    expect(show("c", "SOMETHING_NEW")).toBe(marketCheckout.refusal.other);
    expect(show("s", "SOMETHING_NEW")).toBe(marketSell.refusal.other);
    expect(show("c", "toString")).toBe(marketCheckout.refusal.other);
  });
});
