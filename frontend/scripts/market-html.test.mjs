// T208 — what a visitor's browser RECEIVES, before any script runs. The built
// server (.next/standalone) runs against a fake backend; the assertions read
// the HTML text and the flight payload, not a rendered page:
//   * marketplace closed, or the visitor's country refused: no product, price
//     or seller anywhere in the answer;
//   * the address and country the backend is told come only from the two
//     headers nginx overwrites, whatever else the browser sends;
//   * the theme is already on <html>.
//
// Needs `npm run build` first. Run: npm run test:html
import { after, before, describe, test } from "node:test";
import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { existsSync } from "node:fs";
import { createServer } from "node:http";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const SERVER = join(
  resolve(dirname(fileURLToPath(import.meta.url)), ".."),
  ".next/standalone/server.js",
);
if (!existsSync(SERVER)) throw new Error("market-html: run `npm run build` first.");

const PRODUCT = {
  itemSlug: "leak-probe-slug",
  name: "Leak Probe | Redline",
  exterior: "FIELD_TESTED",
  isStatTrak: false,
  isSouvenir: false,
  rarity: "Classified",
  imageUrl: null,
  lowestPrice: "1240.75",
  sellerCount: 73,
};
// Not on any screen; a refusal that carried them would still have to be caught.
const SELLER = { sellerId: "leak-probe-seller", displayName: "LeakProbeSeller" };
const TRACES = [
  PRODUCT.itemSlug,
  PRODUCT.name,
  "1240.75",
  "1,240.75",
  SELLER.sellerId,
  SELLER.displayName,
];

const STATUS = {
  isOpen: true,
  acceptsNewOrders: true,
  networks: [{ network: "TRON", acceptsNewOrders: true }],
  commissionRate: 0.02,
  approvalTimeoutMinutes: 37,
  paymentTimeoutMinutes: 30,
  deliveryTimeoutMinutes: 720,
  listingLifetimeDays: 30,
  settlementDays: 7,
  minPrice: "10.00",
  maxPrice: "2900.00",
};
const REFUSED_COUNTRY = "XX";
const ok = (data) => [200, { success: true, data, error: null, traceId: "t" }];
const refuse = (status, code) => [
  status,
  { success: false, data: null, error: { code, message: code, details: null }, traceId: "t" },
];

/** Backend answering like MK1/MK2 (07 §13.4), in the order the real one checks. */
function answer(mode, path, headers) {
  if (mode === "down") return refuse(500, "INTERNAL_ERROR");
  if (mode === "brokenStatus") return ok({});
  if (mode === "brokenList" && path === "/api/v1/market/products") return ok({});
  if (path === "/api/v1/market/status") {
    if (mode === "closed") return ok({ isOpen: false });
    if (headers["x-country-code"] === REFUSED_COUNTRY) return refuse(403, "GEO_BLOCKED");
    return ok(STATUS);
  }
  if (path === "/api/v1/market/products") {
    if (mode === "closed" || mode === "closedMeanwhile") return refuse(503, "MARKETPLACE_CLOSED");
    if (headers["x-country-code"] === REFUSED_COUNTRY) return refuse(403, "GEO_BLOCKED");
    return ok({
      items: [{ ...PRODUCT, seller: SELLER }],
      exteriorCounts: { FIELD_TESTED: 1 },
      totalCount: 1,
      page: 1,
      pageSize: 24,
    });
  }
  return refuse(404, "NOT_FOUND");
}

function site(mode) {
  const state = { asked: [], silent: false };
  let backend;
  let frontend;

  before(async () => {
    backend = createServer((req, res) => {
      const path = req.url.split("?")[0];
      state.asked.push({ path, url: req.url, headers: req.headers });
      if (state.silent) return; // takes the request, never answers
      const [status, body] = answer(mode, path, req.headers);
      res.writeHead(status, { "Content-Type": "application/json" });
      res.end(JSON.stringify(body));
    });
    await new Promise((done) => backend.listen(0, "127.0.0.1", done));
    const port = await freePort();
    state.base = `http://127.0.0.1:${port}`;
    frontend = spawn(process.execPath, [SERVER], {
      env: {
        PATH: process.env.PATH,
        NODE_ENV: "production",
        HOSTNAME: "127.0.0.1",
        PORT: String(port),
        INTERNAL_API_URL: `http://127.0.0.1:${backend.address().port}/api/v1`,
        TRUST_PROXY_HEADERS: "true",
      },
      stdio: ["ignore", "ignore", "inherit"],
    });
    for (let i = 0; ; i++) {
      try {
        await fetch(`${state.base}/tr/support`);
        return;
      } catch (error) {
        if (i === 100) throw error;
        await new Promise((done) => setTimeout(done, 100));
      }
    }
  });

  after(async () => {
    frontend?.kill();
    backend?.closeAllConnections();
    await new Promise((done) => backend.close(done));
  });

  state.get = async (path, headers = {}) => {
    state.asked.length = 0;
    const response = await fetch(`${state.base}${path}`, {
      redirect: "manual",
      headers: { "x-real-ip": "203.0.113.7", "x-country-code": "DE", ...headers },
    });
    return {
      status: response.status,
      location: response.headers.get("location"),
      text: await response.text(),
    };
  };
  /** The same page as in-app navigation gets it (React's flight payload). */
  state.flight = async (path, headers = {}) => {
    state.asked.length = 0;
    // Next first redirects to an address with a cache key (`_rsc`).
    const response = await fetch(`${state.base}${path}`, {
      headers: { "x-real-ip": "203.0.113.7", "x-country-code": "DE", ...headers, RSC: "1" },
    });
    assert.equal(response.status, 200);
    assert.match(response.headers.get("content-type"), /^text\/x-component/);
    return { status: response.status, text: await response.text() };
  };
  return state;
}

function freePort() {
  return new Promise((done) => {
    const probe = createServer().listen(0, "127.0.0.1", () => {
      const { port } = probe.address();
      probe.close(() => done(port));
    });
  });
}

function assertNoTrace(page, where) {
  for (const trace of TRACES) {
    assert.ok(!page.text.includes(trace), `${where} carries "${trace}"`);
  }
}
const theme = (page) => page.text.match(/<html[^>]*data-theme="(\w+)"/)?.[1];
const askedFor = (s, path) => s.asked.filter((r) => r.path === `/api/v1${path}`);

describe("marketplace closed", () => {
  const s = site("closed");

  test("/ is today's landing page: dark, no marketplace link, no product", async () => {
    const page = await s.get("/tr");
    assert.equal(page.status, 200);
    assert.equal(theme(page), "dark");
    assert.ok(page.text.includes('id="how-it-works"'));
    assert.ok(!page.text.includes('href="/tr/market"'));
    assert.ok(!page.text.includes('data-testid="market-header"'));
    assertNoTrace(page, "/tr");
  });

  test("/market says it is closed and never asks for products", async () => {
    for (const read of [s.get, s.flight]) {
      const page = await read("/tr/market");
      assert.equal(page.status, 200);
      assertNoTrace(page, "/tr/market");
      assert.equal(askedFor(s, "/market/products").length, 0);
    }
    assert.ok((await s.get("/tr/market")).text.includes('data-testid="market-closed"'));
  });

  test("/private-sale goes to /", async () => {
    const page = await s.get("/tr/private-sale");
    assert.equal(page.status, 307);
    assert.equal(page.location, "/tr");
  });

  test("the terms do not speak of a marketplace", async () => {
    assert.ok(!(await s.get("/tr/terms")).text.includes('id="marketplace"'));
  });
});

describe("marketplace open", () => {
  const s = site("open");

  test("/ draws the marketplace in the first HTML and the address stays /", async () => {
    const page = await s.get("/tr");
    assert.equal(page.status, 200);
    assert.ok(page.text.includes('data-testid="market-header"'));
    // The positive half of the leak test: these strings do appear when allowed.
    assert.ok(page.text.includes(PRODUCT.name));
    assert.ok(page.text.includes("1,240.75 USDT"));
    assert.ok(page.text.includes("37 dakikada onay"));
    assert.ok((await s.flight("/tr/market")).text.includes(PRODUCT.name));
  });

  test("the default theme is light and a saved choice stands", async () => {
    assert.equal(theme(await s.get("/tr/support")), "light");
    assert.equal(theme(await s.get("/tr", { cookie: "sk_theme=dark" })), "dark");
    assert.equal(theme(await s.get("/tr", { cookie: "sk_theme=light" })), "light");
    assert.equal(theme(await s.get("/tr", { cookie: "sk_theme=nonsense" })), "light");
  });

  test("/private-sale is the introduction of private sales", async () => {
    const page = await s.get("/tr/private-sale");
    assert.equal(page.status, 200);
    assert.ok(page.text.includes('id="how-it-works"'));
  });

  test("a refused country gets S03a and nothing of the marketplace", async () => {
    for (const path of ["/tr", "/tr/market", "/tr/market?q=redline"]) {
      for (const read of [s.get, s.flight]) {
        const page = await read(path, { "x-country-code": REFUSED_COUNTRY });
        assertNoTrace(page, path);
        assert.ok(!page.text.includes('data-testid="market-header"'));
        assert.equal(askedFor(s, "/market/products").length, 0);
      }
      const page = await s.get(path, { "x-country-code": REFUSED_COUNTRY });
      assert.ok(page.text.includes('id="auth-info-title"'), `${path} shows S03a`);
    }
  });

  test("a browser cannot choose the address or the country the backend is told", async () => {
    const page = await s.get("/tr/market", {
      "x-country-code": REFUSED_COUNTRY,
      "x-forwarded-for": "198.51.100.1",
      "cf-connecting-ip": "198.51.100.2",
      "cf-ipcountry": "US",
      "true-client-ip": "198.51.100.3",
      forwarded: "for=198.51.100.4",
      "x-vercel-ip-country": "US",
    });
    assert.ok(page.text.includes('id="auth-info-title"'));
    const [asked] = askedFor(s, "/market/status");
    assert.equal(asked.headers["x-forwarded-for"], "203.0.113.7");
    assert.equal(asked.headers["x-country-code"], REFUSED_COUNTRY);
    assert.ok(!JSON.stringify(asked.headers).includes("198.51.100."));
  });

  test("the search and the category reach the backend, unknown ones do not", async () => {
    await s.get("/tr/market?q=red%20line&category=RIFLE&sort=x");
    assert.equal(
      askedFor(s, "/market/products")[0].url,
      "/api/v1/market/products?q=red+line&category=RIFLE",
    );
    await s.get("/tr/market?q=a&category=STICKER");
    assert.equal(askedFor(s, "/market/products")[0].url, "/api/v1/market/products");
  });
});

describe("marketplace closed between the two reads", () => {
  const s = site("closedMeanwhile");
  test("/market closes and / falls back to the landing page", async () => {
    assert.ok((await s.get("/tr/market")).text.includes('data-testid="market-closed"'));
    assert.ok((await s.get("/tr")).text.includes('id="how-it-works"'));
  });
});

describe("backend out of reach", () => {
  const s = site("down");
  test("/ is today's site and /market shows an error, without products", async () => {
    const home = await s.get("/tr");
    assert.equal(theme(home), "dark");
    assert.ok(home.text.includes('id="how-it-works"'));
    const market = await s.get("/tr/market");
    assert.equal(market.status, 200);
    assert.ok(market.text.includes('data-error-kind="server"'));
    assertNoTrace(market, "/tr/market");
  });
});

describe("a successful answer the page cannot be drawn from", () => {
  const status = site("brokenStatus");
  const list = site("brokenList");
  test("a broken status is an error screen, and / is today's site", async () => {
    const market = await status.get("/tr/market");
    assert.equal(market.status, 200);
    assert.ok(market.text.includes('data-error-kind="server"'));
    assert.ok((await status.get("/tr")).text.includes('id="how-it-works"'));
  });
  test("a broken list is an error inside the open marketplace", async () => {
    for (const path of ["/tr", "/tr/market"]) {
      const page = await list.get(path);
      assert.equal(page.status, 200);
      assert.ok(page.text.includes('data-testid="market-header"'));
      assert.ok(page.text.includes('data-error-kind="server"'));
    }
  });
});

describe("backend that stops answering", () => {
  const s = site("open");
  const sleep = (ms) => new Promise((done) => setTimeout(done, ms));

  /** Three pages at once; how long the fastest took and what was asked. */
  async function drawThree() {
    s.asked.length = 0;
    const startedAt = performance.now();
    const times = await Promise.all(
      [1, 2, 3].map(async () => {
        const page = { text: await (await fetch(`${s.base}/tr/support`)).text() };
        assert.equal(theme(page), "light");
        return performance.now() - startedAt;
      }),
    );
    return { fastest: Math.min(...times), asked: s.asked.length };
  }

  test("private-sale pages do not wait for it, and it is asked once", async () => {
    assert.equal(theme(await s.get("/tr/support")), "light");
    // The answer grows old (15 s) and is asked for again behind these pages.
    await sleep(15_100);
    s.silent = true;
    // A question is given up after 2 s: pages that waited for it always take
    // longer. A busy machine can be that slow too, but not three times.
    const seen = [];
    for (let i = 0; i < 3; i++) {
      if (i > 0) await sleep(7_500); // given up (2 s), then left alone (5 s)
      const { fastest, asked } = await drawThree();
      assert.equal(asked, 1);
      seen.push(Math.round(fastest));
      if (fastest < 1_900) return;
    }
    assert.fail(`the pages waited: ${seen.join(", ")} ms`);
  });
});
