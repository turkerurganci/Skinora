// TEMPORARY measurement — removed before review. (1) control: the entrypoint of
// origin/main is killed by `docker stop`; (2) the one-time change-over on a
// running server: new script on disk, TERM to sqlservr, restart policy.
import { test, after } from "node:test";
import assert from "node:assert/strict";
import { execFileSync, spawnSync } from "node:child_process";
import { chmodSync, mkdtempSync, readFileSync, renameSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";

const IMAGE = "mcr.microsoft.com/mssql/server:2022-latest";
const MOUNT_TARGET = "/run/secrets/mssql_sa_password";
const NEW = readFileSync(new URL("./mssql-entrypoint.sh", import.meta.url), "utf8");
const OLD = NEW.replace('    exec "$@"', '    exec /opt/mssql/bin/launch_sqlservr.sh "$@"');
const name = `tmp-transition-${process.pid}`;
const docker = (...a) => execFileSync("docker", a, { encoding: "utf8", stdio: ["ignore", "pipe", "pipe"] }).trim();
const sleep = (ms) => new Promise((d) => setTimeout(d, ms));
const healthy = () => spawnSync("docker", ["exec", name, "/bin/bash", "/opt/skinora/mssql-entrypoint.sh", "--healthcheck"]).status === 0;
const ready = async () => { for (let i = 0; i < 90; i++) { if (healthy()) return; await sleep(1000); } throw new Error("not up"); };

after(() => spawnSync("docker", ["rm", "-f", "-v", name]));

test("old entrypoint: docker stop kills; change-over is clean", { skip: spawnSync("docker", ["info"]).status !== 0 }, async (t) => {
  assert.notEqual(OLD, NEW);
  const work = mkdtempSync(join(tmpdir(), "tmp-transition-"));
  chmodSync(work, 0o755);
  writeFileSync(join(work, "pw"), "Fake-Graceful-Sa!Pass0123\n", { mode: 0o644 });
  docker("run", "--rm", "--user", "0", "-v", `${work}:/w`, "--entrypoint", "chown", IMAGE, "0:0", "/w/pw");
  const script = join(work, "entry.sh");
  writeFileSync(script, OLD, { mode: 0o644 });
  docker("run", "-d", "--name", name, "--restart", "unless-stopped", "--stop-timeout", "20",
    "-e", "ACCEPT_EULA=Y", "-e", "MSSQL_PID=Developer", "-e", `MSSQL_SA_PASSWORD_FILE=${MOUNT_TARGET}`,
    "-v", `${join(work, "pw")}:${MOUNT_TARGET}:ro`, "-v", `${script}:/opt/skinora/mssql-entrypoint.sh:ro`,
    "--entrypoint", "/bin/bash", IMAGE, "/opt/skinora/mssql-entrypoint.sh", "/opt/mssql/bin/sqlservr");
  await ready();
  t.diagnostic(`old: PID 1 = ${docker("exec", name, "cat", "/proc/1/comm")}`);
  let t0 = Date.now();
  docker("stop", name);
  t.diagnostic(`old: docker stop -> exit ${docker("inspect", "-f", "{{.State.ExitCode}}", name)} after ${(Date.now() - t0) / 1000} s (stop time 20 s)`);

  docker("start", name);
  await ready();
  writeFileSync(`${script}.new`, NEW, { mode: 0o644 });
  renameSync(`${script}.new`, script); // a new inode, as git checkout makes
  const since = new Date(Date.now() - 1000).toISOString();
  const startedAt = docker("inspect", "-f", "{{.State.StartedAt}}", name);
  t0 = Date.now();
  spawnSync("docker", ["exec", name, "pkill", "-TERM", "-o", "-x", "sqlservr"]);
  while (docker("inspect", "-f", "{{.State.StartedAt}}", name) === startedAt) {
    assert.ok(Date.now() - t0 < 75000, "did not restart");
    await sleep(200);
  }
  t.diagnostic(`change-over: restarted after ${(Date.now() - t0) / 1000} s, RestartCount ${docker("inspect", "-f", "{{.RestartCount}}", name)}`);
  await ready();
  t.diagnostic(`change-over: answers again after ${(Date.now() - t0) / 1000} s, PID 1 = ${docker("exec", name, "cat", "/proc/1/comm")}`);
  const r = spawnSync("docker", ["logs", "--since", since, name], { encoding: "utf8" });
  const log = r.stdout + r.stderr;
  for (const l of log.split("\n").filter((x) => /terminating/i.test(x))) t.diagnostic(l.trim());
  assert.match(log, /SQL Server is terminating/);
  assert.equal(docker("exec", name, "cat", "/proc/1/comm"), "sqlservr");
});
