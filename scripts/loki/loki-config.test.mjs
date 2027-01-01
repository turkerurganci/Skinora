// T229 — logs are deleted after 7 days. `retention_period` alone deletes nothing
// (until T229 the file said 7 days and kept everything), so what is checked is
// the configuration Loki itself loads: the repo's file, read by the image that
// docker-compose.yml runs, with its own `-verify-config`.
//
// Needs the docker CLI and daemon. Skipped locally without them; FAILS in CI
// (process.env.CI) — a gate that skips is not a gate.
import { test, describe, after } from "node:test";
import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { chmodSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join, resolve, dirname } from "node:path";
import { fileURLToPath } from "node:url";

const ROOT = resolve(dirname(fileURLToPath(import.meta.url)), "..", "..");
const CONFIG = readFileSync(join(ROOT, "infra", "loki", "loki-config.yml"), "utf8");
const IMAGE = /image: (grafana\/loki:\S+)/.exec(readFileSync(join(ROOT, "docker-compose.yml"), "utf8"))[1];

const HAS_DOCKER = spawnSync("docker", ["info"], { encoding: "utf8" }).status === 0;
if (!HAS_DOCKER && process.env.CI) {
  throw new Error("loki-config test: docker is not available in CI — the retention gate cannot run.");
}

/** Runs Loki's own check on `text`; `loaded` is the configuration it ended up with. */
function verify(text) {
  const dir = mkdtempSync(join(tmpdir(), "loki-config-"));
  after(() => rmSync(dir, { recursive: true, force: true }));
  // The image runs as uid 10001, the directory is created 0700.
  chmodSync(dir, 0o755);
  const file = join(dir, "config.yaml");
  writeFileSync(file, text, { mode: 0o644 });
  const r = spawnSync(
    "docker",
    [
      "run", "--rm", "--memory", "256m", "-v", `${file}:/etc/loki/local-config.yaml:ro`, IMAGE,
      "-config.file=/etc/loki/local-config.yaml", "-verify-config", "-print-config-stderr",
    ],
    { encoding: "utf8" },
  );
  return { status: r.status, loaded: r.stdout + r.stderr };
}

describe("Loki retention (T229)", { skip: !HAS_DOCKER && "docker not available" }, () => {
  test("Loki accepts the file and will delete logs older than 7 days", () => {
    const { status, loaded } = verify(CONFIG);
    assert.equal(status, 0, loaded.slice(-2000));
    assert.match(loaded, /^ +retention_enabled: true$/m);
    assert.match(loaded, /^ +delete_request_store: filesystem$/m);
    assert.match(loaded, /^ +retention_period: 1w$/m);
  });

  test("nobody can delete logs by hand: Loki's delete API has no login", () => {
    assert.match(verify(CONFIG).loaded, /^ +deletion_mode: disabled$/m);
  });

  test("the check is real: the file without the delete store is refused", () => {
    const { status, loaded } = verify(CONFIG.replace(/^ +delete_request_store: .*\n/m, ""));
    assert.notEqual(status, 0);
    assert.match(loaded, /delete-request-store should be configured/);
  });
});
