// T189 — the edge's logs hold no query string, run on the real nginx image
// with the repo's nginx/nginx.conf. The marketplace search text is in the
// address (/market?q=…) and, through Referer, in every request that page
// makes; the hubs carry the access token in the address (07 §13.1).
//
// Every request below carries the same marker in its query and in its Referer.
// The marker must be in no line nginx writes — access log or error log — while
// the paths themselves are there (an empty log would pass the first check).
//
// Needs the docker CLI and daemon. Skipped locally without them; FAILS in CI
// (process.env.CI) — a gate that skips is not a gate.
import { test, describe, before, after } from "node:test";
import assert from "node:assert/strict";
import { execFileSync, spawnSync } from "node:child_process";
import { mkdtempSync, readFileSync, writeFileSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join, resolve, dirname } from "node:path";
import { fileURLToPath } from "node:url";
import { request } from "node:http";
import { connect } from "node:net";

const ROOT = resolve(dirname(fileURLToPath(import.meta.url)), "..", "..");
const NGINX_CONF = join(ROOT, "nginx", "nginx.conf");
const NGINX_IMAGE = "nginx:alpine";
const MARKER = "zqxmarker";

const CONF_TEXT = readFileSync(NGINX_CONF, "utf8").replace(/#.*$/gm, "");

describe("nginx.conf log settings (T189)", () => {
  test("every access_log is off or uses the skinora format; none writes the raw address", () => {
    const logs = [...CONF_TEXT.matchAll(/^\s*access_log\s+([^;]+);/gm)].map((m) => m[1].trim());
    assert.ok(logs.includes("/var/log/nginx/access.log skinora"));
    for (const log of logs) assert.match(log, /^off$| skinora$/, `access_log ${log}`);
    const format = CONF_TEXT.match(/log_format\s+skinora\s+([^;]+);/)?.[1];
    assert.ok(format, "log_format skinora");
    assert.doesNotMatch(format, /\$(request|request_uri|args|query_string|http_referer|is_args|arg_\w+)\b/);
  });

  test("the error log of requests keeps only alert and above", () => {
    const levels = [...CONF_TEXT.matchAll(/^\s*error_log\s+([^;]+);/gm)].map((m) => m[1].trim());
    assert.deepEqual(levels, ["/var/log/nginx/error.log alert"]);
  });
});

const HAS_DOCKER = spawnSync("docker", ["info"], { encoding: "utf8" }).status === 0;
if (!HAS_DOCKER && process.env.CI) {
  throw new Error("edge-log test: docker is not available in CI — the log gate cannot run.");
}

const id = `t189edge${process.pid}`;
const network = `${id}-net`;
let work;
let port;

const docker = (...args) => execFileSync("docker", args, { encoding: "utf8", stdio: ["ignore", "pipe", "pipe"] }).trim();

/** The image links both log files to the container's output. */
function edgeLog() {
  const r = spawnSync("docker", ["logs", `${id}-edge`], { encoding: "utf8" });
  return `${r.stdout}\n${r.stderr}`;
}

function fakeUpstream(name, listen) {
  const conf = join(work, `${name}.conf`);
  writeFileSync(conf, `events {}\nhttp { server { listen ${listen}; location / { return 200 "${name}"; } } }\n`);
  docker(
    "run", "-d", "--name", `${id}-${name}`, "--network", network, "--network-alias", `skinora-${name}`,
    "-v", `${conf}:/etc/nginx/nginx.conf:ro`, NGINX_IMAGE,
  );
}

function get(path, referer = `https://getskinora.com/market?q=${MARKER}&page=2`, method = "GET") {
  return new Promise((resolvePromise, reject) => {
    const req = request({ host: "127.0.0.1", port, path, method, headers: { Referer: referer } }, (res) => {
      res.resume();
      res.on("end", () => resolvePromise(res.statusCode));
    });
    req.on("error", reject);
    req.end();
  });
}

/** A request line written by hand; the answer does not matter. */
function raw(text) {
  return new Promise((resolvePromise) => {
    const socket = connect(port, "127.0.0.1", () => socket.write(text));
    socket.setTimeout(5000, () => socket.destroy());
    socket.on("data", () => socket.end());
    socket.on("error", () => {});
    socket.on("close", resolvePromise);
  });
}

async function waitForEdge() {
  for (let i = 0; i < 60; i++) {
    try {
      if ((await get("/nginx-health")) === 200) return;
    } catch {
      // not up yet
    }
    await new Promise((r) => setTimeout(r, 500));
  }
  throw new Error(`edge did not come up:\n${edgeLog()}`);
}

/** Waits until a line about the path is written, then returns the whole log. */
async function logWith(pattern) {
  let log = "";
  for (let i = 0; i < 20; i++) {
    log = edgeLog();
    if (pattern.test(log)) return log;
    await new Promise((r) => setTimeout(r, 250));
  }
  assert.fail(`no log line matches ${pattern}:\n${log.slice(-3000)}`);
}

function assertNoMarker(log) {
  const lines = log.split("\n").filter((l) => l.toLowerCase().includes(MARKER));
  assert.deepEqual(lines, [], "the query text reached a log line");
}

describe("nginx edge logs (T189)", { skip: !HAS_DOCKER && "docker not available" }, () => {
  before(async () => {
    work = mkdtempSync(join(tmpdir(), "edge-log-"));
    docker("network", "create", network);
    fakeUpstream("backend", 5000);
    fakeUpstream("frontend", 3000);
    docker(
      "run", "-d", "--name", `${id}-edge`, "--network", network, "-p", "127.0.0.1::80",
      "-v", `${NGINX_CONF}:/etc/nginx/nginx.conf:ro`, NGINX_IMAGE,
    );
    port = Number(docker("port", `${id}-edge`, "80/tcp").split("\n")[0].split(":").pop());
    await waitForEdge();
  });

  after(() => {
    for (const c of ["edge", "backend", "frontend"]) spawnSync("docker", ["rm", "-fv", `${id}-${c}`]);
    spawnSync("docker", ["network", "rm", network]);
    if (work) rmSync(work, { recursive: true, force: true });
  });

  // One path of every location that logs, marketplace or not.
  for (const path of ["/api/v1/market/products", "/api/v1/transactions", "/hubs/notifications", "/market", "/tr/market"]) {
    test(`${path} is logged without its query and without the Referer's`, async () => {
      assert.equal(await get(`${path}?q=${MARKER}&access_token=${MARKER}`), 200);
      const log = await logWith(new RegExp(`"GET ${path} HTTP/1\\.1" 200 \\d+ "https://getskinora\\.com/market" `));
      assertNoMarker(log);
    });
  }

  test("a Referer or an address with several question marks, a fragment or no path is cut at the first one", async () => {
    await get(`/cut-1?a=1?q=${MARKER}`, `https://getskinora.com/a?b?q=${MARKER}`);
    await get("/cut-2", `https://getskinora.com/a#q=${MARKER}`);
    await get("/cut-3", `?q=${MARKER}`);
    await raw(`GET /cut-4#q=${MARKER} HTTP/1.1\r\nHost: x\r\nConnection: close\r\n\r\n`);
    await raw(`GET http://getskinora.com/cut-5?q=${MARKER} HTTP/1.1\r\nHost: x\r\nConnection: close\r\n\r\n`);
    for (const n of [1, 2, 3, 5]) await logWith(new RegExp(`/cut-${n} HTTP/1\\.1" 200`));
    assertNoMarker(edgeLog());
  });

  test("a request nginx itself refuses is logged without the text", async () => {
    await raw(`GET /broken?q=${MARKER} HTTP/1.1\r\nHost: x\r\nHost: y\r\nReferer: https://x/?q=${MARKER}\r\n\r\n`);
    await logWith(/" 400 /);
    assertNoMarker(edgeLog());
  });

  test("a request over the limit is logged (503, no upstream) without the text", async () => {
    // 30 a second with 50 more at once; none of the rest reaches the backend.
    const statuses = await Promise.all(
      Array.from({ length: 300 }, () => get(`/api/v1/market/products?q=${MARKER}`)),
    );
    assert.ok(statuses.includes(503), "the limit was not reached");
    const log = await logWith(/"GET \/api\/v1\/market\/products HTTP\/1\.1" 503 \d+ "[^"]*" "[^"]*" rt=\S+ up=- /);
    assertNoMarker(log);
  });

  // Last: it stops the backend.
  test("an upstream that does not answer is logged (502, with its address) without the text", async () => {
    docker("stop", "-t", "1", `${id}-backend`);
    await new Promise((r) => setTimeout(r, 1500)); // the limiter's bucket empties
    const status = await get(`/hubs/notifications?access_token=${MARKER}`);
    assert.ok([502, 504].includes(status), `status ${status}`);
    const log = await logWith(/"GET \/hubs\/notifications HTTP\/1\.1" 50[24] .* up=\d+\.\d+\.\d+\.\d+:5000/);
    assertNoMarker(log);
  });
});
