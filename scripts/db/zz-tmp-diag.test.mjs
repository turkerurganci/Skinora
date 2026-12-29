// TEMPORARY diagnosis — removed before review. Which start gives a usable sa
// login on an EMPTY volume with the current image?
import { test } from "node:test";
import { spawnSync } from "node:child_process";
import { chmodSync, mkdtempSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";

const IMAGE = "mcr.microsoft.com/mssql/server:2022-latest";
const MOUNT = "/run/secrets/mssql_sa_password";
const VALUE = "Fake-Graceful-Sa!Pass0123";
const d = (...a) => spawnSync("docker", a, { encoding: "utf8" });
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const skip = d("info").status !== 0;

const work = mkdtempSync(join(tmpdir(), "tmp-diag-"));
chmodSync(work, 0o755);
writeFileSync(join(work, "lf"), VALUE + "\n", { mode: 0o644 });
writeFileSync(join(work, "nolf"), VALUE, { mode: 0o644 });
const OTHER = "Zk7-quiet-Harbor-931";
writeFileSync(join(work, "other"), OTHER + "\n", { mode: 0o644 });

const LAUNCH = "/opt/mssql/bin/launch_sqlservr.sh";
const FILE_VAR = "MSSQL_SA_" + "PASSWORD_FILE";
const ENV_VAR = "MSSQL_SA_" + "PASSWORD";
const cases = {
  "file+LF, image launch": { file: "lf", env: [`${FILE_VAR}=${MOUNT}`], entry: [LAUNCH, "/opt/mssql/bin/sqlservr"] },
  "file no LF, image launch": { file: "nolf", env: [`${FILE_VAR}=${MOUNT}`], entry: [LAUNCH, "/opt/mssql/bin/sqlservr"] },
  "variable, image launch": { file: "lf", env: [`${ENV_VAR}=${VALUE}`], entry: [LAUNCH, "/opt/mssql/bin/sqlservr"] },
  "file+LF, exec": { file: "lf", env: [`${FILE_VAR}=${MOUNT}`], entry: ["/bin/bash", "-c", "exec /opt/mssql/bin/sqlservr"] },
  "file+LF, exec, first login after 45 s": { file: "lf", late: 45000, env: [`${FILE_VAR}=${MOUNT}`], entry: ["/bin/bash", "-c", "exec /opt/mssql/bin/sqlservr"] },
  "file other value, exec": { file: "other", value: OTHER, env: [`${FILE_VAR}=${MOUNT}`], entry: ["/bin/bash", "-c", "exec /opt/mssql/bin/sqlservr"] },
};

test("diag", { skip }, async (t) => {
  d("pull", "-q", IMAGE);
  t.diagnostic(`image ${d("image", "inspect", "-f", "{{json .RepoDigests}} {{.Created}}", IMAGE).stdout.trim()}`);
  await Promise.all(Object.entries(cases).map(async ([label, c], i) => {
    const name = `tmp-diag-${process.pid}-${i}`;
    d("run", "-d", "--name", name, "-e", "ACCEPT_EULA=Y", "-e", "MSSQL_PID=Developer", ...c.env.flatMap((e) => ["-e", e]),
      "-v", `${join(work, c.file)}:${MOUNT}:ro`, "--entrypoint", c.entry[0], IMAGE, ...c.entry.slice(1));
    let ok = false;
    if (c.late) await sleep(c.late);
    const t0 = Date.now();
    for (let n = 0; n < 45 && !ok; n++) {
      await sleep(1500);
      ok = d("exec", "-e", `SQLCMDPASSWORD=${c.value ?? VALUE}`, name, "/opt/mssql-tools18/bin/sqlcmd", "-S", "localhost", "-U", "sa", "-C", "-b", "-Q", "SELECT 1").status === 0;
    }
    t.diagnostic(`== ${label}: login ${ok ? "OK" : "REFUSED"} after ${((Date.now() - t0) / 1000).toFixed(0)} s`);
    const r = d("logs", name);
    const lines = (r.stdout + r.stderr).split("\n");
    for (const l of lines.filter((x) => /password|policy|\bsa\b|setup|init|not (found|valid)|denied/i.test(x) && !/Login failed/.test(x)).slice(0, 14)) {
      t.diagnostic(`   ${label} | ${l.trim().replaceAll(VALUE, "<value>").slice(0, 220)}`);
    }
    d("rm", "-f", "-v", name);
  }));
});
