// T208 — what a visitor's browser RECEIVES, before any script runs. The built
// server (.next/standalone) runs against a fake backend; the assertions read
// the HTML text and the flight payload, not a rendered page:
//   * marketplace closed, or the visitor's country refused: no product, price
//     or seller anywhere in the answer;
//   * the address and country the backend is told come only from the two
//     headers nginx overwrites, whatever else the browser sends;
//   * the theme is already on <html>;
//   * T209: nothing on the three public screens says who the seller is on
//     Steam, even when the backend's answer carried it.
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
const SELLER_ID = "0f8fad5b-d9cb-469f-a165-70867728950e";
// What no screen may carry before the seller approves (04 §7.8), in any answer.
const PRIVATE = {
  steamId: "76561198000000209",
  steamId64: "76561198000000209",
  avatarUrl: "https://avatars.example/leak-probe.jpg",
  assetId: "38209000111",
  profileUrl: "/users/76561198000000209",
};
const SELLER = {
  sellerId: SELLER_ID,
  displayName: "LeakProbeSeller",
  initial: "L",
  reputationScore: 4.8,
  completedSaleCount: 12,
  averageApprovalSeconds: 240,
  deliveryRate: 0.98,
  ...PRIVATE,
};
const LISTING_ID = "7c9e6679-7425-40de-944b-e07fc1f90ae7";
const SELL_PATH = "/tr/market/sell";
const CHECKOUT_PATH = `/tr/market/checkout/${LISTING_ID}`;
const ORDER_PATH = `/tr/market/orders/${LISTING_ID}`;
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
const PRODUCT_PATH = `/tr/market/items/${PRODUCT.itemSlug}`;
const SELLER_PATH = `/tr/market/sellers/${SELLER_ID}`;
const OFFER = {
  listingId: LISTING_ID,
  price: "1240.75",
  seller: SELLER,
  wear: 0.2512,
  paintSeed: 412,
  phase: null,
  stickers: [{ name: "Crown (Foil)", ...PRIVATE }],
  sellableNetworks: ["TRON"],
  isCheapest: true,
  isOwn: false,
  ...PRIVATE,
};
const listOf = (item) => ({ items: [item], totalCount: 1, page: 1, pageSize: 20 });
const PRODUCT_PAGE = {
  product: {
    ...PRODUCT,
    category: "RIFLE",
    weapon: "AK-47",
    wearMin: 0.2512,
    wearMax: 0.2512,
    ...PRIVATE,
  },
  cheapestOffer: {
    ...OFFER,
    commissionAmount: "24.82",
    network: "TRON",
    networkFeeAmount: "0.00",
    totalAmount: "1265.57",
  },
  offers: listOf(OFFER),
};
const SELLER_PAGE = {
  seller: SELLER,
  memberSince: "2026-03",
  labels: ["STEAM_SIGN_IN", "SELLING_NOW"],
  isOwn: false,
  listings: listOf({ ...PRODUCT, ...PRIVATE, listingId: LISTING_ID, price: "1240.75", wear: 0.25 }),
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
      items: [{ ...PRODUCT, ...PRIVATE, seller: SELLER }],
      exteriorCounts: { FIELD_TESTED: 1 },
      totalCount: 1,
      page: 1,
      pageSize: 24,
    });
  }
  const subject = path.match(/^\/api\/v1\/market\/(products|sellers)\/([^/]+)$/);
  if (subject) {
    if (mode === "closed" || mode === "closedMeanwhile") return refuse(503, "MARKETPLACE_CLOSED");
    if (headers["x-country-code"] === REFUSED_COUNTRY) return refuse(403, "GEO_BLOCKED");
    if (subject[2] === PRODUCT.itemSlug) return ok(PRODUCT_PAGE);
    if (subject[2] === SELLER_ID) return ok(SELLER_PAGE);
    return refuse(404, subject[1] === "products" ? "PRODUCT_NOT_FOUND" : "SELLER_NOT_FOUND");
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
/** Everything asked of the marketplace except whether it is open. */
const askedBeyondStatus = (s) =>
  s.asked.map((r) => r.url).filter((url) => /\/market\/(?!status)/.test(url));
function assertNothingPrivate(page, where) {
  for (const value of new Set(Object.values(PRIVATE))) {
    assert.ok(!page.text.includes(value), `${where} carries "${value}"`);
  }
  // Field names are in the message files too; what a field would hold is not.
  assert.doesNotMatch(page.text, /7656119\d{10}/, where);
  assert.doesNotMatch(page.text, /href="[^"]*\/users\//, where);
}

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

  test("a product and a seller say it is closed and ask for nothing (T209)", async () => {
    for (const path of [PRODUCT_PATH, SELLER_PATH]) {
      for (const read of [s.get, s.flight]) {
        const page = await read(path);
        assert.equal(page.status, 200);
        // The address itself is in the answer; what is behind it is not.
        for (const trace of [PRODUCT.name, "1240.75", "1,240.75", SELLER.displayName]) {
          assert.ok(!page.text.includes(trace), `${path} carries "${trace}"`);
        }
        assert.deepEqual(askedBeyondStatus(s), []);
      }
      assert.ok((await s.get(path)).text.includes('data-testid="market-closed"'));
    }
  });

  test("selling and checkout say it is closed; an address nobody can have too (T210)", async () => {
    for (const path of [SELL_PATH, CHECKOUT_PATH, "/tr/market/checkout/1"]) {
      const page = await s.get(path);
      assert.equal(page.status, 200, path);
      assert.ok(page.text.includes('data-testid="market-closed"'), path);
      assertNoTrace(page, path);
      assert.deepEqual(askedBeyondStatus(s), []);
    }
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

  test("a refused country gets S03a instead of a product or a seller (T209)", async () => {
    const refused = { "x-country-code": REFUSED_COUNTRY };
    for (const path of [PRODUCT_PATH, SELLER_PATH, "/tr/market/items/no-such-thing"]) {
      for (const read of [s.get, s.flight]) {
        const page = await read(path, refused);
        assert.equal(page.status, 200);
        for (const trace of [PRODUCT.name, "1240.75", "1,240.75", SELLER.displayName]) {
          assert.ok(!page.text.includes(trace), `${path} carries "${trace}"`);
        }
        assert.ok(!page.text.includes('data-testid="market-header"'));
        assert.deepEqual(askedBeyondStatus(s), []);
      }
      assert.ok((await s.get(path, refused)).text.includes('id="auth-info-title"'), path);
    }
  });

  test("the first HTML of the three screens is whole and says nothing private (T209)", async () => {
    for (const [path, texts] of [
      ["/tr", [PRODUCT.name, "1,240.75 USDT"]],
      ["/tr/market", [PRODUCT.name, "1,240.75 USDT"]],
      [PRODUCT_PATH, [PRODUCT.name, "1,265.57 USDT", SELLER.displayName, "Desen 412"]],
      [SELLER_PATH, [PRODUCT.name, "1,240.75 USDT", SELLER.displayName, "Steam ile giriş yaptı"]],
    ]) {
      const page = await s.get(path);
      assert.equal(page.status, 200);
      for (const text of texts) assert.ok(page.text.includes(text), `${path} shows ${text}`);
      assertNothingPrivate(page, path);
      assertNothingPrivate(await s.flight(path), `${path} (flight)`);
    }
  });

  test("'Satın al' of a signed-out visitor comes back to the same offer (T209)", async () => {
    const back = encodeURIComponent(`/tr/market/checkout/${LISTING_ID}`);
    for (const path of [PRODUCT_PATH, SELLER_PATH]) {
      const page = await s.get(path);
      assert.ok(page.text.includes(`href="/tr/auth/login?returnUrl=${back}"`), path);
    }
  });

  test("a product or a seller that does not exist is a 404; a wrong address asks nothing (T209)", async () => {
    for (const path of ["/tr/market/items/nothing", `${SELLER_PATH.slice(0, -1)}f`]) {
      const page = await s.get(path);
      // Next draws a 404 of its own page in the browser, from this payload.
      assert.equal(page.status, 404, path);
      assertNothingPrivate(page, path);
    }
    for (const path of [
      "/tr/market/items/%2e%2e%2fstatus",
      "/tr/market/items/a%3Fpage=2",
      "/tr/market/sellers/76561198000000209",
    ]) {
      const page = await s.get(path);
      assert.equal(page.status, 404, path);
      assert.deepEqual(askedBeyondStatus(s), [], path);
    }
  });

  test("the orders and pages reach the backend under its own names (T209)", async () => {
    await s.get(`${PRODUCT_PATH}?sort=approvalTime&page=2&x=1`);
    assert.deepEqual(askedBeyondStatus(s), [
      `/api/v1/market/products/${PRODUCT.itemSlug}?sortBy=approvalTime&page=2`,
    ]);
    await s.get(`${SELLER_PATH}?page=3`);
    assert.deepEqual(askedBeyondStatus(s), [`/api/v1/market/sellers/${SELLER_ID}?page=3`]);
  });

  test("grid or rows: the first HTML is already the visitor's choice (T209)", async () => {
    const rows = await s.get("/tr/market", { cookie: "sk_market_view=list" });
    assert.ok(rows.text.includes('data-testid="product-row"'));
    const cards = await s.get("/tr/market", { cookie: "sk_market_view=nonsense" });
    assert.ok(cards.text.includes('data-testid="product-card"'));
  });

  test("selling and checkout: the server asks for nothing but the status (T210)", async () => {
    for (const path of [SELL_PATH, CHECKOUT_PATH, ORDER_PATH]) {
      for (const read of [s.get, s.flight]) {
        const page = await read(path);
        assert.equal(page.status, 200, path);
        // What is personal belongs to a session the server does not know.
        assertNoTrace(page, path);
        assertNothingPrivate(page, path);
        assert.deepEqual(askedBeyondStatus(s), [], path);
      }
      const page = await s.get(path);
      assert.ok(page.text.includes('data-testid="auth-pending"'), path);
      assert.ok(page.text.includes('data-testid="market-header"'), path);
    }
  });

  test("a listing or order nobody can have is a 404 and asks nothing (T210)", async () => {
    for (const path of [
      "/tr/market/checkout/76561198000000209",
      "/tr/market/checkout/%2e%2e%2fstatus",
      `${CHECKOUT_PATH}%3Fa=1`,
      "/tr/market/orders/1",
    ]) {
      const page = await s.get(path);
      assert.equal(page.status, 404, path);
      assert.deepEqual(askedBeyondStatus(s), [], path);
    }
  });

  test("a refused country gets S03a instead of selling or checkout (T210)", async () => {
    for (const path of [SELL_PATH, CHECKOUT_PATH, "/tr/market/checkout/1"]) {
      const page = await s.get(path, { "x-country-code": REFUSED_COUNTRY });
      assert.equal(page.status, 200, path);
      assert.ok(page.text.includes('id="auth-info-title"'), path);
      assert.ok(!page.text.includes('data-testid="market-header"'), path);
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

  test("the search and the category reach the backend; an address not understood asks nothing", async () => {
    await s.get("/tr/market?q=red%20line&category=RIFLE&sort=x");
    assert.equal(
      askedFor(s, "/market/products")[0].url,
      "/api/v1/market/products?q=red+line&category=RIFLE",
    );
    // T209: such a value used to be dropped, which showed what it excludes.
    for (const search of [
      "q=a&category=STICKER",
      "priceMin=20&priceMax=10",
      "wearMin=2",
      "q=a+b+c+d+e+f+g+h+i+j+k",
      "exterior=NEW",
    ]) {
      const page = await s.get(`/tr/market?${search}`);
      assert.deepEqual(askedBeyondStatus(s), [], search);
      assert.ok(page.text.includes('data-testid="invalid-query"'), search);
    }
  });
});

describe("marketplace closed between the two reads", () => {
  const s = site("closedMeanwhile");
  test("/market closes and / falls back to the landing page", async () => {
    assert.ok((await s.get("/tr/market")).text.includes('data-testid="market-closed"'));
    assert.ok((await s.get("/tr")).text.includes('id="how-it-works"'));
    for (const path of [PRODUCT_PATH, SELLER_PATH]) {
      assert.ok((await s.get(path)).text.includes('data-testid="market-closed"'), path);
    }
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
    for (const path of [PRODUCT_PATH, SELLER_PATH, SELL_PATH, CHECKOUT_PATH]) {
      const page = await s.get(path);
      assert.equal(page.status, 200);
      assert.ok(page.text.includes('data-error-kind="server"'), path);
    }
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
