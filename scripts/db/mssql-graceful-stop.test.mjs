// SQL Server must stop CLEANLY when the container is stopped — on the real image,
// started the way docker-compose.yml starts it (entrypoint, command, stop time).
//
// Why a real run: until 2026-12-29 the entrypoint ended in the image's own
// launch_sqlservr.sh, which keeps a bash as PID 1 and forwards no signal. Every
// `docker stop` / compose recreate waited out the whole stop time and then killed
// the server (exit 137). Nothing in the repo could show it, and the image tag
// (2022-latest) moves, so a later image can bring it back. Measured in CI on the
// day of the change: old entrypoint exit 137, this one exit 0 after 0.3 s.
//
//   * docker stop: SIGTERM reaches PID 1 only.
//   * host shutdown: systemd sends SIGTERM to EVERY process of the container's
//     scope at once, so that path is measured too.
//
// Needs the docker CLI and daemon. Skipped locally without them; FAILS in CI
// (process.env.CI) — same rule as scripts/nginx/edge-health.test.mjs.

import { test, describe, before, after } from "node:test";
import assert from "node:assert/strict";
import { execFileSync, spawnSync } from "node:child_process";
import { chmodSync, mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join, resolve, dirname } from "node:path";
import { fileURLToPath } from "node:url";

const ENTRYPOINT = resolve(dirname(fileURLToPath(import.meta.url)), "mssql-entrypoint.sh");
const IMAGE = "mcr.microsoft.com/mssql/server:2022-latest"; // docker-compose.yml skinora-db
const STOP_SECONDS = 60; // docker-compose.yml skinora-db stop_grace_period
const PASSWORD = "Fake-Graceful-Sa!Pass0123";
const MOUNT_TARGET = "/run/secrets/mssql_sa_password"; // where compose mounts the file

const HAS_DOCKER = spawnSync("docker", ["info"], { encoding: "utf8" }).status === 0;
if (!HAS_DOCKER && process.env.CI) {
  throw new Error("mssql-graceful-stop test: docker is not available in CI — the clean stop cannot be measured.");
}

const name = `skinora-graceful-${process.pid}`;
const docker = (...args) => execFileSync("docker", args, { encoding: "utf8", stdio: ["ignore", "pipe", "pipe"] }).trim();
const sleep = (ms) => new Promise((done) => setTimeout(done, ms));

const SQL = (query) => [
  "exec", name, "/bin/bash", "-c",
  'SQLCMDPASSWORD="$(cat /run/secrets/mssql_sa_password)" exec /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -b -h -1 -W -Q "$1"',
  "sql", query,
];
const sql = (query) => docker(...SQL(query));
const logsSince = (iso) => {
  const r = spawnSync("docker", ["logs", "--since", iso, name], { encoding: "utf8" });
  return `${r.stdout}${r.stderr}`;
};

async function waitReady() {
  for (let i = 0; i < 90; i++) {
    if (spawnSync("docker", ["exec", name, "/bin/bash", "/opt/skinora/mssql-entrypoint.sh", "--healthcheck"]).status === 0) return;
    await sleep(1000);
  }
  throw new Error(`SQL Server did not come up:\n${logsSince("1h").slice(-3000)}`);
}

/**
 * First query against a user database after a start. The health check is `SELECT 1`: it
 * passes while user databases are still being opened, and SQL Server then answers
 * "Msg 904 … cannot be autostarted during server shutdown or startup" (measured in CI,
 * 2026-12-29, run 52597975239). Only that answer is waited out; any other error fails.
 */
async function sqlOnceDatabaseIsOpen(query) {
  for (let i = 0; ; i++) {
    const r = spawnSync("docker", SQL(query), { encoding: "utf8" });
    if (r.status === 0) return r.stdout.trim();
    const answer = `${r.stdout}${r.stderr}`;
    if (i >= 60 || !/\bMsg 904\b/.test(answer)) throw new Error(`query failed after ${i} retries: ${answer}`);
    await sleep(1000);
  }
}

/** Committed rows, then a session that keeps writing while the server is told to stop. */
function load() {
  sql(`IF DB_ID('Graceful') IS NULL CREATE DATABASE Graceful;`);
  sql(`SET NOCOUNT ON; USE Graceful; IF OBJECT_ID('T') IS NULL CREATE TABLE T (Id int IDENTITY PRIMARY KEY, Pad char(2000) NOT NULL DEFAULT 'x');
       DECLARE @i int = 0; WHILE @i < 5000 BEGIN INSERT T DEFAULT VALUES; SET @i += 1; END`);
  docker("exec", "-d", ...SQL("SET NOCOUNT ON; USE Graceful; WHILE 1 = 1 INSERT T DEFAULT VALUES;").slice(1));
}

/** Sends the stop, waits for the exit; what the container and SQL Server's own log say. */
async function measureStop(t, how, send) {
  await sleep(2000); // the writer is running
  const since = new Date(Date.now() - 1000).toISOString();
  const started = Date.now();
  send();
  while (docker("inspect", "-f", "{{.State.Running}}", name) === "true") {
    assert.ok(Date.now() - started < (STOP_SECONDS + 15) * 1000, `${how}: still running`);
    await sleep(200);
  }
  const seconds = (Date.now() - started) / 1000;
  const exit = Number(docker("inspect", "-f", "{{.State.ExitCode}}", name));
  const log = logsSince(since);
  t.diagnostic(`${how}: exit ${exit} after ${seconds.toFixed(1)} s`);
  for (const line of log.split("\n").filter((l) => /terminating|shutting down/i.test(l))) t.diagnostic(line.trim());
  assert.notEqual(exit, 137, `${how}: SQL Server was killed (SIGKILL)`);
  assert.equal(exit, 0, `${how}: exit code`);
  assert.ok(seconds < STOP_SECONDS, `${how}: took ${seconds} s`);
  assert.match(log, /SQL Server is terminating/, `${how}: no clean shutdown in the log:\n${log.slice(-2000)}`);
}

describe("SQL Server stops cleanly with the container", { skip: !HAS_DOCKER && "docker not available" }, () => {
  let work;

  before(async () => {
    work = mkdtempSync(join(tmpdir(), "skinora-graceful-"));
    const file = join(work, "mssql_sa_password");
    writeFileSync(file, PASSWORD + "\n");
    chmodSync(work, 0o755);
    chmodSync(file, 0o444);
    // Root owns it, as in every real stack (root Docker, rootless mapping, e2e config).
    // SQL Server ignores a file of another owner and starts with an unknown sa password
    // (measured 2026-12-29: owner 0 and 10001 log in, owner 1001 does not).
    docker("run", "--rm", "--user", "0", "-v", `${work}:/w`, "--entrypoint", "chown", IMAGE, "0:0", "/w/mssql_sa_password");
    docker(
      "run", "-d", "--name", name, "--stop-timeout", String(STOP_SECONDS),
      "-e", "ACCEPT_EULA=Y", "-e", "MSSQL_PID=Developer", "-e", `MSSQL_SA_PASSWORD_FILE=${MOUNT_TARGET}`,
      "-v", `${file}:${MOUNT_TARGET}:ro`,
      "-v", `${ENTRYPOINT}:/opt/skinora/mssql-entrypoint.sh:ro`,
      "--entrypoint", "/bin/bash", IMAGE, "/opt/skinora/mssql-entrypoint.sh", "/opt/mssql/bin/sqlservr",
    );
    await waitReady();
  });

  after(() => {
    spawnSync("docker", ["rm", "-f", "-v", name]);
    if (work) rmSync(work, { recursive: true, force: true });
  });

  test("sqlservr itself is PID 1 — no shell in front of it", () => {
    assert.equal(docker("exec", name, "cat", "/proc/1/comm"), "sqlservr");
  });

  test("docker stop (signal to PID 1 only), with a session writing", async (t) => {
    load();
    await measureStop(t, "docker stop", () => docker("stop", name));
  });

  test("host shutdown (signal to every process of the container at once), with a session writing", async (t) => {
    const since = new Date().toISOString();
    docker("start", name);
    await waitReady();
    const rows = Number(await sqlOnceDatabaseIsOpen("SET NOCOUNT ON; SELECT COUNT(*) FROM Graceful.dbo.T"));
    assert.ok(rows >= 5000, `the committed rows are there after the stop: ${rows}`);
    for (const line of logsSince(since).split("\n").filter((l) => /'Graceful'.*(rolled|Recovery)|(rolled|Recovery).*Graceful/i.test(l))) {
      t.diagnostic(`start after the clean stop: ${line.trim()}`);
    }
    load();
    await measureStop(t, "every process", () =>
      spawnSync("docker", ["exec", name, "/bin/bash", "-c", "kill -TERM $(pgrep -x sqlservr)"]));
  });
});
