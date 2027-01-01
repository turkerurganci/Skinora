import { describe, it, expect, vi, afterEach } from "vitest";
import { cleanup, render, screen } from "@testing-library/react";
import { NextIntlClientProvider } from "next-intl";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import en from "@/i18n/messages/en.json";
import tr from "@/i18n/messages/tr.json";
import es from "@/i18n/messages/es.json";
import zh from "@/i18n/messages/zh.json";
import {
  LEGAL_TEXT_DATE,
  OPERATOR_INFO,
  LEGAL_TEXT_APPROVED,
  REQUIRED_OPERATOR_FIELDS,
  SUPPORT_EMAIL,
  isOperatorInfoComplete,
  operatorMessageValues,
  operatorMode,
  type OperatorInfo,
} from "@/lib/legal/operator";
import { PRIVACY_SECTIONS, SUPPORT_SECTIONS, TERMS_SECTIONS } from "@/lib/legal/sections";
import { LegalBody } from "./LegalBody";
import { LegalPage } from "./LegalPage";

/**
 * T168 — legal texts (11 §F9 T168, owner decision 2026-10-21: no company yet;
 * texts complete, operator fields empty and marked, DRAFT label stays until
 * the operator's details are filled in).
 */

vi.mock("@/components/layout/Footer", () => ({ Footer: () => null }));
vi.mock("@/components/layout/Header", () => ({ Header: () => null }));

type Messages = typeof en;
const LOCALES = { tr, en, es, zh } as const satisfies Record<string, Messages>;
const PAGES = {
  terms: TERMS_SECTIONS,
  privacy: PRIVACY_SECTIONS,
  support: SUPPORT_SECTIONS,
} as const;

function wrap(
  node: React.ReactNode,
  messages: Messages = tr,
  locale: "tr" | "en" | "es" | "zh" = "tr",
) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <NextIntlClientProvider locale={locale} messages={messages} timeZone="UTC">
        {node}
      </NextIntlClientProvider>
    </QueryClientProvider>,
  );
}

afterEach(cleanup);

const FILLED: OperatorInfo = {
  legalName: "Örnek Teknoloji A.Ş.",
  address: "Örnek Mah. 1. Sok. No: 1, İstanbul",
  taxOffice: "Kadıköy",
  taxId: "1234567890",
  mersisNo: "",
  kepAddress: "",
  courtVenue: "İstanbul (Merkez)",
};

describe("operator record (single source)", () => {
  it("is empty today — owner decision 2026-10-21, no company yet", () => {
    for (const field of REQUIRED_OPERATOR_FIELDS) expect(OPERATOR_INFO[field]).toBe("");
    expect(isOperatorInfoComplete()).toBe(false);
  });

  it("is complete only when every required field is filled", () => {
    expect(isOperatorInfoComplete(FILLED)).toBe(true);
    expect(isOperatorInfoComplete({ ...FILLED, courtVenue: "  " })).toBe(false);
    // MERSİS and KEP are optional (a sole trader has neither).
    expect(isOperatorInfoComplete({ ...FILLED, mersisNo: "", kepAddress: "" })).toBe(true);
  });

  it("the texts stay a DRAFT until the owner approves them (T229, DEPLOY_RUNBOOK §O.3)", () => {
    expect(LEGAL_TEXT_APPROVED).toBe(false);
    expect(operatorMode()).toBe("draft");
  });

  it("approved without company details → unnamed; filled details always name the operator", () => {
    expect(operatorMode(OPERATOR_INFO, true)).toBe("unnamed");
    expect(operatorMode(FILLED, true)).toBe("named");
    expect(operatorMode(FILLED, false)).toBe("named");
  });

  it("empty fields become the pending marker, filled ones pass through", () => {
    const pending = operatorMessageValues("[P]");
    expect(pending.legalName).toBe("[P]");
    expect(pending.courtVenue).toBe("[P]");
    expect(pending.supportEmail).toBe("support@getskinora.com");
    const filled = operatorMessageValues("[P]", FILLED);
    expect(filled.legalName).toBe(FILLED.legalName);
    expect(filled.mersisNo).toBe("[P]");
  });

  it("one support domain: getskinora.com", () => {
    expect(SUPPORT_EMAIL).toBe("support@getskinora.com");
    for (const messages of Object.values(LOCALES)) {
      expect(JSON.stringify(messages)).not.toMatch(/skinora\.app/);
    }
  });
});

describe("LegalBody", () => {
  it("renders paragraphs, a lead-in line with its bullet list, and a numbered list", () => {
    render(
      <LegalBody
        text={"First paragraph.\n\nLead-in:\n- one\n- two\n\n1. step a\n2. step b\n\nLast."}
      />,
    );
    expect(screen.getByText("First paragraph.").tagName).toBe("P");
    expect(screen.getByText("Lead-in:").tagName).toBe("P");
    const bullets = screen.getByText("one").closest("ul");
    expect(bullets?.querySelectorAll("li")).toHaveLength(2);
    const steps = screen.getByText("step a").closest("ol");
    expect(steps?.querySelectorAll("li")).toHaveLength(2);
    expect(screen.getByText("step b").textContent).toBe("step b");
    expect(screen.getByText("Last.").tagName).toBe("P");
  });
});

describe("legal pages while the operator is unknown", () => {
  it("terms: DRAFT notice, pending marker in the intro and in the jurisdiction clause, operator block", () => {
    wrap(<LegalPage namespace="legal.terms" sectionKeys={TERMS_SECTIONS} showContents />);
    expect(screen.getByTestId("legal-draft-notice")).toHaveTextContent("TASLAKTIR");
    expect(screen.getByTestId("legal-last-updated")).toHaveTextContent("2026");
    const pending = tr.legal.operator.pending;
    expect(document.querySelector("main")).toHaveTextContent(`İşletmeci: ${pending}`);
    const law = document.getElementById("governingLaw");
    expect(law).toHaveTextContent("Türkiye Cumhuriyeti hukuku");
    expect(law).toHaveTextContent(`${pending} mahkemeleri ve icra daireleri yetkilidir`);
    for (const field of ["legalName", "address", "taxOffice", "taxId", "courtVenue"]) {
      expect(screen.getByTestId(`operator-${field}`)).toHaveTextContent(pending);
    }
    expect(screen.getByTestId("legal-operator-block")).toHaveTextContent("support@getskinora.com");
    // Contents list links every section.
    expect(
      screen.getByRole("navigation", { name: "İçindekiler" }).querySelectorAll("a"),
    ).toHaveLength(TERMS_SECTIONS.length);
  });

  it.each([
    ["tr", "Uygulanacak hukuk ve yetkili mahkeme"],
    ["en", "Governing law and jurisdiction"],
    ["es", "Ley aplicable y jurisdicción"],
    ["zh", "适用法律与管辖"],
  ] as const)("%s: the governing law heading still names the court (T231)", (locale, text) => {
    render(
      <QueryClientProvider client={new QueryClient()}>
        <NextIntlClientProvider locale={locale} messages={LOCALES[locale]} timeZone="UTC">
          <LegalPage namespace="legal.terms" sectionKeys={TERMS_SECTIONS} showContents />
        </NextIntlClientProvider>
      </QueryClientProvider>,
    );
    for (const at of ["#governingLaw h2", 'a[href="#governingLaw"]']) {
      expect(document.querySelector(at)!.textContent).toMatch(new RegExp(`^\\d+\\.?${text}$`));
    }
  });

  it("privacy: data controller is the operator (pending) and the KVKK rights are listed", () => {
    wrap(<LegalPage namespace="legal.privacy" sectionKeys={PRIVACY_SECTIONS} showContents />);
    expect(screen.getByTestId("legal-draft-notice")).toBeInTheDocument();
    const controller = document.getElementById("controller");
    expect(controller).toHaveTextContent(tr.legal.operator.pending);
    expect(controller).toHaveTextContent("support@getskinora.com");
    const rights = document.getElementById("yourRights");
    expect(rights?.querySelectorAll("li").length).toBeGreaterThanOrEqual(9);
    expect(rights).toHaveTextContent("Şartları kabul etmiyorum");
  });

  it("never renders a raw placeholder or a missing-key path", () => {
    for (const [page, keys] of Object.entries(PAGES)) {
      const { unmount } = wrap(
        <LegalPage namespace={`legal.${page}` as "legal.terms"} sectionKeys={keys} />,
      );
      const text = document.querySelector("main")?.textContent ?? "";
      expect(text).not.toMatch(/\{[a-zA-Z]+\}/);
      expect(text).not.toMatch(/sections\.[a-zA-Z]+\.(heading|body)/);
      unmount();
    }
  });
});

describe("catalogue — every locale carries the same legal structure", () => {
  const placeholders = (s: string) => [...s.matchAll(/\{(\w+)\}/g)].map((m) => m[1]).sort();
  const shape = (s: string) => ({
    bullets: s.split("\n").filter((l) => l.startsWith("- ")).length,
    steps: s.split("\n").filter((l) => /^\d+\.\s/.test(l)).length,
    placeholders: placeholders(s),
  });

  it.each(Object.entries(PAGES))(
    "%s: every listed section exists in all four locales",
    (page, keys) => {
      for (const messages of Object.values(LOCALES)) {
        const sections = (
          messages.legal as unknown as Record<string, { sections: Record<string, unknown> }>
        )[page].sections;
        expect(Object.keys(sections).sort()).toEqual([...keys].sort());
      }
    },
  );

  it.each(Object.entries(PAGES))(
    "%s: translations keep the Turkish list items and placeholders (TR is authoritative)",
    (page, keys) => {
      const get = (m: Messages) =>
        (
          m.legal as unknown as Record<
            string,
            { intro: string; sections: Record<string, { body: string }> }
          >
        )[page];
      for (const [loc, messages] of Object.entries(LOCALES)) {
        expect(shape(get(messages).intro), `${loc} ${page}.intro`).toEqual(shape(get(tr).intro));
        for (const key of keys) {
          expect(shape(get(messages).sections[key].body), `${loc} ${page}.${key}`).toEqual(
            shape(get(tr).sections[key].body),
          );
        }
      }
    },
  );
});

describe("terms — 02 §22 P2P clauses and the network rules (TR, authoritative)", () => {
  const s = tr.legal.terms.sections;
  it("no custody of the item; the platform guarantees the refund, not the delivery (02 §20.1)", () => {
    expect(s.serviceDescription.body).toMatch(/eşya hiçbir aşamada Skinora'ya geçmez/);
    expect(s.serviceDescription.body).toMatch(/garanti edemez/);
    expect(s.liability.body).toMatch(/alıcının parasının iadesidir/);
  });
  it("trade reversal: protected within the settlement window, Steam's own actions are the user's risk (02 §20.2, §4.5.1)", () => {
    expect(s.settlement.body).toMatch(/7 gün boyunca takas korumasında/);
    // T172g: settlement period 7 days (was 8); paid only after the protection
    // ends and two separate reads ≥ 10 min apart (02 §4.5.1; 60 before T172r).
    expect(s.settlement.body).toMatch(/en az 7 gün \(mutabakat süresi\)/);
    expect(s.settlement.body).not.toMatch(/8 gün/);
    expect(s.settlement.body).toMatch(/en az 10 dakika arayla iki ayrı okumada/);
    expect(s.liability.body).toMatch(/Steam'in kendi kararıyla yaptığı geri almalar/);
  });
  it("the parties see each other's Steam profile and the seller sees the buyer's trade URL (02 §22)", () => {
    expect(s.visibility.body).toMatch(/Steam profilini/);
    expect(s.visibility.body).toMatch(/trade URL/);
  });
  it("delivery window 12 hours (owner decision 2026-10-04)", () => {
    expect(s.delivery.body).toMatch(/12 saati vardır/);
  });
  it("networks: TRON + Ethereum, USDT only, wrong EVM network not auto-refunded", () => {
    expect(s.paymentAndNetworks.body).toMatch(/TRC-20/);
    expect(s.paymentAndNetworks.body).toMatch(/ERC-20/);
    expect(s.paymentAndNetworks.body).toMatch(/Başka token ve başka ağ kabul edilmez/);
    expect(s.paymentAndNetworks.body).toMatch(/otomatik iade edilmez/);
  });
  it("network fee deductions: TRON fee line, refund gas deducted from every refund (T149, T159a, T160b)", () => {
    expect(s.fees.body).toMatch(/TRON ağ ücreti/);
    expect(s.fees.body).toMatch(/Ethereum'da satıcı fiyatın tamamını alır/);
    expect(s.refunds.body).toMatch(/iade edilen tutar − iadenin ağ ücreti/);
    expect(s.refunds.body).toMatch(/Reddedilen ödemelerin/);
    expect(s.refunds.body).toMatch(/son ölçülen ücretten küçük olanı/);
  });
  it("MASAK note without a licence claim (T167)", () => {
    expect(s.masak.body).toMatch(/Bu kuralları borsanız uygular, Skinora değil/);
    expect(s.masak.body).toMatch(/hukuki tavsiye değildir/);
    for (const messages of Object.values(LOCALES)) {
      expect(JSON.stringify(messages.legal)).not.toMatch(/lisanslı|licensed|licenciad|持牌/i);
    }
  });
  it("governing law + competent court clause, venue is an operator field", () => {
    for (const messages of Object.values(LOCALES)) {
      expect(messages.legal.terms.sections.governingLaw.body).toContain("{courtVenue}");
    }
  });
  it("T168 fix S4-1/S4-2 — a single seller cancellation lowers reputation only (the ban needs repeated cancellations); the refund fee is shown on the transaction page", () => {
    // CancelCooldownEvaluator: the cooldown starts only past cancel_limit_count.
    expect(s.cancellation.body).not.toMatch(/yeni işlem açma yasağı/);
    expect(s.cancellation.body).toMatch(/Kısa sürede çok sayıda iptal/);
    // PAYMENT_REFUNDED carries no fee; the transaction page does.
    expect(s.refunds.body).toMatch(/Düşülen ücret işlem sayfasında/);
  });
  it("T169a — the refund fee is the platform's whole outlay (both networks) and deposit refunds have a daily limit", () => {
    expect(s.refunds.body).toMatch(/blok zinciri harcamasının tamamıdır/);
    expect(s.refunds.body).toMatch(/TRON'da ödeme adresinin açılışı/);
    expect(s.refunds.body).toMatch(/Ethereum'da ödeme adresine gönderilen ETH/);
    expect(s.refunds.body).toMatch(/iade tutarını aşamaz/);
    expect(s.refunds.body).toMatch(/herhangi bir 24 saatte/);
    expect(s.refunds.body).toMatch(/ağ başına 100 USDT/);
    expect(s.refunds.body).toMatch(/Bekleme iadenin tutarını değiştirmez/);
    for (const messages of Object.values(LOCALES)) {
      expect(messages.legal.terms.sections.refunds.body).toMatch(/100 USDT/);
    }
  });
  it("T168 fix B3 — the decline path is promised for an updated version too", () => {
    expect(s.suspension.body).toMatch(/güncellenmiş bir sürümünü kabul etmeden de/);
  });
  it("no hedging words in the Turkish legal texts (GUARDRAILS §5)", () => {
    expect(JSON.stringify(tr.legal)).not.toMatch(/muhtemelen|belki/i);
  });
});

describe("privacy — T172g: the buyer's Steam trade offer list is read, read-only (08 §2.4.1)", () => {
  it("every language says the offer list is read with the trade link and that no offer is created or sent", () => {
    const expected: Record<keyof typeof LOCALES, RegExp> = {
      // "." stands for the Turkish letters (ş, ö) of "oluşturmaz" / "göndermez".
      tr: /teklif listeniz[\s\S]*salt okurdur[\s\S]*takas teklifi olu.turmaz ve g.ndermez/,
      en: /trade offer inventory[\s\S]*read-only[\s\S]*does not create or send trade offers/,
      es: /inventario de ofertas de intercambio[\s\S]*solo lectura[\s\S]*no crea ni envía ofertas de intercambio/,
      zh: /交易报价库存[\s\S]*只读[\s\S]*不会创建或发送交易报价/,
    };
    for (const [loc, messages] of Object.entries(LOCALES)) {
      const key = loc as keyof typeof LOCALES;
      expect(messages.legal.privacy.sections.collectionMethod.body).toMatch(expected[key]);
      // The data list names the same read (protected items included).
      expect(messages.legal.privacy.sections.dataWeCollect.body).toMatch(
        loc === "tr"
          ? /teklif listenizdeki/
          : loc === "en"
            ? /trade offer inventory/
            : loc === "es"
              ? /inventario de ofertas de intercambio/
              : /交易报价库存/,
      );
    }
  });
});

describe("privacy — retention matches AccountLifecycleService + the login-log retention job (T168 fix B2)", () => {
  const p = tr.legal.privacy.sections;
  it("account deletion clears the device/IP data of the SESSION records (RefreshToken), not every log", () => {
    expect(p.dataRetention.body).toMatch(/oturum kayıtlarınızdaki cihaz ve IP bilgisi silinir/);
    expect(p.dataRetention.body).not.toMatch(/oturum kayıtlarınız \(cihaz ve IP bilgisi dahil\)/);
  });
  it("sign-in records (UserLoginLog) stay 1 year (retention.user_login_log_days = 365), also after deletion", () => {
    expect(p.dataRetention.body).toMatch(/Giriş kayıtları/);
    expect(p.dataRetention.body).toMatch(/1 yıl saklanır, sonra kalıcı olarak silinir/);
    expect(p.dataRetention.body).toMatch(/hemen silinmez/);
    // DeviceFingerprint is never written by LoginAuditService — not promised.
    expect(p.dataRetention.body).not.toMatch(/parmak izi/);
  });
});

describe("privacy — T172s: refused sign-ins and the visit log are stated plainly", () => {
  /** [section, pattern per language]; the text must keep up with the code. */
  const CLAIMS: [
    string,
    "dataWeCollect" | "dataRetention" | "cookies",
    Record<keyof typeof LOCALES, RegExp>,
  ][] = [
    [
      "a refused sign-in keeps time, IP, browser, country, reason and a confirmed Steam ID",
      "dataWeCollect",
      {
        tr: /Reddedilen giriş denemeleri:[^\n]*IP adresi, tarayıcı bilgisi, ülkesi, reddedilme sebebi[^\n]*Steam ID/,
        en: /Rejected sign-in attempts:[^\n]*IP address, browser information and country[^\n]*reason[^\n]*Steam ID/,
        es: /Intentos de inicio de sesión rechazados:[^\n]*dirección IP[^\n]*navegador y el país[^\n]*motivo[^\n]*Steam ID/,
        zh: /被拒绝的登录尝试：[^\n]*IP 地址、浏览器信息、国家[^\n]*原因[^\n]*Steam ID/,
      },
    ],
    [
      "visits: pages, buttons and errors, linked to the account; no IP, no typed content",
      "dataWeCollect",
      {
        tr: /hangi sayfalara girdiğiniz, hangi düğmelere bastığınız, gördüğünüz hatalar[^\n]*hesabınıza bağlıdır[^\n]*IP adresiniz bu kayıtlara yazılmaz ve yazdığınız içerik[^\n]*kaydedilmez/,
        en: /which pages you opened, which buttons you pressed, the errors you saw[^\n]*linked to your account[^\n]*IP address is not written[^\n]*what you type[^\n]*is not recorded/,
        es: /qué páginas abriste, qué botones pulsaste, los errores que viste[^\n]*se vinculan a tu cuenta[^\n]*IP no se escribe[^\n]*lo que escribes[^\n]*no se registra/,
        zh: /打开了哪些页面、点击了哪些按钮、看到了哪些错误[^\n]*与您的账户关联[^\n]*IP 地址不会写入[^\n]*输入的内容[^\n]*不会被记录/,
      },
    ],
    [
      "refused sign-ins 1 year, Steam ID removed with the account",
      "dataRetention",
      {
        tr: /Reddedilen giriş denemeleri de[^\n]*1 yıl[^\n]*Steam ID'niz hemen silinir/,
        en: /Rejected sign-in attempts are also kept for 1 year[^\n]*Steam ID is removed[^\n]*immediately/,
        es: /intentos de inicio de sesión rechazados también se conservan durante 1 año[^\n]*Steam ID se borra[^\n]*de inmediato/,
        zh: /被拒绝的登录尝试同样[^\n]*1 年[^\n]*Steam ID 会立即被清除/,
      },
    ],
    [
      "visits 180 days, link to the account removed with the account",
      "dataRetention",
      {
        tr: /Site kullanım kayıtları 180 gün saklanır[^\n]*bağlantısı hemen kaldırılır/,
        en: /Site usage records are kept for 180 days[^\n]*link between these records and your account is removed immediately/,
        es: /registros de uso del sitio se conservan durante 180 días[^\n]*se elimina de inmediato/,
        zh: /网站使用记录保存 180 天[^\n]*关联会立即解除/,
      },
    ],
    [
      "the visit id in browser storage lives while the site is used; no external analytics",
      "cookies",
      {
        tr: /Ziyaret kimliği \(tarayıcı depolaması\): siteyi kullandığınız sürece geçerli[\s\S]*dış analitik hizmeti kullanmıyoruz/,
        en: /Visit ID \(browser storage\):[^\n]*valid while you are using the site[\s\S]*external analytics service/,
        es: /ID de visita \(almacenamiento del navegador\):[^\n]*válido mientras usas el sitio[\s\S]*análisis externo/,
        zh: /访问 ID（浏览器存储）：[^\n]*使用网站期间有效[\s\S]*不使用外部分析服务/,
      },
    ],
  ];

  it.each(CLAIMS)("%s", (_claim, section, patterns) => {
    for (const [loc, messages] of Object.entries(LOCALES)) {
      expect(messages.legal.privacy.sections[section].body, loc).toMatch(
        patterns[loc as keyof typeof LOCALES],
      );
    }
  });

  it("no longer claims that only strictly necessary storage is used", () => {
    const old = [
      /Yalnız hizmetin çalışması için zorunlu olanları kullanırız/,
      /We only use what the service needs to work/,
      /Solo usamos lo que el servicio necesita para funcionar/,
      /我们只使用服务运行所需的内容/,
    ];
    for (const messages of Object.values(LOCALES)) {
      for (const sentence of old) {
        expect(messages.legal.privacy.sections.cookies.body).not.toMatch(sentence);
      }
    }
  });

  it("the date on the page moved with the text", () => {
    expect(LEGAL_TEXT_DATE >= "2026-12-27").toBe(true);
  });
});
