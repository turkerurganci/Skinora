import { describe, it, expect } from "vitest";
import tr from "@/i18n/messages/tr.json";
import en from "@/i18n/messages/en.json";
import es from "@/i18n/messages/es.json";
import zh from "@/i18n/messages/zh.json";

/**
 * T172m — "Teslim Aldım" copy guard, all four locales.
 *
 * Since T172g the buyer's confirmation records the delivery and opens the
 * settlement window; the seller is paid only after Steam's trade protection has
 * ended and the item is seen still with the buyer. Before T172m the dialog, the
 * hint, the terms' delivery section and the support FAQ still said the
 * confirmation releases the payment, and the hidden-inventory notice said the
 * delivery could not be verified automatically. `check-i18n.mjs` proves the
 * locales agree with each other, not that they agree with the code — so the
 * pre-T172m sentences are pinned here and must not come back in any locale.
 */

const locales = { tr, en, es, zh } as const;

const staleSentences: Record<keyof typeof locales, string[]> = {
  tr: [
    "Onayladığınızda ödeme satıcıya aktarılacak",
    "onay ödemeyi satıcıya açar",
    "onay, satıcıya ödemenin yolunu açar",
    "envanter kanıtı üretilemez",
    "teslimatı otomatik doğrulayamıyoruz",
    "teslimatı otomatik doğrulayamayacağız",
    "doğrulanınca satıcıya aktarılması",
  ],
  en: [
    "Once you confirm, the payment is released to the seller",
    "confirming releases the payment to the seller",
    "the confirmation opens the way to the seller's payout",
    "inventory evidence cannot be produced",
    "we cannot verify the delivery automatically",
    "we will not be able to verify the delivery automatically",
    "passed to the seller once it is,",
  ],
  es: [
    "Al confirmar, el pago se libera al vendedor",
    "confirmar libera el pago al vendedor",
    "la confirmación abre el camino al pago del vendedor",
    "no se puede generar la prueba del inventario",
    "no podemos verificar la entrega automáticamente",
    "no podremos verificar la entrega automáticamente",
    "pasado al vendedor cuando se verifica,",
  ],
  zh: [
    "确认后款项将支付给卖家",
    "确认后付款将释放给卖家",
    "该确认会打开卖家付款的通道",
    "则无法产生库存证据",
    "我们无法自动验证交付",
    "核实后转给卖家，",
  ],
};

// T172m validation round 1 (S4-1): Skinora does not verify every delivery by
// itself — when the trace was already with the buyer at ready-check
// (`BuyerTraceAlreadyHeldAt`) or on an old trace-less transaction, the
// decision is the admin's. The hint must say "in most transactions".
const hintHedge: Record<keyof typeof locales, string> = {
  tr: "Çoğu işlemde",
  en: "In most transactions",
  es: "En la mayoría de las transacciones",
  zh: "大多数交易中",
};

// T172m validation round 1 (S4-3): the terms' guarantee no longer says the
// money goes to the seller as soon as delivery is verified; it names the
// settlement period (section "Settlement period and payout to the seller").
const settlementPeriodWord: Record<keyof typeof locales, string> = {
  tr: "mutabakat süresi",
  en: "settlement period",
  es: "período de liquidación",
  zh: "待结算期",
};

function texts(m: (typeof locales)[keyof typeof locales]): string[] {
  const buyer = m.transactionDetail.actions.paymentReceived.buyer;
  return [
    buyer.confirmModal.body,
    buyer.ctaHint,
    m.transactionDetail.actions.inventoryHidden.seller,
    m.transactionDetail.actions.inventoryHidden.buyer,
    m.legal.terms.sections.delivery.body,
    m.legal.support.sections.faq.body,
    m.legal.terms.sections.liability.body,
  ];
}

describe("Teslim Aldım copy (T172m)", () => {
  for (const [lang, messages] of Object.entries(locales) as [
    keyof typeof locales,
    (typeof locales)[keyof typeof locales],
  ][]) {
    it(`${lang}: no text says the confirmation pays the seller or that delivery cannot be verified`, () => {
      const all = texts(messages).join("\n");
      for (const stale of staleSentences[lang]) {
        expect(all).not.toContain(stale);
      }
    });

    it(`${lang}: the dialog and the hint are present`, () => {
      const [body, hint] = texts(messages);
      expect(body.length).toBeGreaterThan(40);
      expect(hint.length).toBeGreaterThan(20);
    });

    it(`${lang}: the hint does not claim every delivery is verified automatically`, () => {
      const [, hint] = texts(messages);
      expect(hint.startsWith(hintHedge[lang])).toBe(true);
    });

    it(`${lang}: the terms' guarantee pays the seller after the settlement period`, () => {
      const guarantee = messages.legal.terms.sections.liability.body.split("\n")[2];
      expect(guarantee).toContain(settlementPeriodWord[lang]);
    });

    it(`${lang}: the admin panel link has a label`, () => {
      expect(messages.nav.adminPanel.length).toBeGreaterThan(0);
    });
  }
});
