// TEMPORARY diagnosis (2) — removed before review. The e2e stack logs in with a
// password file on the same image; which difference matters?
import { test } from "node:test";
import { spawnSync } from "node:child_process";
import { chmodSync, mkdtempSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";

const IMAGE = "mcr.microsoft.com/mssql/server:2022-latest";
const MOUNT = "/run/secrets/mssql_sa_password";
const DASH = "Fake-Graceful-Sa!Pass0123";
const NODASH = "E2e!Strong!Pass!2345"; // the e2e stack's fixed test value
const d = (...a) => spawnSync("docker", a, { encoding: "utf8" });
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const skip = d("info").status !== 0;
const work = mkdtempSync(join(tmpdir(), "tmp-diag-"));
chmodSync(work, 0o755);

const FILE_VAR = "MSSQL_SA_" + "PASSWORD_FILE";
const cases = {
  "bind 644, dash": { value: DASH, mode: 0o644, how: "bind" },
  "bind 644, no dash": { value: NODASH, mode: 0o644, how: "bind" },
  "bind 444, dash": { value: DASH, mode: 0o444, how: "bind" },
  "bind 444, no dash": { value: NODASH, mode: 0o444, how: "bind" },
  "copied, dash": { value: DASH, mode: 0o444, how: "cp" },
  "copied, no dash": { value: NODASH, mode: 0o444, how: "cp" },
};

test("diag", { skip }, async (t) => {
  d("pull", "-q", IMAGE);
  await Promise.all(Object.entries(cases).map(async ([label, c], i) => {
    const name = `tmp-diag-${process.pid}-${i}`;
    const file = join(work, `pw${i}`);
    writeFileSync(file, c.value + "\n");
    chmodSync(file, c.mode);
    const r = d("create", "--name", name, "-e", "ACCEPT_EULA=Y", "-e", "MSSQL_PID=Developer", "-e", `${FILE_VAR}=${MOUNT}`,
      ...(c.how === "bind" ? ["-v", `${file}:${MOUNT}:ro`] : []), IMAGE);
    if (r.status !== 0) t.diagnostic(r.stderr);
    if (c.how === "cp") {
      const dir = join(work, `d${i}`);
      spawnSync("mkdir", ["-p", join(dir, "secrets")]);
      spawnSync("cp", ["-p", file, join(dir, "secrets", "mssql_sa_password")]);
      const cp = d("cp", join(dir, "secrets"), `${name}:/run/`);
      if (cp.status !== 0) t.diagnostic(cp.stderr);
    }
    d("start", name);
    let ok = false;
    const t0 = Date.now();
    for (let n = 0; n < 30 && !ok; n++) {
      await sleep(2000);
      ok = d("exec", "-e", `SQLCMDPASSWORD=${c.value}`, name, "/opt/mssql-tools18/bin/sqlcmd", "-S", "localhost", "-U", "sa", "-C", "-b", "-Q", "SELECT 1").status === 0;
    }
    t.diagnostic(`== ${label}: login ${ok ? "OK" : "REFUSED"} after ${((Date.now() - t0) / 1000).toFixed(0)} s; ${d("exec", name, "ls", "-ln", MOUNT).stdout.trim()}`);
    d("rm", "-f", "-v", name);
  }));
});
