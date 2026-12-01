// T172d T19 — scripts/trial/steam-fake.sh against a fake `docker`. The real
// switch (trial stack, backend recreate, STEAM_SIMULATION_ACTIVE) is the
// manual run in DEPLOY_RUNBOOK §K.9; this suite pins the script's decisions:
//   * on / off refuse while a transaction is open — and when the count cannot
//     be read (fail closed) — before touching any container,
//   * on needs the SKINORA_STEAM_FAKE marker in .env.trial,
//   * --tx reads the ids with one read-only SELECT, refuses a non-[TAKLİT]
//     transaction and a malformed id, and passes the ids to the CLI,
//   * the script holds no writing SQL and never puts the password on argv.
// Needs bash (CI: ubuntu; locally Git Bash).

import { test, describe, beforeEach, afterEach } from "node:test";
import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { chmodSync, existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join, resolve, dirname, delimiter } from "node:path";
import { fileURLToPath } from "node:url";

const HERE = dirname(fileURLToPath(import.meta.url));
const SCRIPT = resolve(HERE, "steam-fake.sh");
const slash = (p) => p.replace(/\\/g, "/");

const TX = "3f2b8c1e-1111-4a2b-9c3d-123456789abc";
const SELLER = "76561198000000101";
const BUYER = "76561198000000102";

// Every call's argv goes to calls.log. A sqlcmd call answers from files under
// $FAKE by the query it carries; the CLI call echoes its arguments.
const FAKE_DOCKER = `#!/usr/bin/env bash
printf '%s\\n' "$*" >> "$FAKE_DIR/calls.log"
all="$*"
case "$all" in
  *sqlcmd*)
    [ -f "$FAKE_DIR/db_down" ] && { echo "Sqlcmd: Error: Login timeout expired" >&2; exit 1; }
    case "$all" in
      *"SELECT COUNT(*) FROM Transactions WHERE IsDeleted = 0 AND Status IN"*) cat "$FAKE_DIR/open_count"; exit 0;;
      *"FROM Transactions t JOIN Users s"*) cat "$FAKE_DIR/tx_row" 2>/dev/null; exit 0;;
      *"FROM Users u"*) echo "${SELLER}|0|1|no"; exit 0;;
    esac
    exit 0;;
  *steamFakeCli.js*) echo "CLI $all"; exit 0;;
  *" logs "*) [ -f "$FAKE_DIR/active_log" ] && echo "x STEAM_SIMULATION_ACTIVE: on"; exit 0;;
  *) exit 0;;
esac
`;

let work, root, fake, bin;

function run(args, { marker = true } = {}) {
  writeFileSync(join(root, ".env.trial"), `TRON_NETWORK=nile\nSKINORA_TRIAL_STACK=1\n${marker ? "SKINORA_STEAM_FAKE=1\n" : ""}`);
  return spawnSync("bash", [slash(SCRIPT), ...args], {
    encoding: "utf8",
    env: {
      ...process.env,
      PATH: `${bin}${delimiter}${process.env.PATH}`,
      FAKE_DIR: slash(fake),
      STEAM_FAKE_ROOT: slash(root),
      STEAM_FAKE_PROFILES: "",
    },
  });
}

const calls = () => (existsSync(join(fake, "calls.log")) ? readFileSync(join(fake, "calls.log"), "utf8") : "");

describe("scripts/trial/steam-fake.sh (T172d)", () => {
  beforeEach(() => {
    work = mkdtempSync(join(tmpdir(), "t172d-steam-fake-sh-"));
    root = join(work, "repo");
    fake = join(work, "fake");
    bin = join(work, "bin");
    for (const d of [root, fake, bin]) mkdirSync(d);
    writeFileSync(join(bin, "docker"), FAKE_DOCKER);
    chmodSync(join(bin, "docker"), 0o755);
    writeFileSync(join(fake, "open_count"), "0\n");
  });

  afterEach(() => rmSync(work, { recursive: true, force: true }));

  test("on refuses while a transaction is open and starts nothing", () => {
    writeFileSync(join(fake, "open_count"), "2\n");
    const res = run(["on"]);
    assert.notEqual(res.status, 0);
    assert.match(res.stderr, /2 open transaction/);
    assert.doesNotMatch(calls(), / up /, "no container may be started or recreated");
  });

  test("off refuses while a transaction is open and recreates nothing", () => {
    writeFileSync(join(fake, "open_count"), "1\n");
    const res = run(["off"]);
    assert.notEqual(res.status, 0);
    assert.doesNotMatch(calls(), / up | stop /);
  });

  test("an unreadable count is a refusal, not a zero (fail closed)", () => {
    writeFileSync(join(fake, "db_down"), "");
    const res = run(["on"]);
    assert.notEqual(res.status, 0);
    assert.match(res.stderr, /refusing to switch/);
    assert.doesNotMatch(calls(), / up /);
    rmSync(join(fake, "db_down"));
    writeFileSync(join(fake, "open_count"), "Msg 208, Invalid object name\n");
    const garbled = run(["on"]);
    assert.notEqual(garbled.status, 0);
    assert.match(garbled.stderr, /unexpected answer while counting open transactions/);
    assert.doesNotMatch(calls(), / up /);
  });

  test("on needs the SKINORA_STEAM_FAKE marker", () => {
    const res = run(["on"], { marker: false });
    assert.notEqual(res.status, 0);
    assert.match(res.stderr, /SKINORA_STEAM_FAKE=1/);
  });

  test("on with no open transaction starts the simulation, recreates the backend with the overlay and checks the log", () => {
    writeFileSync(join(fake, "active_log"), "");
    const res = run(["on"]);
    assert.equal(res.status, 0, res.stderr);
    const log = calls();
    assert.match(log, /-f docker-compose\.trial\.steam-fake\.yml up -d --build --wait skinora-steam-fake/);
    assert.match(log, /-f docker-compose\.trial\.steam-fake\.yml up -d --no-deps --wait skinora-backend/);
    assert.match(res.stdout, /STEAM_SIMULATION_ACTIVE/);
  });

  test("on fails loudly when the backend does not log STEAM_SIMULATION_ACTIVE", () => {
    const res = run(["on"]);
    assert.notEqual(res.status, 0);
    assert.match(res.stderr, /did not log STEAM_SIMULATION_ACTIVE/);
  });

  test("off recreates the backend WITHOUT the overlay, stops the simulation and lists the residue", () => {
    const res = run(["off"]);
    assert.equal(res.status, 0, res.stderr);
    const lines = calls().split("\n");
    const recreate = lines.find((l) => / up -d --no-deps --wait skinora-backend/.test(l));
    assert.ok(recreate, "backend recreated");
    assert.doesNotMatch(recreate, /steam-fake\.yml/, "the backend must come back without the overlay");
    assert.ok(lines.some((l) => /steam-fake\.yml stop skinora-steam-fake/.test(l)));
    assert.match(res.stdout, new RegExp(`${SELLER}\\|0\\|1\\|no`));
    // S4-3: the non-delivery column is labelled approximate (not the suspension rule's count).
    assert.match(res.stdout, /SteamId\|OpenFlags\|NonDeliveryApprox30d\|IsSuspended/);
    assert.match(res.stdout, /approximate — not the count the backend's suspension rule uses/);
  });

  test("--tx reads the ids and passes them to the CLI (delivered asset when known)", () => {
    writeFileSync(join(fake, "tx_row"), `${SELLER}|${BUYER}|11111|7210001001|22222|SIM\n`);
    const res = run(["reverse", "--tx", TX, "--note", "S5.7"]);
    assert.equal(res.status, 0, res.stderr);
    assert.match(
      res.stdout,
      new RegExp(`steamFakeCli\\.js reverse --seller ${SELLER} --buyer ${BUYER} --asset 11111 --delivered 22222 --note S5\\.7`),
    );
    const deliver = run(["deliver", "--tx", TX, "--note", "S5.5"]);
    assert.match(deliver.stdout, new RegExp(`deliver --seller ${SELLER} --buyer ${BUYER} --asset 11111 --note S5\\.5`));
  });

  test("--tx falls back to the class when no delivered asset is recorded", () => {
    writeFileSync(join(fake, "tx_row"), `${SELLER}|${BUYER}|11111|7210001001||SIM\n`);
    const res = run(["sell-on", "--tx", TX, "--to", "76561198000000103", "--note", "x"]);
    assert.equal(res.status, 0, res.stderr);
    assert.match(res.stdout, /sell-on --buyer 76561198000000102 --class 7210001001 --to 76561198000000103/);
  });

  test("--tx refuses a real-item transaction, an unknown one and a malformed id", () => {
    writeFileSync(join(fake, "tx_row"), `${SELLER}|${BUYER}|11111|7210001001||REAL\n`);
    let res = run(["deliver", "--tx", TX, "--note", "x"]);
    assert.notEqual(res.status, 0);
    assert.match(res.stderr, /not a \[TAKLİT\] transaction/);
    rmSync(join(fake, "tx_row"));
    res = run(["deliver", "--tx", TX, "--note", "x"]);
    assert.match(res.stderr, /not found/);
    const before = calls();
    res = run(["deliver", "--tx", "1'; SELECT 1 --", "--note", "x"]);
    assert.notEqual(res.status, 0);
    assert.match(res.stderr, /not a transaction id/);
    assert.equal(calls(), before, "a malformed id must not reach the database");
    assert.doesNotMatch(calls(), /steamFakeCli/);
  });

  test("the script carries no writing SQL and never a password on the command line", () => {
    const text = readFileSync(SCRIPT, "utf8");
    assert.doesNotMatch(text, /\b(UPDATE|INSERT|DELETE|MERGE|DROP|TRUNCATE|ALTER|CREATE|EXEC|GRANT)\b/);
    assert.doesNotMatch(text, /sqlcmd\b[^\n]*\s-P\s/);
    const envName = ["SQLCMD", "PASS", "WORD"].join("");
    assert.ok(text.includes(`${envName}="$(cat /run/secrets/mssql_sa_password)"`), "password from the container's secret file");
    for (const line of calls().split("\n")) assert.doesNotMatch(line, /-P /);
  });
});
