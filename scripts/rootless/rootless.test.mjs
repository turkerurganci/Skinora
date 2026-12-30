// T172o — scripts/rootless/ (rootless Docker migration, DEPLOY_RUNBOOK §K.11).
// The real run is on the server (criterion 9, the manager). This suite pins:
//   * the uid mapping computed from /etc/subuid (never a constant),
//   * the argument checks (allowed users, the rehearsal never on /opt/skinora,
//     --apply only as root, read-only verify),
//   * preview changes nothing,
//   * the stops of the "bozma" table: wrong uid, missing / unexpected volume,
//     running stack, corrupted archive, content that differs after import,
//     a live (rehearsal) copy offered for the real user, a target that already
//     ran, money tables that differ, CHECKDB output, missing / not loaded AppArmor
//     profile, unreadable loaded-profile list (preview warns, --apply stops),
//   * the volume list stays equal to docker-compose.yml,
//   * no host-side read of a secret file.
// Needs bash + GNU tar (CI: ubuntu; locally Git Bash). Ownership cases need
// Linux file modes and uids and are skipped on Windows.

import { test, describe, beforeEach, afterEach } from "node:test";
import assert from "node:assert/strict";
import { spawn, spawnSync } from "node:child_process";
import { chmodSync, existsSync, mkdirSync, mkdtempSync, readFileSync, readdirSync, rmSync, writeFileSync, appendFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join, resolve, dirname, delimiter } from "node:path";
import { fileURLToPath } from "node:url";

const HERE = dirname(fileURLToPath(import.meta.url));
const REPO = resolve(HERE, "../..");
const IS_WIN = process.platform === "win32";
// Git Bash: a "C:/..." argument to GNU tar -f means a remote host "C"; use /c/...
const posix = (p) => p.replace(/\\/g, "/").replace(/^([A-Za-z]):/, (_, d) => `/${d.toLowerCase()}`);
const script = (name) => posix(join(HERE, name));

const VOLUMES = [
  "skinora-db-data", "skinora-redis-data", "skinora-loki-data", "skinora-prometheus-data",
  "skinora-grafana-data", "skinora-grafana-provisioning", "skinora-uptime-kuma-data",
  "skinora-ethereum-tx-journal", "skinora-tron-deposit-refunds",
];
const vol = (k) => `skinora-trial_${k}`;
// lib.sh MONEY_TABLES (14 + 5 added in validation round 1, S4-5)
const MONEY_COUNT = 19;
const moneyRows = (fmt) => Array.from({ length: MONEY_COUNT }, (_, i) => fmt(i)).join("\n") + "\n";

// docker: state per daemon under $FAKE_DIR/<root|user>/ (the side follows DOCKER_HOST).
const FAKE_DOCKER = readFileSync(join(HERE, "test-fakes", "docker"), "utf8");

const RECORDER = (name, out = "") => `#!/usr/bin/env bash
printf '${name} %s\\n' "$*" >> "$FAKE_DIR/calls.log"
${out}
exit 0
`;

const FAKES = {
  docker: FAKE_DOCKER,
  runuser: `#!/usr/bin/env bash
while [ "$#" -gt 0 ] && [ "$1" != "--" ]; do shift; done
shift
exec "$@"
`,
  // passwd = $FAKE_DIR/users/*; group = one per user (its name, its gid) + $FAKE_DIR/group.extra;
  // without a key: the whole database ($FAKE_DIR/getent_fail = that fails)
  getent: `#!/usr/bin/env bash
db() {
  case "$1" in
    passwd) for f in "$FAKE_DIR"/users/*; do [ -f "$f" ] && cat "$f"; done ;;
    group) for f in "$FAKE_DIR"/users/*; do [ -f "$f" ] && awk -F: '{ print $1 ":x:" $4 ":" }' "$f"; done
           cat "$FAKE_DIR/group.extra" 2>/dev/null ;;
  esac
  return 0
}
if [ $# -eq 1 ]; then [ -f "$FAKE_DIR/getent_fail" ] && exit 1; db "$1"; exit 0; fi
line="$(db "$1" | awk -F: -v k="$2" '$1 == k')"
[ -n "$line" ] && { echo "$line"; exit 0; }
exit 2
`,
  "dpkg-query": `#!/usr/bin/env bash
p="\${@: -1}"
case "$p" in uidmap|slirp4netns) [ -f "$FAKE_DIR/pkg_$p" ] && echo -n "install ok installed" || echo -n "unknown ok not-installed" ;;
  *) case "$*" in *Version*) echo -n "1.0" ;; *) echo -n "install ok installed" ;; esac ;; esac
`,
  sysctl: `#!/usr/bin/env bash
echo 1
`,
  rootlesskit: RECORDER("rootlesskit"),
  "dockerd-rootless-setuptool.sh": RECORDER("setuptool"),
  id: `#!/usr/bin/env bash
echo "$2"
`,
  // creates the passwd entry it was asked for (T172p: only with an explicit --uid)
  useradd: `#!/usr/bin/env bash
printf 'useradd %s\\n' "$*" >> "$FAKE_DIR/calls.log"
u=""; g=""
while [ $# -gt 1 ]; do case "$1" in --uid) u="$2"; shift ;; --gid) g="$2"; shift ;; esac; shift; done
[ -n "$u" ] && printf '%s:x:%s:%s::/home/%s:/usr/sbin/nologin\\n' "$1" "$u" "\${g:-$u}" "$1" > "$FAKE_DIR/users/$1"
exit 0
`,
  groupadd: RECORDER("groupadd"),
  usermod: RECORDER("usermod"),
  // like the real one: the user and its subordinate ranges are gone afterwards
  userdel: `#!/usr/bin/env bash
printf 'userdel %s\\n' "$*" >> "$FAKE_DIR/calls.log"
u="\${@: -1}"
rm -f "$FAKE_DIR/users/$u"
for f in subuid subgid; do grep -v "^$u:" "$FAKE_DIR/$f" > "$FAKE_DIR/$f.tmp"; mv "$FAKE_DIR/$f.tmp" "$FAKE_DIR/$f"; done
exit 0
`,
  loginctl: RECORDER("loginctl"),
  // T172p: no script may select processes by uid or user name and signal them
  pkill: RECORDER("pkill"),
  killall: RECORDER("killall"),
  "apt-get": RECORDER("apt-get"),
  // 50-verify's stack part: no real request to 127.0.0.1:8090 and no real ss/ps from a test.
  curl: `#!/usr/bin/env bash
printf 'curl %s\\n' "$*" >> "$FAKE_DIR/calls.log"
case "$*" in *http_code*) printf 200 ;; *) echo ok ;; esac
`,
  // $FAKE_DIR/ss.txt: the listening addresses, one per line (default: all three on 127.0.0.1)
  ss: `#!/usr/bin/env bash
if [ -f "$FAKE_DIR/ss.txt" ]; then
  while read -r a; do [ -n "$a" ] && printf 'LISTEN 0 4096 %s 0.0.0.0:*\\n' "$a"; done < "$FAKE_DIR/ss.txt"
  exit 0
fi
printf 'LISTEN 0 4096 127.0.0.1:%s 0.0.0.0:*\\n' 8090 3011 3012
`,
  // passwd -S like Ubuntu's: "<user> <L|P|NP> <date> …"; $FAKE_DIR/passwd_state (default L),
  // $FAKE_DIR/passwd_fail = not root ("You may not view …")
  ["passwd"]: `#!/usr/bin/env bash
printf 'passwd %s\\n' "$*" >> "$FAKE_DIR/calls.log"
[ "$1" = -S ] || exit 1
[ -f "$FAKE_DIR/passwd_fail" ] && { echo "passwd: You may not view or modify password information for $2." >&2; exit 1; }
echo "$2 $(cat "$FAKE_DIR/passwd_state" 2>/dev/null || echo L) 12/16/2026 0 99999 7 -1"
`,
  // T172p: the host process list with ids and cgroup (lib.sh host_processes) = $FAKE_DIR/ps_ids.txt
  // ($FAKE_DIR/hostps_fail = ps fails); one process (-p <pid>) = $FAKE_DIR/ps_pid_<pid>;
  // anything else = $FAKE_DIR/ps.txt
  ps: `#!/usr/bin/env bash
case " $* " in
  *" -p "*) cat "$FAKE_DIR/ps_pid_\${@: -1}" 2>/dev/null || exit 1; exit 0 ;;
  *cgroup=*) [ -f "$FAKE_DIR/hostps_fail" ] && exit 1; cat "$FAKE_DIR/ps_ids.txt" 2>/dev/null; exit 0 ;;
esac
cat "$FAKE_DIR/ps.txt" 2>/dev/null
exit 0
`,
  // one line per unit like the real one; $FAKE_DIR/systemctl_silent = answers nothing.
  // stop of user-<uid>.slice ends exactly the processes in it (ps_ids.txt lines of that cgroup);
  // show -p ActiveState: $FAKE_DIR/unit_state (default inactive); -p TimeoutStopUSec: $FAKE_DIR/stop_time (default 1min 30s)
  systemctl: `#!/usr/bin/env bash
printf 'systemctl %s\\n' "$*" >> "$FAKE_DIR/calls.log"
cmd="$1"; shift
units=(); for a in "$@"; do case "$a" in -*) ;; *) units+=("$a") ;; esac; done
case "$cmd" in
  stop)
    for u in "\${units[@]}"; do
      case "$u" in user-*.slice) [ -f "$FAKE_DIR/ps_ids.txt" ] && { grep -vF "/user.slice/$u" "$FAKE_DIR/ps_ids.txt" > "$FAKE_DIR/ps_ids.tmp"; mv "$FAKE_DIR/ps_ids.tmp" "$FAKE_DIR/ps_ids.txt"; } ;; esac
    done
    # $FAKE_DIR/ps_after_stop: processes that appear meanwhile (after the pre-check)
    [ -f "$FAKE_DIR/ps_after_stop" ] && cat "$FAKE_DIR/ps_after_stop" >> "$FAKE_DIR/ps_ids.txt" ;;
  show) case " $* " in *" TimeoutStopUSec "*) cat "$FAKE_DIR/stop_time" 2>/dev/null || echo "1min 30s"; exit 0 ;; esac
    cat "$FAKE_DIR/unit_state" 2>/dev/null || echo inactive ;;
  is-active)
    [ -f "$FAKE_DIR/systemctl_silent" ] && exit 4
    if [ -f "$FAKE_DIR/root_active" ]; then for u in "\${units[@]}"; do echo active; done; exit 0; fi
    for u in "\${units[@]}"; do echo inactive; done; exit 3 ;;
  is-enabled)
    [ -f "$FAKE_DIR/systemctl_silent" ] && exit 4
    for u in "\${units[@]}"; do echo masked; done; exit 1 ;;
esac
exit 0
`,
};

let work, fake, bin, state;

function setup() {
  work = mkdtempSync(join(tmpdir(), "t172o-rootless-"));
  fake = join(work, "fake");
  bin = join(work, "bin");
  state = join(work, "state");
  for (const d of [fake, bin, state, join(fake, "users"), join(fake, "root", "vols"), join(fake, "user", "vols")]) mkdirSync(d, { recursive: true });
  for (const [name, body] of Object.entries(FAKES)) {
    writeFileSync(join(bin, name), body.replace(/\r/g, ""));
    chmodSync(join(bin, name), 0o755);
  }
  writeFileSync(join(fake, "subuid"), "ubuntu:100000:65536\nskinora:165536:65536\nskinora-prova:231072:65536\n");
  writeFileSync(join(fake, "subgid"), "ubuntu:100000:65536\nskinora:165536:65536\nskinora-prova:231072:65536\n");
  mkdirSync(join(work, "home", "skinora"), { recursive: true });
  writeFileSync(join(fake, "users", "skinora"), `skinora:x:1001:1001::${posix(join(work, "home", "skinora"))}:/usr/sbin/nologin\n`);
  // 59002: testi çalıştıran kullanıcının numarası olmamalı; kalıntı denetimi testin kendi dosyalarını provanın sanır
  writeFileSync(join(fake, "users", "skinora-prova"), `skinora-prova:x:59002:59002::${posix(join(work, "home", "skinora"))}:/usr/sbin/nologin\n`);
  // Root daemon: every volume present, with a little content.
  writeFileSync(join(fake, "root", "volumes.txt"), VOLUMES.map(vol).join("\n") + "\n");
  writeFileSync(join(fake, "root", "all.txt"), "c1\nc2\n");
  // compose config --images (15-images, S4-2): the images of those two containers
  writeFileSync(join(fake, "root", "images.txt"), "img-c1\nimg-c2\n");
  for (const k of VOLUMES) {
    const d = join(fake, "root", "vols", vol(k));
    mkdirSync(join(d, "sub dir"), { recursive: true });
    writeFileSync(join(d, "data.bin"), `content of ${k}\n`);
    writeFileSync(join(d, "sub dir", "ledger.json"), `{"k":"${k}"}\n`);
  }
}

function env(extra = {}) {
  const base = { ...process.env };
  const pathKey = Object.keys(base).find((k) => k.toUpperCase() === "PATH") ?? "PATH";
  const path = base[pathKey];
  for (const k of Object.keys(base)) if (k.toUpperCase() === "PATH") delete base[k];
  return {
    ...base,
    // native form: Git Bash converts a Windows PATH itself at start
    PATH: `${bin}${delimiter}${path}`,
    FAKE_DIR: posix(fake),
    FAKE_KEYS: VOLUMES.join(" "),
    ROOTLESS_STATE_DIR: posix(state),
    ROOTLESS_SUBUID_FILE: posix(join(fake, "subuid")),
    ROOTLESS_SUBGID_FILE: posix(join(fake, "subgid")),
    ROOTLESS_SYSTEMD_DIR: posix(join(work, "systemd")),
    ROOTLESS_TEST_EUID: "1000",
    MSYS_NO_PATHCONV: "1",
    ...extra,
  };
}

function run(name, args, extra = {}) {
  const r = spawnSync("bash", [script(name), ...args], { encoding: "utf8", env: env(extra) });
  return { code: r.status, out: `${r.stdout}${r.stderr}` };
}

// Source lib.sh and run one function.
function lib(fn, extra = {}) {
  const r = spawnSync("bash", ["-c", `set -euo pipefail; . "${script("lib.sh")}"; ${fn}`], { encoding: "utf8", env: env(extra) });
  return { code: r.status, out: `${r.stdout}${r.stderr}`, stdout: r.stdout };
}

const calls = () => (existsSync(join(fake, "calls.log")) ? readFileSync(join(fake, "calls.log"), "utf8") : "");

// ---------------------------------------------------------------------------------------------
describe("scripts/rootless lib.sh — uid mapping from /etc/subuid (T172o 2d)", () => {
  beforeEach(setup);
  afterEach(() => rmSync(work, { recursive: true, force: true }));

  test("subid_range finds the user's single range by name or uid", () => {
    assert.equal(lib(`subid_range skinora 1001 "$ROOTLESS_SUBUID_FILE"`).stdout.trim(), "165536 65536");
    writeFileSync(join(fake, "subuid"), "ubuntu:100000:65536\n1001:300000:70000\n");
    assert.equal(lib(`subid_range skinora 1001 "$ROOTLESS_SUBUID_FILE"`).stdout.trim(), "300000 70000");
  });

  test("subid_range stops on no range, two ranges, a short range, a malformed line", () => {
    for (const [content, msg] of [
      ["ubuntu:100000:65536\n", /has no range/],
      ["skinora:165536:65536\nskinora:300000:65536\n", /has 2 ranges/],
      ["skinora:165536:1000\n", /at least 65536/],
      ["skinora:abc:65536\n", /malformed/],
    ]) {
      writeFileSync(join(fake, "subuid"), content);
      const r = lib(`subid_range skinora 1001 "$ROOTLESS_SUBUID_FILE"`);
      assert.notEqual(r.code, 0, content);
      assert.match(r.out, msg);
    }
  });

  test("map_container_id: 0 → the user, n → start + n - 1, outside the range stops", () => {
    assert.equal(lib("map_container_id 0 1001 165536 65536").stdout.trim(), "1001");
    assert.equal(lib("map_container_id 10001 1001 165536 65536").stdout.trim(), "175536");
    assert.equal(lib("map_container_id 1 1001 165536 65536").stdout.trim(), "165536");
    assert.equal(lib("map_container_id 65534 1001 165536 65536").stdout.trim(), "231069");
    // a different range gives a different host uid — nothing is hard-coded
    assert.equal(lib("map_container_id 10001 1002 231072 65536").stdout.trim(), "241072");
    let r = lib("map_container_id 65537 1001 165536 65536");
    assert.notEqual(r.code, 0);
    assert.match(r.out, /outside the mapped range/);
    r = lib("map_container_id x 1001 165536 65536");
    assert.notEqual(r.code, 0);
    assert.match(r.out, /non-numeric/);
  });

  test("next_free_subid_start is after every range of both files; overlap stops", () => {
    writeFileSync(join(fake, "subuid"), "ubuntu:100000:65536\n");
    writeFileSync(join(fake, "subgid"), "ubuntu:100000:65536\nother:200000:65536\n");
    assert.equal(lib(`next_free_subid_start "$ROOTLESS_SUBUID_FILE" "$ROOTLESS_SUBGID_FILE"`).stdout.trim(), "265536");
    writeFileSync(join(fake, "subuid"), "");
    writeFileSync(join(fake, "subgid"), "");
    assert.equal(lib(`next_free_subid_start "$ROOTLESS_SUBUID_FILE" "$ROOTLESS_SUBGID_FILE"`).stdout.trim(), "100000");
    writeFileSync(join(fake, "subuid"), "ubuntu:100000:65536\nskinora:150000:65536\n");
    const r = lib(`subid_check_no_overlap skinora 1001 "$ROOTLESS_SUBUID_FILE"`);
    assert.notEqual(r.code, 0);
    assert.match(r.out, /overlaps ubuntu/);
  });
});

describe("scripts/rootless lib.sh — manifests, SQL, volume list", () => {
  beforeEach(setup);
  afterEach(() => rmSync(work, { recursive: true, force: true }));

  test("archive_manifest is order independent; compare_manifests stops on a changed byte", () => {
    const d = posix(join(fake, "root", "vols", vol("skinora-db-data")));
    const a = posix(join(work, "a.tar"));
    const b = posix(join(work, "b.tar"));
    // same entries, different order in the archive (GNU tar of Git Bash / Linux, not bsdtar)
    const r = lib(`tar --numeric-owner -C "${d}" -cf "${a}" . && \
      tar --numeric-owner --no-recursion -C "${d}" -cf "${b}" "./sub dir/ledger.json" ./data.bin "./sub dir" . && \
      archive_manifest "${a}" > "${a}.m" && archive_manifest "${b}" > "${b}.m" && compare_manifests "${a}.m" "${b}.m" vol`);
    assert.equal(r.code, 0, r.out);
    assert.match(r.out, /OK vol: manifest equal \(4 2 /);
    assert.match(readFileSync(join(work, "a.tar.m"), "utf8"), /^F [0-9a-f]{64} \.\/sub dir\/ledger\.json$/m);
    appendFileSync(join(fake, "root", "vols", vol("skinora-db-data"), "data.bin"), "x");
    const r2 = lib(`tar --numeric-owner -C "${d}" -cf "${b}" . && archive_manifest "${b}" > "${b}.m" && compare_manifests "${a}.m" "${b}.m" vol`);
    assert.notEqual(r2.code, 0);
    assert.match(r2.out, /MISMATCH in vol/);
    assert.match(r2.out, /data\.bin/);
  });

  test("money_snapshot_sql names every money table, is read only and validates --as-of", () => {
    const r = lib("money_snapshot_sql; echo; money_snapshot_sql 2026-12-15T17:00:00Z");
    assert.equal(r.code, 0, r.out);
    for (const t of ["Transactions", "BlockchainTransactions", "PaymentAddresses", "ColdWalletTransfers", "OutboundRowClosures",
      "SellerPayoutIssues", "DepositRefundLimitLocks", "TransactionHistory", "AuditLogs", "__EFMigrationsHistory",
      // round 1, S4-5: outbox, dedup, idempotency, disputes
      "OutboxMessages", "ProcessedEvents", "ProcessedNonces", "ExternalIdempotencyRecords", "Disputes"]) {
      assert.match(r.stdout, new RegExp(`N'${t}'`));
    }
    assert.doesNotMatch(r.stdout, /TradeOffers/, "dropped by migration T117_P2P_Pivot");
    assert.equal(lib('echo "${#MONEY_TABLES[@]}"').stdout.trim(), String(MONEY_COUNT));
    // creation column: CreatedAt, else ProcessedAt (the two dedup tables have no CreatedAt)
    assert.match(r.stdout, /THEN N'CreatedAt'\s+WHEN COL_LENGTH\(N'dbo\.' \+ t\.n, 'ProcessedAt'\) IS NOT NULL THEN N'ProcessedAt'/);
    assert.doesNotMatch(r.stdout, /\b(INSERT|UPDATE|DELETE|DROP|ALTER|TRUNCATE|MERGE|xp_)\b/i);
    assert.doesNotMatch(r.stdout, /\$\(/, "sqlcmd would treat $( as a scripting variable");
    assert.match(r.stdout, /DECLARE @asof datetime2 = '2026-12-15T17:00:00'/);
    const bad = lib("money_snapshot_sql \"2026-12-15'; DROP TABLE x;--\"");
    assert.notEqual(bad.code, 0);
    assert.match(bad.out, /--as-of must be/);
  });

  test("VOLUME_KEYS equals docker-compose.yml's top-level volumes", () => {
    const compose = readFileSync(join(REPO, "docker-compose.yml"), "utf8").split(/\r?\n/);
    const start = compose.indexOf("volumes:");
    assert.ok(start > 0);
    const keys = [];
    for (const line of compose.slice(start + 1)) {
      if (/^\S/.test(line)) break;
      const m = /^ {2}([a-z0-9-]+):\s*$/.exec(line);
      if (m) keys.push(m[1]);
    }
    const r = lib('printf "%s\\n" "${VOLUME_KEYS[@]}"');
    assert.deepEqual(r.stdout.trim().split("\n").sort(), keys.sort());
    assert.deepEqual(keys.sort(), [...VOLUMES].sort());
  });

  // round 1, S4-4: `x="$(cmd | head)"` under pipefail ends the script with no word.
  test("first_lines: cuts after reading everything; a failing command stops WITH its reason", () => {
    const silent = lib('x="$(seq 1 200000 | head -n 2)"; echo "after $x"');
    assert.notEqual(silent.code, 0, "the old pattern: SIGPIPE ends the script");
    assert.doesNotMatch(silent.out, /after/);
    assert.doesNotMatch(silent.out, /STOP/, "…and says nothing");
    let r = lib('x="$(first_lines 2 seq 1 200000)"; echo "after $x"');
    assert.equal(r.code, 0, r.out);
    assert.match(r.stdout, /^after 1\n2$/m);
    r = lib('x="$(first_lines 3 false)"; echo "after $x"');
    assert.notEqual(r.code, 0);
    assert.match(r.out, /STOP: 'false' failed \(exit 1\) — not measured, stopping/);
    assert.doesNotMatch(r.out, /after/);
    r = lib('x="$(first_lines 3 true)"; echo "after [$x]"');
    assert.equal(r.code, 0, r.out);
    assert.match(r.stdout, /after \[\]/);
  });

  test("no script assigns from a `| head`/`| tail` pipeline without `|| true`; no `tr < /dev/urandom | head`", () => {
    for (const f of readdirSync(HERE).filter((n) => n.endsWith(".sh"))) {
      const lines = readFileSync(join(HERE, f), "utf8").split("\n");
      lines.forEach((line, i) => {
        if (/^\s*#/.test(line)) return;
        if (/=\s*"\$\(.*\|\s*(head|tail)\b/.test(line)) assert.match(line, /\|\| true\)"/, `${f}:${i + 1}: ${line.trim()}`);
        assert.doesNotMatch(line, /\/dev\/urandom\s*\|\s*head/, `${f}:${i + 1}: tr gets SIGPIPE → silent exit`);
      });
    }
  });

  // round 1, S4-6: the owners a rollback gives back one by one.
  test("owners_off_default: entries not root:root (backup dir: not 10001:10001), paths with spaces", () => {
    const rec = join(work, "own.txt");
    writeFileSync(rec, [
      "0:0 700 /opt/skinora",
      "1000:1000 644 /opt/skinora/notes.txt",
      "0:0 600 /opt/skinora/.env.trial",
      "0:0 700 /opt/skinora/backups/trial",
      "10001:10001 700 /opt/skinora/backups/trial/db",
      "10001:10001 600 /opt/skinora/backups/trial/db/a.bak",
      "0:0 600 /opt/skinora/backups/trial/db/b.bak",
      "5:5 700 /opt/skinora/backups/trial/dbx",
      "1000:0 644 /opt/skinora/sp ace.txt",
    ].join("\n") + "\n");
    const r = lib(`owners_off_default "${posix(rec)}" /opt/skinora/backups/trial/db`);
    assert.equal(r.code, 0, r.out);
    assert.deepEqual(r.stdout.trim().split("\n"), [
      "1000:1000 /opt/skinora/notes.txt",
      "0:0 /opt/skinora/backups/trial/db/b.bak",
      "5:5 /opt/skinora/backups/trial/dbx",
      "1000:0 /opt/skinora/sp ace.txt",
    ]);
  });

  // round 2, S4-3: the rollback's last check — another owner stops, another mode is information.
  test("ownership_rollback_check: an owner difference stops, a mode difference is only listed", () => {
    const rec = join(work, "before.txt");
    const now = join(work, "after.txt");
    writeFileSync(rec, [
      "0:0 700 /opt/skinora",
      "0:0 644 /opt/skinora/app.js",
      "1000:1000 644 /opt/skinora/notes.txt",
      "0:0 600 /opt/skinora/.env.trial",
      "0:0 644 /opt/skinora/sp ace.txt",
    ].join("\n") + "\n");
    const after = (lines) => writeFileSync(now, lines.join("\n") + "\n");
    after([
      "0:0 700 /opt/skinora",
      "0:0 664 /opt/skinora/app.js", // a checkout with skinora's umask
      "1000:1000 640 /opt/skinora/notes.txt", // a deliberate chmod
      "0:0 600 /opt/skinora/.env.trial",
      "0:0 644 /opt/skinora/sp ace.txt",
      "0:0 666 /opt/skinora/new.txt", // made after the move: not in the record, skipped here
    ]);
    let r = lib(`ownership_compare "${posix(rec)}" "${posix(now)}"`);
    assert.deepEqual(r.stdout.trim().split("\n"), ["MODE 644 -> 664 /opt/skinora/app.js", "MODE 644 -> 640 /opt/skinora/notes.txt"]);
    r = lib(`ownership_rollback_check "${posix(rec)}" "${posix(now)}"; echo after`);
    assert.equal(r.code, 0, r.out);
    assert.match(r.out, /INFO \(not a stop\) 2 path\(s\) have another mode than in \S+before\.txt \(before -> now, path\):\n    644 -> 664 \/opt\/skinora\/app\.js\n    644 -> 640 \/opt\/skinora\/notes\.txt/);
    assert.match(r.out, /OK every path that existed before the migration has its old owner back \(mode differences above: information only\)\nafter/);
    // bozma: one owner not given back (a path with a space) — stops; the mode lines are not the reason
    after([
      "0:0 700 /opt/skinora",
      "0:0 664 /opt/skinora/app.js",
      "1000:1000 644 /opt/skinora/notes.txt",
      "0:0 600 /opt/skinora/.env.trial",
      "1001:1001 644 /opt/skinora/sp ace.txt",
    ]);
    r = lib(`ownership_rollback_check "${posix(rec)}" "${posix(now)}"; echo after`);
    assert.notEqual(r.code, 0);
    assert.match(r.out, /STOP: owner differs from \S+before\.txt \(before -> now, path\):\n    0:0 -> 1001:1001 \/opt\/skinora\/sp ace\.txt/);
    assert.doesNotMatch(r.out, /STOP:[^\n]*\n(    [^\n]*\n)*    644 -> 664/);
    assert.doesNotMatch(r.out, /\nafter/);
    // 40-ownership --to root runs it after check_modes (the secret / .env.trial modes still stop there)
    const src = readFileSync(join(HERE, "40-ownership.sh"), "utf8");
    assert.match(src, /if \[ "\$APPLY" = 1 \]; then\n  check_modes\n[\s\S]*ownership_rollback_check "\$BEFORE" "\$AFTER"/);
  });

  // round 3, S4-2: compose's `config --images` and a container's .Config.Image compare
  test("image_ref_norm: one spelling per image reference", () => {
    const norm = (ref) => lib(`image_ref_norm '${ref}'`).stdout.trim();
    assert.equal(norm("nginx"), "nginx:latest");
    assert.equal(norm("docker.io/library/nginx:alpine"), "nginx:alpine");
    assert.equal(norm("library/redis:7-alpine"), "redis:7-alpine");
    assert.equal(norm("mcr.microsoft.com/mssql/server:2022-latest"), "mcr.microsoft.com/mssql/server:2022-latest");
    assert.equal(norm("skinora-trial-skinora-backend"), "skinora-trial-skinora-backend:latest");
    assert.equal(norm("localhost:5000/x"), "localhost:5000/x:latest");
    assert.equal(norm("alpine@sha256:ab12"), "alpine@sha256:ab12");
  });

  // round 3, S4-1: stderr kept apart, its last line in a reason
  test("log_stderr / stderr_tail: lines into the log, the last non-empty line in a reason; empty says nothing", () => {
    const f = join(work, "x.err");
    writeFileSync(f, "time=1 level=warning msg=a\nError: boom\n\n");
    let r = lib(`log_stderr "${posix(f)}" "compose config"; stderr_tail "${posix(f)}"`);
    assert.equal(r.code, 0, r.out);
    assert.match(r.stdout, /stderr of compose config \(3 line\(s\), kept in \S+x\.err\):\n    time=1 level=warning msg=a\n    Error: boom\n/);
    assert.match(r.stdout, /stderr → \S+x\.err: Error: boom$/);
    writeFileSync(f, "");
    r = lib(`log_stderr "${posix(f)}" "compose config"; stderr_tail "${posix(f)}"`);
    assert.equal(r.code, 0, r.out);
    assert.doesNotMatch(r.stdout, /stderr of/);
    assert.match(r.stdout, /^stderr → \S+x\.err$/);
  });

  test("live_tar_warnings_only: only GNU tar's 'file changed / removed while read' lines", () => {
    const f = join(work, "err.txt");
    const only = (text) => { writeFileSync(f, text); return lib(`live_tar_warnings_only "${posix(f)}" && echo yes || echo no`).stdout.trim(); };
    assert.equal(only("tar: ./data.mdf: file changed as we read it\ntar: ./log: File removed before we read it\n\n"), "yes");
    assert.equal(only("tar: ./a: b: file changed as we read it\n"), "yes");
    assert.equal(only(""), "no");
    assert.equal(only("tar: ./data.mdf: file changed as we read it\ntar: ./x: Cannot open: Permission denied\n"), "no");
    assert.equal(only("tar: ./data.mdf: File shrank by 10 bytes; padding with zeros\n"), "no");
  });
});

// ---------------------------------------------------------------------------------------------
describe("scripts/rootless — argument checks", () => {
  beforeEach(setup);
  afterEach(() => rmSync(work, { recursive: true, force: true }));

  const cases = [
    ["00-host-prepare.sh", ["--user", "root", "--run-id", "r1"], /not allowed/],
    ["00-host-prepare.sh", ["--user", "ubuntu", "--run-id", "r1"], /not allowed/],
    ["00-host-prepare.sh", ["--user", "skinora"], /--run-id must match/],
    ["00-host-prepare.sh", ["--user", "skinora", "--run-id", "../x"], /--run-id must match/],
    ["00-host-prepare.sh", ["--user", "skinora-prova", "--run-id", "r1"], /needs --memory-max/],
    ["00-host-prepare.sh", ["--user", "skinora", "--memory-max", "3G", "--run-id", "r1"], /rehearsal user only/],
    ["00-host-prepare.sh", ["--user", "skinora", "--run-id", "r1", "--bogus"], /unknown argument/],
    ["00-host-prepare.sh", ["--user", "skinora", "--run-id", "r1", "--apply"], /--apply needs root/],
    ["15-images.sh", ["--user", "nobody", "--run-id", "r1"], /not allowed/],
    ["15-images.sh", ["--user", "skinora-prova", "--run-id", "r1"], /must not use the live deployment/],
    ["20-export.sh", ["--from", "both", "--run-id", "r1"], /side must be/],
    ["20-export.sh", ["--from", "user", "--user", "skinora", "--live-copy", "--run-id", "r1"], /rehearsal's export from the root daemon only/],
    ["20-export.sh", ["--from", "root", "--run-id", "r1", "--apply"], /--apply needs root/],
    ["30-import.sh", ["--to", "user", "--user", "skinora-prova", "--run-id", "r1"], /must not use the live deployment/],
    ["30-import.sh", ["--to", "user", "--user", "skinora", "--deploy-dir", "/srv/x", "--run-id", "r1"], /works on \/opt\/skinora only/],
    ["30-import.sh", ["--to", "root", "--user", "skinora-prova", "--deploy-dir", "/home/skinora-prova/skinora", "--run-id", "r1"], /rehearsal never imports into the root daemon/],
    ["30-import.sh", ["--to", "user", "--user", "skinora", "--profiles", "x;rm", "--run-id", "r1"], /--profiles/],
    ["40-ownership.sh", ["--to", "user", "--user", "skinora-prova", "--deploy-dir", "relative", "--run-id", "r1"], /absolute path/],
    ["40-ownership.sh", ["--to", "root", "--user", "skinora-prova", "--deploy-dir", "/home/skinora-prova/skinora", "--run-id", "r1"], /deleted, not given back/],
    ["50-verify.sh", ["--side", "root", "--stage", "before", "--run-id", "r1", "--apply"], /read only/],
    ["50-verify.sh", ["--side", "root", "--stage", "later", "--run-id", "r1"], /--stage must be/],
    ["50-verify.sh", ["--side", "root", "--stage", "before", "--database", "x;--", "--run-id", "r1"], /plain name/],
    ["50-verify.sh", ["--side", "user", "--user", "skinora", "--stage", "after", "--skip-checkdb", "--run-id", "r1"], /--skip-checkdb is only/],
    ["50-verify.sh", ["--side", "user", "--user", "skinora", "--stage", "after", "--tailscale-ip", "10.0.0.1", "--network", "--run-id", "r1"], /100\.x\.y\.z/],
    ["60-root-docker.sh", ["--state", "maybe", "--run-id", "r1"], /--state must be/],
    ["70-prova.sh", ["restore", "--run-id", "r1"], /setup, db or teardown/],
    ["70-prova.sh", ["db", "--run-id", "r1", "--db-memory", "unlimited"], /--db-memory must look like/],
    ["70-prova.sh", ["setup", "--run-id", "r1", "--apply"], /--apply needs root/],
  ];
  for (const [name, args, msg] of cases) {
    test(`${name} ${args.join(" ")} → stops`, () => {
      const r = run(name, args);
      assert.notEqual(r.code, 0, r.out);
      assert.match(r.out, msg);
      assert.doesNotMatch(calls(), /^(docker (run|save|load|compose)|useradd|usermod|loginctl|apt-get|systemctl (disable|enable|mask|unmask|set-property|stop))/m);
    });
  }

  test("every script parses (bash -n) and runs under set -euo pipefail", () => {
    for (const f of readdirSync(HERE).filter((n) => n.endsWith(".sh"))) {
      const r = spawnSync("bash", ["-n", script(f)], { encoding: "utf8" });
      assert.equal(r.status, 0, `${f}: ${r.stderr}`);
      if (f !== "lib.sh") assert.match(readFileSync(join(HERE, f), "utf8"), /^set -euo pipefail$/m, f);
    }
  });

  test("no host-side read of a secret file; the container secret path appears only in the two container commands", () => {
    let inContainer = 0;
    for (const f of readdirSync(HERE).filter((n) => n.endsWith(".sh"))) {
      const src = readFileSync(join(HERE, f), "utf8");
      // reading commands or an input redirection on a host secret file
      assert.doesNotMatch(src, /\b(cat|less|more|tail|base64|xxd|od|cp|scp|rsync|sha256sum|md5sum)\b[^\n|;>]*secrets\/trial/, `${f} reads a secret file on the host`);
      assert.doesNotMatch(src, /<\s*"?[^\n"(]*secrets\/trial/, `${f} redirects a secret file into a command`);
      inContainer += (src.match(/\/run\/secrets\//g) || []).length;
    }
    assert.equal(inContainer, 2, "db_query (sa password) and the Grafana alert read — inside their containers");
  });
});

// ---------------------------------------------------------------------------------------------
describe("scripts/rootless — preview and the bozma table (fake docker)", () => {
  beforeEach(setup);
  afterEach(() => rmSync(work, { recursive: true, force: true }));

  test("20-export preview: measures, writes no archive, runs no container", () => {
    const r = run("20-export.sh", ["--from", "root", "--run-id", "r1"]);
    assert.equal(r.code, 0, r.out);
    assert.match(r.out, /PREVIEW \(not run\): export 9 volumes/);
    assert.ok(!existsSync(join(state, "r1", "export-root")));
    assert.doesNotMatch(calls(), /docker run/);
    assert.ok(readdirSync(join(state, "r1", "logs")).some((n) => n.startsWith("20-export")), "log file written");
  });

  test("20-export stops on a missing volume, an unexpected volume, a running stack", () => {
    writeFileSync(join(fake, "root", "volumes.txt"), VOLUMES.filter((k) => k !== "skinora-tron-deposit-refunds").map(vol).join("\n") + "\n");
    let r = run("20-export.sh", ["--from", "root", "--run-id", "r1"]);
    assert.notEqual(r.code, 0);
    assert.match(r.out, /skinora-trial_skinora-tron-deposit-refunds is missing/);

    writeFileSync(join(fake, "root", "volumes.txt"), [...VOLUMES.map(vol), "skinora-trial_skinora-steam-fake-state"].join("\n") + "\n");
    r = run("20-export.sh", ["--from", "root", "--run-id", "r1"]);
    assert.notEqual(r.code, 0);
    assert.match(r.out, /unexpected project volume.*steam-fake-state/);

    writeFileSync(join(fake, "root", "volumes.txt"), VOLUMES.map(vol).join("\n") + "\n");
    writeFileSync(join(fake, "root", "running.txt"), "c1\n");
    r = run("20-export.sh", ["--from", "root", "--run-id", "r1"]);
    assert.notEqual(r.code, 0);
    assert.match(r.out, /stack runs on the root daemon/);
  });

  test("bozma: a uid above 65535 in a volume stops the export (not mappable)", () => {
    const r = run("20-export.sh", ["--from", "root", "--run-id", "r1", "--apply"], { ROOTLESS_TEST_EUID: "0", FAKE_OWNER: "70000" });
    assert.notEqual(r.code, 0);
    assert.match(r.out, /max_uid=70000/);
    assert.match(r.out, /holds uid\/gid above 65535/);
    assert.ok(!existsSync(join(state, "r1", "export-root", "export.done")));
  });

  function exportAll(extraArgs = []) {
    const r = run("20-export.sh", ["--from", "root", "--run-id", "r1", "--apply", ...extraArgs], { ROOTLESS_TEST_EUID: "0" });
    assert.equal(r.code, 0, r.out);
    return r;
  }

  test("export → import: every volume arrives equal; the labels are compose's", () => {
    exportAll();
    const tsv = readFileSync(join(state, "r1", "export-root", "export.tsv"), "utf8").trim().split("\n");
    assert.equal(tsv.length, 1 + VOLUMES.length);
    const r = run("30-import.sh", ["--to", "user", "--user", "skinora", "--run-id", "r1", "--apply"], { ROOTLESS_TEST_EUID: "0" });
    assert.equal(r.code, 0, r.out);
    for (const k of VOLUMES) assert.match(r.out, new RegExp(`OK skinora-trial_${k}: manifest equal`));
    assert.match(r.out, /OK 9 volumes exist with compose labels/);
    assert.ok(existsSync(join(state, "r1", "verify-user", "import.done")));
    assert.match(calls(), /docker compose -p skinora-trial .*up --no-start --no-build --pull never/);
    assert.equal(readFileSync(join(fake, "user", "vols", vol("skinora-db-data"), "data.bin"), "utf8"), "content of skinora-db-data\n");
  });

  test("bozma: content that differs after import stops", () => {
    exportAll();
    const r = run("30-import.sh", ["--to", "user", "--user", "skinora", "--run-id", "r1", "--apply"],
      { ROOTLESS_TEST_EUID: "0", FAKE_CORRUPT: vol("skinora-ethereum-tx-journal") });
    assert.notEqual(r.code, 0);
    assert.match(r.out, /MISMATCH in skinora-trial_skinora-ethereum-tx-journal/);
    assert.ok(!existsSync(join(state, "r1", "verify-user", "import.done")));
  });

  test("bozma: a corrupted archive stops before anything is imported", () => {
    exportAll();
    appendFileSync(join(state, "r1", "export-root", "skinora-db-data.tar"), "garbage");
    const r = run("30-import.sh", ["--to", "user", "--user", "skinora", "--run-id", "r1", "--apply"], { ROOTLESS_TEST_EUID: "0" });
    assert.notEqual(r.code, 0);
    assert.match(r.out, /does not match its sha256/);
    assert.doesNotMatch(calls(), /docker compose .*up --no-start/);
  });

  test("bozma: a volume missing on the target after compose stops", () => {
    exportAll();
    const r = run("30-import.sh", ["--to", "user", "--user", "skinora", "--run-id", "r1", "--apply"],
      { ROOTLESS_TEST_EUID: "0", FAKE_MISSING_ON_TARGET: "skinora-redis-data" });
    assert.notEqual(r.code, 0);
    assert.match(r.out, /skinora-trial_skinora-redis-data is missing on the user daemon/);
  });

  test("bozma: a volume not created by compose (labels) stops", () => {
    exportAll();
    writeFileSync(join(fake, "user", "badlabel"), "");
    const r = run("30-import.sh", ["--to", "user", "--user", "skinora", "--run-id", "r1", "--apply"], { ROOTLESS_TEST_EUID: "0" });
    assert.notEqual(r.code, 0);
    assert.match(r.out, /carries labels 'x y'/);
  });

  test("bozma: a rehearsal (--live-copy) export is never imported for the real user", () => {
    writeFileSync(join(fake, "root", "running.txt"), "c1\n");
    exportAll(["--live-copy"]);
    const r = run("30-import.sh", ["--to", "user", "--user", "skinora", "--run-id", "r1", "--apply"], { ROOTLESS_TEST_EUID: "0" });
    assert.notEqual(r.code, 0);
    assert.match(r.out, /--live-copy \(rehearsal\) export — never imported for the real user/);
  });

  test("bozma: a target whose containers already ran is not overwritten", () => {
    exportAll();
    writeFileSync(join(fake, "user", "all.txt"), "u1\n");
    writeFileSync(join(fake, "user", "started"), "2026-12-20T10:00:00Z\n");
    const r = run("30-import.sh", ["--to", "user", "--user", "skinora", "--run-id", "r1", "--apply"], { ROOTLESS_TEST_EUID: "0" });
    assert.notEqual(r.code, 0);
    assert.match(r.out, /has run before/);
  });

  test("rollback guard: --to root needs the rootless export and the pre-migration export intact", () => {
    const root0 = { ROOTLESS_TEST_EUID: "0" };
    exportAll();
    // the rootless side's export (export-user) does not exist yet
    let r = run("30-import.sh", ["--to", "root", "--user", "skinora", "--run-id", "r1", "--apply"], root0);
    assert.notEqual(r.code, 0);
    assert.match(r.out, /export-user has no export\.done/);
    // migrate, export the rootless side, then damage the pre-migration archive
    r = run("30-import.sh", ["--to", "user", "--user", "skinora", "--run-id", "r1", "--apply"], root0);
    assert.equal(r.code, 0, r.out);
    r = run("20-export.sh", ["--from", "user", "--user", "skinora", "--run-id", "r1", "--apply"], root0);
    assert.equal(r.code, 0, r.out);
    appendFileSync(join(state, "r1", "export-root", "skinora-tron-deposit-refunds.tar"), "x");
    r = run("30-import.sh", ["--to", "root", "--user", "skinora", "--run-id", "r1", "--apply"], root0);
    assert.notEqual(r.code, 0);
    assert.match(r.out, /rollback guard/);
    assert.match(r.out, /export-root: an archive does not match its sha256/);
    assert.doesNotMatch(readFileSync(join(fake, "root", "calls.log"), "utf8"), /up --no-start/,
      "nothing was created on the root daemon");
  });

  test("50-verify: equal money tables pass; a changed row count stops (bozma)", () => {
    const full = moneyRows((i) => `T${i}|${i}|2026-12-15T16:00:0${i % 10}|-`);
    writeFileSync(join(fake, "root", "money.tsv"), full);
    writeFileSync(join(fake, "user", "money.tsv"), full);
    let r = run("50-verify.sh", ["--side", "root", "--stage", "before", "--db-only", "--run-id", "r1"]);
    assert.equal(r.code, 0, r.out);
    r = run("50-verify.sh", ["--side", "user", "--user", "skinora", "--stage", "after", "--db-only", "--run-id", "r1"]);
    assert.equal(r.code, 0, r.out);
    assert.match(r.out, /db\.money\.equal\s+PASS/);
    writeFileSync(join(fake, "user", "money.tsv"), full.replace("T3|3|", "T3|4|"));
    r = run("50-verify.sh", ["--side", "user", "--user", "skinora", "--stage", "after", "--db-only", "--run-id", "r1"]);
    assert.notEqual(r.code, 0);
    assert.match(r.out, /db\.money\.equal\s+FAIL/);
    // one table short (a missing table is a SQL error in the real query; here: fewer lines)
    writeFileSync(join(fake, "user", "money.tsv"), full.split("\n").slice(1).join("\n"));
    r = run("50-verify.sh", ["--side", "user", "--user", "skinora", "--stage", "after", "--db-only", "--run-id", "r1"]);
    assert.notEqual(r.code, 0);
    assert.match(r.out, /db\.money\.snapshot\s+FAIL\s+18 lines for 19 tables/);
  });

  test("50-verify --phase rollback: its own before/after pair, the forward pair untouched", () => {
    const fwd = moneyRows((i) => `T${i}|${i}|-|-`);
    const now = fwd.replace("T0|0|", "T0|5|"); // new money rows made on the rootless stack
    writeFileSync(join(fake, "root", "money.tsv"), fwd);
    let r = run("50-verify.sh", ["--side", "root", "--stage", "before", "--db-only", "--run-id", "r1"]);
    assert.equal(r.code, 0, r.out);
    writeFileSync(join(fake, "user", "money.tsv"), now);
    r = run("50-verify.sh", ["--side", "user", "--user", "skinora", "--stage", "before", "--db-only", "--phase", "rollback", "--run-id", "r1"]);
    assert.equal(r.code, 0, r.out);
    writeFileSync(join(fake, "root", "money.tsv"), now);
    r = run("50-verify.sh", ["--side", "root", "--stage", "after", "--db-only", "--phase", "rollback", "--run-id", "r1"]);
    assert.equal(r.code, 0, r.out);
    assert.match(r.out, /db\.money\.equal\s+PASS/);
    assert.equal(readFileSync(join(state, "r1", "verify", "money-before.tsv"), "utf8"), fwd);
    assert.ok(existsSync(join(state, "r1", "verify-rollback", "result-after-root-db.txt")));
    r = run("50-verify.sh", ["--side", "root", "--stage", "after", "--db-only", "--phase", "back", "--run-id", "r1"]);
    assert.notEqual(r.code, 0);
    assert.match(r.out, /--phase must be/);
  });

  test("50-verify: CHECKDB output or error fails the check", () => {
    const full = moneyRows((i) => `T${i}|${i}|-|-`);
    writeFileSync(join(fake, "root", "money.tsv"), full);
    writeFileSync(join(fake, "root", "checkdb"), "Msg 8928, Level 16: Object ID 5 ... could not be processed.\n");
    const r = run("50-verify.sh", ["--side", "root", "--stage", "before", "--db-only", "--run-id", "r1"]);
    assert.notEqual(r.code, 0);
    assert.match(r.out, /db\.checkdb\s+FAIL/);
  });

  // round 1, S1-1: on start the backend's restart recovery writes (AuditLogs
  // TIMEOUT_AUTO_EXTENDED, active transactions' deadlines) — expected while the stack runs.
  test("50-verify S1-1: with the stack running the money snapshot is only written; the --db-only pair fails on the same difference", () => {
    const before = moneyRows((i) => `T${i}|${i}|2026-12-15T16:00:00|-`);
    const started = before.replace("T0|0|2026-12-15T16:00:00|-", "T0|1|2026-12-15T16:30:00|-");
    writeFileSync(join(fake, "root", "money.tsv"), before);
    let r = run("50-verify.sh", ["--side", "root", "--stage", "before", "--db-only", "--run-id", "r1"]);
    assert.equal(r.code, 0, r.out);
    writeFileSync(join(fake, "user", "money.tsv"), before);
    r = run("50-verify.sh", ["--side", "user", "--user", "skinora", "--stage", "after", "--db-only", "--run-id", "r1"]);
    assert.equal(r.code, 0, r.out);
    assert.match(r.out, /db\.money\.equal\s+PASS/);

    // runbook "Gerçek taşıma" step 7: the whole stack up, then measured
    writeFileSync(join(fake, "user", "money.tsv"), started);
    r = run("50-verify.sh", ["--side", "user", "--user", "skinora", "--stage", "after", "--run-id", "r1"]);
    assert.match(r.out, /db\.money\.snapshot\s+PASS\s+19 tables → \S*money-after-stack-\d{6}\.tsv \(snapshot only: stack running, equality is the --db-only pair\)/);
    assert.doesNotMatch(r.out, /db\.money\.equal/);
    assert.match(r.out, /INFO \(not a check\) stack-running snapshot vs money-before\.tsv:\n    < T0\|0\|2026-12-15T16:00:00\|-\n    > T0\|1\|2026-12-15T16:30:00\|-/);
    const result = readFileSync(join(state, "r1", "verify", "result-after-user.txt"), "utf8");
    assert.doesNotMatch(result, /^db\.\S+\s+(FAIL|UNMEASURED)/m, result);
    // the --db-only files are untouched; the stack snapshot has its own name
    assert.equal(readFileSync(join(state, "r1", "verify", "money-after.tsv"), "utf8"), before);
    assert.ok(readdirSync(join(state, "r1", "verify")).some((n) => /^money-after-stack-\d{6}\.tsv$/.test(n)));

    // bozma: the same difference in the --db-only pair (nothing should write) fails
    r = run("50-verify.sh", ["--side", "user", "--user", "skinora", "--stage", "after", "--db-only", "--run-id", "r1"]);
    assert.notEqual(r.code, 0);
    assert.match(r.out, /db\.money\.equal\s+FAIL\s+differs: .*T0\|1\|/);
  });

  test("50-verify S4-8: the Tailscale address passes only with no connection (000); any HTTP code fails", () => {
    writeFileSync(join(fake, "root", "money.tsv"), moneyRows((i) => `T${i}|${i}|-|-`));
    for (const [code, want] of [["000", "PASS"], ["401", "FAIL"], ["403", "FAIL"], ["503", "FAIL"], ["200", "FAIL"], ["302", "FAIL"]]) {
      writeFileSync(join(fake, "root", "ts_code"), code);
      const r = run("50-verify.sh", ["--side", "root", "--stage", "before", "--db-only", "--network", "--tailscale-ip", "100.64.0.1", "--run-id", "r1"]);
      assert.match(r.out, new RegExp(`net\\.tailscale-panel\\s+${want}\\s`), `${code}: ${r.out}`);
      assert.match(r.out, /net\.outside-name\s+PASS/);
      const result = readFileSync(join(state, "r1", "verify", "result-before-root-db-net.txt"), "utf8");
      assert.doesNotMatch(result, /100\.64\.0\.1/, "the address is not written into the result");
    }
  });

  // ---- validation round 2 ----------------------------------------------------------------------
  // A running stack in the fake: compose's service list and one healthy container per service.
  const alertsJson = (...names) => JSON.stringify({
    status: "success",
    data: { alerts: names.map((n) => ({ labels: { alertname: n, severity: "critical" }, annotations: {}, state: "Alerting", activeAt: "2026-12-16T10:00:00Z", value: "1" })) },
  });
  function stackUp(side, services = ["skinora-backend", "skinora-db"]) {
    writeFileSync(join(fake, side, "services.txt"), services.join("\n") + "\n");
    writeFileSync(join(fake, side, "all.txt"), services.map((_, i) => `c${i + 1}`).join("\n") + "\n");
    services.forEach((s, i) => writeFileSync(join(fake, side, `cstate_c${i + 1}`), `${s} running 0 healthy\n`));
    writeFileSync(join(fake, side, "money.tsv"), moneyRows((i) => `T${i}|${i}|-|-`));
  }
  const line = (out, name) => (new RegExp(`^${name.replace(/\./g, "\\.")}\\s+(\\S+)\\s*(.*)$`, "m").exec(out) || [])[1];

  test("50-verify S1-1 (round 2): the rollback pair measures alerts — step 1 (rootless stack up) then step 6 PASS; a new alert FAILs; no step-1 list is UNMEASURED", () => {
    stackUp("user");
    stackUp("root");
    // rollback step 1: the rootless stack is still up (and failing — the reason for the rollback)
    writeFileSync(join(fake, "user", "alerts.json"), alertsJson("BackendDown"));
    let r = run("50-verify.sh", ["--side", "user", "--user", "skinora", "--stage", "before", "--phase", "rollback", "--run-id", "r1"]);
    assert.equal(line(r.out, "stack.alerts.read"), "PASS", r.out);
    assert.equal(readFileSync(join(state, "r1", "verify-rollback", "alerts-before.txt"), "utf8"), "BackendDown Alerting\n");
    // …then the stop and the database-only pair (step 1 and step 6a)
    r = run("50-verify.sh", ["--side", "user", "--user", "skinora", "--stage", "before", "--db-only", "--phase", "rollback", "--run-id", "r1"]);
    assert.equal(r.code, 0, r.out);
    r = run("50-verify.sh", ["--side", "root", "--stage", "after", "--db-only", "--phase", "rollback", "--run-id", "r1"]);
    assert.equal(r.code, 0, r.out);
    // step 6b: back on the root daemon, the stack up; the alert that fired before is not "new"
    writeFileSync(join(fake, "root", "alerts.json"), alertsJson("BackendDown"));
    r = run("50-verify.sh", ["--side", "root", "--stage", "after", "--phase", "rollback", "--run-id", "r1"]);
    for (const name of ["db.checkdb", "db.money.snapshot", "stack.containers", "stack.health", "stack.edge", "stack.alerts.read", "stack.alerts.no-new", "stack.ports"]) {
      assert.equal(line(r.out, name), "PASS", `${name}: ${r.out}`);
    }
    // the only line that cannot pass here is the test machine's: no /opt/skinora/nginx and no cloudflared
    const result = readFileSync(join(state, "r1", "verify-rollback", "result-after-root.txt"), "utf8");
    assert.deepEqual(result.split("\n").filter((l) => l && !/^\S+\s+PASS\s/.test(l)).map((l) => l.split(/\s+/)[0]), ["stack.realip-chain"]);
    // bozma: an alert that did not fire in step 1
    writeFileSync(join(fake, "root", "alerts.json"), alertsJson("BackendDown", "DatabaseBackupStale"));
    r = run("50-verify.sh", ["--side", "root", "--stage", "after", "--phase", "rollback", "--run-id", "r1"]);
    assert.notEqual(r.code, 0);
    assert.match(r.out, /stack\.alerts\.no-new\s+FAIL\s+new: DatabaseBackupStale Alerting;/);
    // step 1's stack measurement missing (another run-id): not measured, never PASS
    r = run("50-verify.sh", ["--side", "root", "--stage", "after", "--phase", "rollback", "--run-id", "r2"]);
    assert.notEqual(r.code, 0);
    assert.match(r.out, /stack\.alerts\.no-new\s+UNMEASURED\s+no \S*r2\/verify-rollback\/alerts-before\.txt — run --stage before with the stack up first \(rollback: step 1, before the stop\)/);
  });

  test("50-verify S4-4 (round 2): stack.containers is compared with compose config --services; empty or failed is never PASS", () => {
    stackUp("root");
    const containers = () => {
      const r = run("50-verify.sh", ["--side", "root", "--stage", "before", "--run-id", "r1"]);
      return { st: line(r.out, "stack.containers"), out: r.out };
    };
    let c = containers();
    assert.equal(c.st, "PASS", c.out);
    assert.match(c.out, /stack\.containers\s+PASS\s+2\/2 services of compose config --services up\/healthy/);
    // a service without a container (one never created)
    writeFileSync(join(fake, "root", "all.txt"), "c1\n");
    c = containers();
    assert.match(c.out, /stack\.containers\s+FAIL\s+no container for: skinora-db/);
    // no container at all / docker ps fails / compose lists nothing / compose fails
    writeFileSync(join(fake, "root", "all.txt"), "");
    assert.match(containers().out, /stack\.containers\s+FAIL\s+no skinora-trial container \(expected: skinora-backend skinora-db \)/);
    stackUp("root");
    writeFileSync(join(fake, "root", "ps_fail"), "");
    assert.match(containers().out, /stack\.containers\s+FAIL\s+docker ps failed \(exit 1\)/);
    rmSync(join(fake, "root", "ps_fail"));
    writeFileSync(join(fake, "root", "services.txt"), "");
    assert.match(containers().out, /stack\.containers\s+UNMEASURED\s+compose config --services listed no service/);
    writeFileSync(join(fake, "root", "config_fail"), "");
    assert.match(containers().out, /stack\.containers\s+FAIL\s+compose config --services failed \(exit 15\)/);
    rmSync(join(fake, "root", "config_fail"));
    // an unhealthy one; an extra project container (not in compose's list) is named, still checked
    stackUp("root");
    writeFileSync(join(fake, "root", "cstate_c2"), "skinora-db exited 1 -\n");
    assert.match(containers().out, /stack\.containers\s+FAIL\s+ skinora-db=exited\/-/);
    stackUp("root");
    writeFileSync(join(fake, "root", "all.txt"), "c1\nc2\nc3\n");
    writeFileSync(join(fake, "root", "cstate_c3"), "skinora-steam-fake running 0 healthy\n");
    c = containers();
    assert.equal(c.st, "PASS", c.out);
    assert.match(c.out, /INFO \(not a check\) project container\(s\) of a service compose config does not list: skinora-steam-fake/);
  });

  test("50-verify S4-4 (round 2): daemon.root-off — silence is UNMEASURED; a Grafana answer that is no alert list is UNMEASURED", () => {
    stackUp("user");
    const verify = () => run("50-verify.sh", ["--side", "user", "--user", "skinora", "--stage", "after", "--run-id", "r1"]).out;
    let out = verify();
    assert.match(out, /daemon\.root-off\s+PASS\s+root docker: active='inactive inactive ' enabled='masked masked '/);
    writeFileSync(join(fake, "systemctl_silent"), "");
    out = verify();
    assert.match(out, /daemon\.root-off\s+UNMEASURED\s+systemctl did not answer for both units/);
    rmSync(join(fake, "systemctl_silent"));
    writeFileSync(join(fake, "root_active"), "");
    assert.match(verify(), /daemon\.root-off\s+FAIL/);
    rmSync(join(fake, "root_active"));
    // Grafana: a login page instead of the alert list
    writeFileSync(join(fake, "user", "alerts.json"), "<html>login</html>");
    rmSync(join(state, "r1", "verify", "alerts-after.txt")); // written by the runs above
    out = verify();
    assert.match(out, /stack\.alerts\.read\s+UNMEASURED\s+Grafana's answer is not an alert list \('<html>login<\/html>'\)/);
    assert.doesNotMatch(out, /stack\.alerts\.no-new/);
    assert.ok(!existsSync(join(state, "r1", "verify", "alerts-after.txt")));
  });

  test("20-export S4-1 (round 2): --live-copy records tar's 'file changed' exit 1 and goes on; a real export stops on it; any other tar failure stops", () => {
    const root0 = { ROOTLESS_TEST_EUID: "0" };
    const changed = { FAKE_TAR_VOL: vol("skinora-db-data"), FAKE_TAR_EXIT: "1", FAKE_TAR_MSG: "tar: ./data.bin: file changed as we read it\\ntar: ./sub dir: file changed as we read it" };
    // rehearsal: the live stack runs
    writeFileSync(join(fake, "root", "running.txt"), "c1\n");
    let r = run("20-export.sh", ["--from", "root", "--live-copy", "--run-id", "p1", "--apply"], { ...root0, ...changed });
    assert.equal(r.code, 0, r.out);
    assert.match(r.out, /WARN: LIVE COPY: skinora-trial_skinora-db-data — tar exit 1: 2 file\(s\) changed or vanished while read/);
    const ex = join(state, "p1", "export-root");
    assert.equal(readFileSync(join(ex, "skinora-db-data.tar.changed"), "utf8"), "./data.bin\n./sub dir\n");
    assert.match(readFileSync(join(ex, "export.done"), "utf8"), /^live_copy=1\nlive_changed_files=2$/m);
    assert.ok(existsSync(join(ex, "skinora-db-data.tar")) && existsSync(join(ex, "skinora-tron-deposit-refunds.manifest")), "every volume exported");
    // the same exit 1 in a real export (stack stopped): stops, no export.done
    writeFileSync(join(fake, "root", "running.txt"), "");
    r = run("20-export.sh", ["--from", "root", "--run-id", "r1", "--apply"], { ...root0, ...changed });
    assert.notEqual(r.code, 0);
    assert.match(r.out, /STOP: tar exit 1 for skinora-trial_skinora-db-data: a file changed while read .* a real export never accepts that/);
    assert.ok(!existsSync(join(state, "r1", "export-root", "export.done")));
    // live copy, but exit 1 with another message too / a fatal tar error: stops
    writeFileSync(join(fake, "root", "running.txt"), "c1\n");
    r = run("20-export.sh", ["--from", "root", "--live-copy", "--run-id", "p2", "--apply"],
      { ...root0, ...changed, FAKE_TAR_MSG: "tar: ./data.bin: file changed as we read it\\ntar: ./x: Cannot open: Permission denied" });
    assert.notEqual(r.code, 0);
    assert.match(r.out, /STOP: tar exit 1 for skinora-trial_skinora-db-data with a message other than 'file changed\/removed while read'/);
    assert.ok(!existsSync(join(state, "p2", "export-root", "export.done")));
    r = run("20-export.sh", ["--from", "root", "--live-copy", "--run-id", "p3", "--apply"],
      { ...root0, ...changed, FAKE_TAR_EXIT: "2", FAKE_TAR_MSG: "tar: Error is not recoverable: exiting now" });
    assert.notEqual(r.code, 0);
    assert.match(r.out, /STOP: tar in the helper container failed for skinora-trial_skinora-db-data \(exit 2; lines above\)/);
    assert.match(r.out, /tar: Error is not recoverable/);
  });

  test("15-images S4-2: stops when a container runs another image than its tag points to now", () => {
    let r = run("15-images.sh", ["--user", "skinora", "--run-id", "r1"]);
    assert.equal(r.code, 0, r.out);
    assert.match(r.out, /images \(3; every container's running image id equals its tag's id\)/);
    assert.match(r.out, /PREVIEW \(not run\): docker save \(root\) \| docker load \(skinora\): 3 images/);
    writeFileSync(join(fake, "root", "cimage_c2"), "sha256:old\n");
    r = run("15-images.sh", ["--user", "skinora", "--run-id", "r2", "--apply"], { ROOTLESS_TEST_EUID: "0" });
    assert.notEqual(r.code, 0);
    assert.match(r.out, /STOP: container c2 runs image sha256:old, but the tag img-c2 now points to sha256:aa/);
    assert.doesNotMatch(calls(), /^docker (save|load)/m);
  });

  test("70-prova teardown S4-3: deletes only a rehearsal run's archive", () => {
    const er = join(state, "r1", "export-root");
    mkdirSync(er, { recursive: true });
    writeFileSync(join(er, "skinora-db-data.tar"), "pre-migration copy");
    // the real migration's export (live_copy=0): stops before anything, also with --apply
    writeFileSync(join(er, "export.done"), "from=root\nlive_copy=0\ntime=2026-12-16T10:00:00Z\n");
    let r = run("70-prova.sh", ["teardown", "--run-id", "r1", "--apply"], { ROOTLESS_TEST_EUID: "0" });
    assert.notEqual(r.code, 0);
    assert.match(r.out, /STOP: \S*export-root is not a rehearsal export \(export\.done has no live_copy=1\)/);
    assert.ok(existsSync(join(er, "skinora-db-data.tar")));
    assert.doesNotMatch(calls(), /^(userdel|loginctl|systemctl stop)/m);
    // no finished export and no prova-setup.txt: stops too
    rmSync(join(er, "export.done"));
    r = run("70-prova.sh", ["teardown", "--run-id", "r1"]);
    assert.notEqual(r.code, 0);
    assert.match(r.out, /has no export\.done and this run has no prova-setup\.txt/);
    // a rehearsal: setup ran in this run-id, or its export says live_copy=1
    writeFileSync(join(state, "r1", "prova-setup.txt"), "commit=x\n");
    r = run("70-prova.sh", ["teardown", "--run-id", "r1"]);
    assert.equal(r.code, 0, r.out);
    rmSync(join(state, "r1", "prova-setup.txt"));
    writeFileSync(join(er, "export.done"), "from=root\nlive_copy=1\ntime=2026-12-16T10:00:00Z\n");
    r = run("70-prova.sh", ["teardown", "--run-id", "r1"]);
    assert.equal(r.code, 0, r.out);
    assert.match(r.out, /export-root of run r1 is a rehearsal's/);
    assert.match(r.out, /PREVIEW \(not run\): remove the rehearsal/);
  });

  test("60-root-docker: off refuses while a root container runs; preview changes nothing", () => {
    writeFileSync(join(fake, "root_active"), "");
    writeFileSync(join(fake, "root", "running.txt"), "c1\n");
    let r = run("60-root-docker.sh", ["--state", "off", "--run-id", "r1"]);
    assert.notEqual(r.code, 0);
    assert.match(r.out, /still run on the root daemon/);
    writeFileSync(join(fake, "root", "running.txt"), "");
    r = run("60-root-docker.sh", ["--state", "off", "--run-id", "r1"]);
    assert.equal(r.code, 0, r.out);
    assert.match(r.out, /PREVIEW \(not run\): root Docker off/);
    assert.doesNotMatch(calls(), /systemctl (disable|mask)/);
  });

  // ---- validation round 3 ----------------------------------------------------------------------
  // compose's own warning (Compose v5.1.0, measured by the round 3 validator) for a variable
  // missing from .env.trial — written to stderr on every compose call, also when it succeeds
  const WARN = [
    'time="2026-12-16T10:00:00Z" level=warning msg="The \\"TELEGRAM_CHAT_ID\\" variable is not set. Defaulting to a blank string."',
    'time="2026-12-16T10:00:00Z" level=warning msg="The \\"ALERT_EMAIL_TO\\" variable is not set. Defaulting to a blank string."',
  ].join("\n") + "\n";

  test("50-verify S4-1 (round 3): compose's warnings go to their own .err file and the log; service list and query results come from stdout only", () => {
    const vdir = join(state, "r1", "verify");
    stackUp("root");
    stackUp("user");
    for (const side of ["root", "user"]) {
      writeFileSync(join(fake, side, "compose_warn"), WARN);
      writeFileSync(join(fake, side, "cli_warn"), "WARNING: a docker CLI warning\n");
    }
    // database pair: the warning lines are not result rows
    let r = run("50-verify.sh", ["--side", "root", "--stage", "before", "--db-only", "--run-id", "r1"]);
    assert.equal(r.code, 0, r.out);
    assert.match(r.out, /db\.checkdb\s+PASS/);
    assert.match(r.out, /db\.money\.snapshot\s+PASS\s+19 tables/);
    assert.doesNotMatch(readFileSync(join(vdir, "money-before.tsv"), "utf8"), /level=warning/);
    assert.equal(readFileSync(join(vdir, "money-before-root-db.err"), "utf8"), WARN);
    assert.equal(readFileSync(join(vdir, "checkdb-before-root-db.err"), "utf8"), WARN);
    assert.match(r.out, /stderr of the money query \(2 line\(s\), kept in \S+money-before-root-db\.err\):\n    time=\S+ level=warning msg="The \\"TELEGRAM_CHAT_ID\\" variable is not set/);
    // the other side warns too (or not at all): equal
    rmSync(join(fake, "user", "compose_warn"));
    r = run("50-verify.sh", ["--side", "user", "--user", "skinora", "--stage", "after", "--db-only", "--run-id", "r1"]);
    assert.equal(r.code, 0, r.out);
    assert.match(r.out, /db\.money\.equal\s+PASS/);
    // the stack: compose's list is the two services, not the warning lines
    r = run("50-verify.sh", ["--side", "root", "--stage", "before", "--run-id", "r1"]);
    assert.match(r.out, /stack\.containers\s+PASS\s+2\/2 services of compose config --services/, r.out);
    assert.doesNotMatch(r.out, /no container for:/);
    assert.equal(readFileSync(join(vdir, "compose-config-before-root.err"), "utf8"), WARN);
    assert.equal(readFileSync(join(vdir, "docker-ps-before-root.err"), "utf8"), "WARNING: a docker CLI warning\n");
    assert.match(readFileSync(join(vdir, "docker-inspect-before-root.err"), "utf8"), /^(WARNING: a docker CLI warning\n){2}$/);
    for (const name of ["db.checkdb", "db.money.snapshot", "stack.containers", "stack.alerts.read", "stack.ports"]) {
      assert.equal(line(r.out, name), "PASS", `${name}: ${r.out}`);
    }
    // the exit code is still checked: a failure with warnings FAILs with its reason
    writeFileSync(join(fake, "root", "config_fail"), "");
    r = run("50-verify.sh", ["--side", "root", "--stage", "before", "--run-id", "r1"]);
    assert.match(r.out, /stack\.containers\s+FAIL\s+compose config --services failed \(exit 15\) — stderr → \S+compose-config-before-root\.err: invalid compose file/);
    rmSync(join(fake, "root", "config_fail"));
    writeFileSync(join(fake, "root", "checkdb"), "Msg 8928, Level 16: Object ID 5 could not be processed.\n");
    writeFileSync(join(fake, "root", "checkdb_exit"), "1");
    writeFileSync(join(fake, "root", "money_exit"), "1");
    r = run("50-verify.sh", ["--side", "root", "--stage", "before", "--db-only", "--run-id", "r2"]);
    assert.notEqual(r.code, 0);
    assert.match(r.out, /db\.checkdb\s+FAIL\s+sqlcmd failed \(exit 1\): Msg 8928, Level 16.* — stderr → \S+checkdb-before-root-db\.err: time=/);
    assert.match(r.out, /db\.money\.snapshot\s+FAIL\s+query failed \(exit 1\): T0\|0\|.* — stderr → \S+money-before-root-db\.err: time=/);
  });

  test("15-images S4-2 (round 3): compose config --images is compared with the transfer list; an image nobody moves stops --apply, preview warns", () => {
    const images = (...l) => writeFileSync(join(fake, "root", "images.txt"), l.join("\n") + "\n");
    // compose's spelling differs from the container's (docker.io/library/, :latest): still the same image
    images("docker.io/library/img-c1:latest", "img-c2");
    writeFileSync(join(fake, "root", "compose_warn"), WARN);
    let r = run("15-images.sh", ["--user", "skinora", "--run-id", "r1"]);
    assert.equal(r.code, 0, r.out);
    assert.match(r.out, /OK compose config --images \(2\): every image is in the transfer list or already on skinora's daemon/);
    assert.match(r.out, /stderr of compose config --images \(2 line\(s\), kept in \S+r1\/compose-images-skinora\.err\)/);
    assert.match(calls(), /docker compose -p skinora-trial --project-directory \/opt\/skinora --env-file \/opt\/skinora\/\.env\.trial .*--profile ethereum --profile tunnel config --images/);
    // a one-shot's image: no container uses it, skinora's daemon does not have it
    images("img-c1", "img-c2", "alpine:3.20");
    writeFileSync(join(fake, "user", "noimage"), "");
    r = run("15-images.sh", ["--user", "skinora", "--run-id", "r1"]);
    assert.equal(r.code, 0, r.out);
    assert.match(r.out, /WARN: compose wants image\(s\) that no project container uses and skinora's daemon does not have: alpine:3\.20 \(on the root daemon\) — 30-import\.sh \(--pull never\) would stop inside the downtime; .* — --apply will stop here/);
    r = run("15-images.sh", ["--user", "skinora", "--run-id", "r2", "--apply"], { ROOTLESS_TEST_EUID: "0" });
    assert.notEqual(r.code, 0);
    assert.match(r.out, /STOP: compose wants image\(s\) .* alpine:3\.20 \(on the root daemon\) .* --apply stops before the transfer/);
    assert.doesNotMatch(calls(), /^docker (save|load)/m);
    // already on skinora's daemon: not a gap
    rmSync(join(fake, "user", "noimage"));
    r = run("15-images.sh", ["--user", "skinora", "--run-id", "r1"]);
    assert.equal(r.code, 0, r.out);
    assert.match(r.out, /image alpine:3\.20: compose wants it, no project container uses it — already on skinora's daemon/);
    assert.doesNotMatch(r.out, /WARN: compose wants/);
    // compose's list not measured (compose fails / lists nothing): preview warns, --apply stops
    writeFileSync(join(fake, "root", "images_fail"), "");
    r = run("15-images.sh", ["--user", "skinora", "--run-id", "r1"]);
    assert.equal(r.code, 0, r.out);
    assert.match(r.out, /WARN: compose config --images failed \(exit 15\) — stderr → \S+compose-images-skinora\.err: invalid compose file; compose's image list not measured — --apply will stop here/);
    r = run("15-images.sh", ["--user", "skinora", "--run-id", "r3", "--apply"], { ROOTLESS_TEST_EUID: "0" });
    assert.notEqual(r.code, 0);
    assert.match(r.out, /STOP: compose config --images failed \(exit 15\)/);
    rmSync(join(fake, "root", "images_fail"));
    images("");
    r = run("15-images.sh", ["--user", "skinora", "--run-id", "r4", "--apply"], { ROOTLESS_TEST_EUID: "0" });
    assert.notEqual(r.code, 0);
    assert.match(r.out, /STOP: compose config --images listed no image/);
    assert.doesNotMatch(calls(), /^docker (save|load)/m);
    // the rehearsal reads its own copy's compose files
    images("img-c1", "img-c2");
    r = run("15-images.sh", ["--user", "skinora-prova", "--deploy-dir", "/home/skinora-prova/skinora", "--run-id", "p1"]);
    assert.equal(r.code, 0, r.out);
    assert.match(calls(), /--project-directory \/home\/skinora-prova\/skinora .*config --images/);
  });

  test("50-verify S4-4 (round 3): stack.ports wants 8090, 3011 and 3012 all on 127.0.0.1 and names the missing one", () => {
    stackUp("root");
    const ports = (lines) => {
      if (lines) writeFileSync(join(fake, "ss.txt"), lines.join("\n") + "\n");
      return run("50-verify.sh", ["--side", "root", "--stage", "before", "--run-id", "r1"]).out;
    };
    assert.match(ports(), /stack\.ports\s+PASS\s+127\.0\.0\.1:3011 127\.0\.0\.1:3012 127\.0\.0\.1:8090/);
    assert.match(ports(["127.0.0.1:8090", "127.0.0.1:3012"]), /stack\.ports\s+FAIL\s+not listening: 127\.0\.0\.1:3011; listening: '127\.0\.0\.1:3012 127\.0\.0\.1:8090 '/);
    assert.match(ports(["127.0.0.1:8090"]), /stack\.ports\s+FAIL\s+not listening: 127\.0\.0\.1:3011 127\.0\.0\.1:3012;/);
    assert.match(ports(["127.0.0.1:8090", "127.0.0.1:3011", "127.0.0.1:3012", "0.0.0.0:3012"]), /stack\.ports\s+FAIL\s+not on 127\.0\.0\.1: 0\.0\.0\.0:3012;/);
    assert.match(ports(["127.0.0.1:22"]), /stack\.ports\s+FAIL\s+not listening: 127\.0\.0\.1:8090 127\.0\.0\.1:3011 127\.0\.0\.1:3012; listening: 'none'/);
  });

  test("50-verify S4-5 (round 3): a failing inspect of cloudflared writes a FAIL line with its reason and the script goes on", () => {
    const dep = join(work, "deploy");
    mkdirSync(join(dep, "nginx"), { recursive: true });
    writeFileSync(join(dep, "nginx", "nginx.conf"), "set_real_ip_from 172.30.161.250;\n");
    stackUp("user");
    writeFileSync(join(fake, "user", "cloudflared"), "cf1\n");
    const verify = () => run("50-verify.sh", ["--side", "user", "--user", "skinora-prova", "--deploy-dir", posix(dep), "--stage", "after", "--run-id", "r1"]).out;
    assert.match(verify(), /stack\.realip-chain\s+PASS\s+cloudflared 172\.30\.161\.250 = nginx set_real_ip_from/);
    writeFileSync(join(fake, "user", "inspect_fail"), "");
    const out = verify();
    assert.match(out, /stack\.realip-chain\s+FAIL\s+docker inspect of the cloudflared container failed \(exit 1\) — stderr → \S+realip-inspect-after-user\.err: Error response from daemon: No such object: cf1/);
    // the lines after it are still written (no silent end under set -e)
    assert.match(out, /stack\.ports\s+PASS/);
    assert.match(out, /daemon\.rootless\s+PASS/);
    assert.match(readFileSync(join(state, "r1", "verify", "result-after-user.txt"), "utf8"), /^stack\.realip-chain\s+FAIL/m);
  });
});

// ---------------------------------------------------------------------------------------------
describe("00-host-prepare.sh — preview and AppArmor", () => {
  beforeEach(() => {
    setup();
    writeFileSync(join(fake, "os-release"), 'ID=ubuntu\nVERSION_ID="24.04"\n');
    mkdirSync(join(fake, "apparmor"));
    rmSync(join(fake, "users", "skinora"));
  });
  afterEach(() => rmSync(work, { recursive: true, force: true }));
  // ROOTLESS_APPARMOR_PROFILES: the kernel's loaded-profile list (/sys/kernel/security/apparmor/profiles).
  // Always a fake file — the CI runner has the real one, unreadable by a non-root user.
  const extra = (more = {}) => ({
    ROOTLESS_OS_RELEASE: posix(join(fake, "os-release")),
    ROOTLESS_APPARMOR_DIR: posix(join(fake, "apparmor")),
    ROOTLESS_APPARMOR_PROFILES: posix(join(fake, "apparmor-loaded")),
    ...more,
  });
  // the path the script will find, measured the same way (command -v)
  const rootlesskitPath = () => {
    const rk = spawnSync("bash", ["-c", "command -v rootlesskit"], { encoding: "utf8", env: env() }).stdout.trim();
    assert.match(rk, /rootlesskit$/);
    return rk;
  };
  const writeProfile = (head) =>
    writeFileSync(join(fake, "apparmor", "rootlesskit"), `abi <abi/4.0>,\ninclude <tunables/global>\n\n${head} flags=(unconfined) {\n  userns,\n}\n`);
  const noChange = () => assert.doesNotMatch(calls(), /^(useradd|usermod|loginctl|apt-get|setuptool|systemctl)/m);

  test("stops when no AppArmor profile attaches to the installed rootlesskit", () => {
    writeFileSync(join(fake, "apparmor", "rootlesskit"), "profile rootlesskit /usr/bin/rootlesskit flags=(unconfined) {\n  userns,\n}\n");
    const r = run("00-host-prepare.sh", ["--user", "skinora", "--run-id", "r1"], extra());
    assert.notEqual(r.code, 0);
    assert.match(r.out, /no AppArmor profile .* attaches to .*rootlesskit/);
  });

  test("stops on another Ubuntu release", () => {
    writeFileSync(join(fake, "os-release"), 'ID=ubuntu\nVERSION_ID="22.04"\n');
    const r = run("00-host-prepare.sh", ["--user", "skinora", "--run-id", "r1"], extra());
    assert.notEqual(r.code, 0);
    assert.match(r.out, /Ubuntu 24.04 only/);
  });

  // Both forms that attach a profile to a path: named, and the path as the name
  // (the Docker docs' form for rootlesskit on Ubuntu 24.04).
  for (const form of ["named", "path"]) {
    test(`preview (${form} AppArmor profile): every step is listed with its rollback, nothing is changed`, () => {
      const rk = rootlesskitPath();
      writeProfile(form === "named" ? `profile rootlesskit ${rk}` : `"${rk}"`);
      // loaded under its name: the given name, or the path when the path is the name
      writeFileSync(join(fake, "apparmor-loaded"), `docker-default (enforce)\n${form === "named" ? "rootlesskit" : rk} (unconfined)\n`);
      writeFileSync(join(fake, "subuid"), "ubuntu:100000:65536\n");
      writeFileSync(join(fake, "subgid"), "ubuntu:100000:65536\n");
      const r = run("00-host-prepare.sh", ["--user", "skinora", "--run-id", "r1"], extra());
      assert.equal(r.code, 0, r.out);
      assert.match(r.out, form === "named" ? /profile 'rootlesskit'/ : /profile '[^']*rootlesskit'/);
      assert.match(r.out, /AppArmor: profile '[^']*rootlesskit' loaded: \S*rootlesskit \(unconfined\)/);
      for (const step of [/install uidmap slirp4netns/, /create user skinora/, /otherwise 165536-231071/, /TimeoutStopSec=90 on user@<uid>\.service/, /enable-linger skinora/,
        /docker.service drop-in \(slirp4netns, builtin ports, host loopback off\)/, /dockerd-rootless-setuptool.sh install/]) {
        assert.match(r.out, step);
      }
      assert.equal((r.out.match(/PREVIEW \(not run\)/g) || []).length, (r.out.match(/rollback:/g) || []).length);
      noChange();
    });
  }

  test("bozma: the profile exists but is not loaded — stops", () => {
    writeProfile(`profile rootlesskit ${rootlesskitPath()}`);
    writeFileSync(join(fake, "apparmor-loaded"), "docker-default (enforce)\nrootlesskit-old (unconfined)\n");
    const r = run("00-host-prepare.sh", ["--user", "skinora", "--run-id", "r1"], extra());
    assert.notEqual(r.code, 0);
    assert.match(r.out, /STOP: AppArmor profile 'rootlesskit' exists but is not loaded/);
    noChange();
  });

  // round 3, S4-6: an existing user is taken only when it cannot log in either
  test("S4-6 (round 3): an existing user needs a locked password (passwd -S: L) and a nologin shell, or it stops", () => {
    writeProfile(`profile rootlesskit ${rootlesskitPath()}`);
    writeFileSync(join(fake, "apparmor-loaded"), "rootlesskit (unconfined)\n");
    const existing = (shell) => writeFileSync(join(fake, "users", "skinora"), `skinora:x:1001:1001::${posix(join(work, "home", "skinora"))}:${shell}\n`);
    const prepare = (more = {}, args = []) => run("00-host-prepare.sh", ["--user", "skinora", "--run-id", "r1", ...args], extra(more));
    existing("/usr/sbin/nologin");
    let r = prepare();
    assert.equal(r.code, 0, r.out);
    assert.match(r.out, /user skinora: password locked \(passwd -S: L\), shell \/usr\/sbin\/nologin/);
    assert.match(calls(), /^passwd -S skinora$/m);
    noChange();
    // a password that can be used (P) / no password (NP) stops
    for (const st of ["P", "NP"]) {
      writeFileSync(join(fake, "passwd_state"), st);
      r = prepare();
      assert.notEqual(r.code, 0);
      assert.match(r.out, new RegExp(`STOP: user skinora exists and its password is not locked \\(passwd -S: 'skinora ${st} 12/16/2026 0 99999 7 -1'\\) — lock it \\(passwd -l skinora\\)`));
    }
    rmSync(join(fake, "passwd_state"));
    // a login shell stops (before passwd -S is even asked)
    existing("/bin/bash");
    r = prepare();
    assert.notEqual(r.code, 0);
    assert.match(r.out, /STOP: user skinora exists with shell '\/bin\/bash' — it must be nologin/);
    // passwd -S cannot be read (not root): preview warns, --apply stops before any change
    existing("/usr/sbin/nologin");
    writeFileSync(join(fake, "passwd_fail"), "");
    r = prepare();
    assert.equal(r.code, 0, r.out);
    assert.match(r.out, /WARN: passwd -S skinora failed \(exit 1; not root\?\) — password state not measured; --apply will stop here/);
    r = prepare({ ROOTLESS_TEST_EUID: "0" }, ["--apply"]);
    assert.notEqual(r.code, 0);
    assert.match(r.out, /STOP: passwd -S skinora failed \(exit 1; stderr → \S+passwd-S-skinora\.err: passwd: You may not view or modify password information for skinora\.\) — password state not measured; --apply stops \(fail-closed\)/);
    assert.doesNotMatch(r.out, /DO: /);
    noChange();
  });

  // Unreadable is not "not loaded" (grep exit 2, not 1): preview says "not measured",
  // --apply stops. "permission denied" is the CI runner's case (non-root); it needs
  // Linux file modes and a non-root user.
  const canDenyRead = !IS_WIN && process.getuid?.() !== 0;
  for (const why of ["missing", "permission denied"]) {
    test(`bozma: the loaded-profile list cannot be read (${why}) — preview warns, --apply stops`,
      { skip: why !== "missing" && !canDenyRead && "needs Linux file modes and a non-root user" }, () => {
        writeProfile(`profile rootlesskit ${rootlesskitPath()}`);
        if (why !== "missing") {
          writeFileSync(join(fake, "apparmor-loaded"), "rootlesskit (unconfined)\n");
          chmodSync(join(fake, "apparmor-loaded"), 0o000);
        }
        let r = run("00-host-prepare.sh", ["--user", "skinora", "--run-id", "r1"], extra());
        assert.equal(r.code, 0, r.out);
        assert.match(r.out, /WARN: cannot read \S*apparmor-loaded \(grep exit 2; not root\?\) — loaded state of AppArmor profile 'rootlesskit' not measured/);
        assert.match(r.out, /PREVIEW \(not run\): create user skinora/);
        r = run("00-host-prepare.sh", ["--user", "skinora", "--run-id", "r2", "--apply"], extra({ ROOTLESS_TEST_EUID: "0" }));
        assert.notEqual(r.code, 0);
        assert.match(r.out, /STOP: cannot read \S*apparmor-loaded \(grep exit 2\) — .* --apply stops \(fail-closed\)/);
        assert.doesNotMatch(r.out, /DO: /);
        noChange();
      });
  }
});

// ---------------------------------------------------------------------------------------------
// T172p — uid/gid of a rootless user, the rehearsal's teardown by units, the STOP line.
// (2026-12-16: useradd gave skinora-prova uid 1001, the uid of the live frontend's `nextjs`
// in root Docker; the teardown's `pkill -KILL -u 1001` killed the frontend; the STOP line
// was in neither the log file nor the unit's journal.)

// One host_processes line: pid, ruid euid suid fuid, rgid egid sgid fgid, cgroup.
const proc = (pid, uid, gid, cgroup) => `${pid} ${uid} ${uid} ${uid} ${uid} ${gid} ${gid} ${gid} ${gid} ${cgroup}\n`;
const LIVE_FRONTEND = "0::/system.slice/docker-f1e2.scope"; // a root Docker container's cgroup
const inSlice = (uid) => `0::/user.slice/user-${uid}.slice/user@${uid}.service/app.slice/docker.service`;

// Commands that pick processes by uid or user name and signal them. kill -0 <pid> (is it
// alive) and a kill by unit (systemctl stop) are not among them.
const SIGNAL_BY_USER = [
  /\bpkill\b/, /\bkillall\b/, /\bskill\b/, /\bsnice\b/,
  /\bkill\b[^\n]*\$\(\s*pgrep\b/, /\bkill\b[^\n]*`\s*pgrep\b/, /\bpgrep\b[^\n]*\|\s*xargs\b[^\n]*\bkill\b/,
  /\bloginctl\s+(kill-user|terminate-user)\b/,
  /\bkill\s+(-\S+\s+)*-1\b/, // kill -1: every process the caller may signal (e.g. after runuser)
  /\bfuser\b[^\n]*\s-k\b/,
];
const signalByUser = (src) => src.split("\n").filter((l) => !/^\s*#/.test(l)).filter((l) => SIGNAL_BY_USER.some((r) => r.test(l)));

describe("T172p — no uid-wide signal in scripts/rootless", () => {
  test("the scan finds every form it looks for (its own check)", () => {
    const bad = [
      'pkill -KILL -u "$U_UID" 2>/dev/null || true',
      'kill -9 $(pgrep -u 1001)',
      "killall -u skinora-prova",
      "loginctl terminate-user skinora-prova",
      "as_user kill -9 -1",
      "pgrep -u 1001 | xargs kill",
    ];
    assert.equal(signalByUser(bad.join("\n")).length, bad.length);
    const fine = ['kill -0 "$LOG_TEE_PID" 2>/dev/null', 'systemctl stop "user@$U_UID.service" "$SLICE"', 'pgrep -a -u "$U_UID" -x rootlesskit', "# pkill -u in a comment"];
    assert.deepEqual(signalByUser(fine.join("\n")), []);
  });

  test("no script selects processes by uid or user name and signals them", () => {
    for (const f of readdirSync(HERE).filter((n) => n.endsWith(".sh"))) {
      assert.deepEqual(signalByUser(readFileSync(join(HERE, f), "utf8")), [], f);
    }
    assert.deepEqual(signalByUser(FAKE_DOCKER), []);
  });
});

describe("00-host-prepare.sh — uid/gid of the user (T172p)", () => {
  beforeEach(() => {
    setup();
    writeFileSync(join(fake, "os-release"), 'ID=ubuntu\nVERSION_ID="24.04"\n');
    mkdirSync(join(fake, "apparmor"));
    rmSync(join(fake, "users", "skinora"));
    const rk = spawnSync("bash", ["-c", "command -v rootlesskit"], { encoding: "utf8", env: env() }).stdout.trim();
    writeFileSync(join(fake, "apparmor", "rootlesskit"), `profile rootlesskit ${rk} flags=(unconfined) {\n  userns,\n}\n`);
    writeFileSync(join(fake, "apparmor-loaded"), "rootlesskit (unconfined)\n");
  });
  afterEach(() => rmSync(work, { recursive: true, force: true }));
  const extra = (more = {}) => ({
    ROOTLESS_OS_RELEASE: posix(join(fake, "os-release")),
    ROOTLESS_APPARMOR_DIR: posix(join(fake, "apparmor")),
    ROOTLESS_APPARMOR_PROFILES: posix(join(fake, "apparmor-loaded")),
    ...more,
  });
  const prepare = (args = [], more = {}) => run("00-host-prepare.sh", ["--user", "skinora", "--run-id", "r1", ...args], extra(more));
  const apply = (more = {}) => run("00-host-prepare.sh", ["--user", "skinora", "--run-id", "r2", "--apply"], extra({ ROOTLESS_TEST_EUID: "0", ...more }));
  const noChange = () => assert.doesNotMatch(calls(), /^(useradd|groupadd|usermod|loginctl|apt-get|setuptool|systemctl|pkill|killall)/m);
  const cuser = (c, v) => writeFileSync(join(fake, "root", `cuser_${c}`), `${v}\n`);

  test("a process with the candidate uid (or gid) → the next free value; the preview writes the value and the measured set", () => {
    let r = prepare();
    assert.equal(r.code, 0, r.out);
    assert.match(r.out, /uid\/gid for the new user skinora: 42000 \(rule: the smallest id >= 42000/);
    assert.match(r.out, /PREVIEW \(not run\): create user skinora with uid\/gid 42000/);
    // the live frontend's case, at the candidate: a root Docker container's process with uid 42000, another with gid 42001
    writeFileSync(join(fake, "ps_ids.txt"), proc(3675709, 42000, 42000, LIVE_FRONTEND) + proc(812, 0, 42001, "0::/system.slice/cron.service"));
    r = prepare();
    assert.equal(r.code, 0, r.out);
    assert.match(r.out, /ids in use \(\d+\): [0-9 ]*\b42000 42001\b/);
    assert.match(r.out, /by source: processes 16, root Docker Config\.User 2, passwd 1, group 1/);
    assert.match(r.out, /subordinate range 100000\+65536 \(ubuntu, /);
    assert.match(r.out, /uid\/gid for the new user skinora: 42002 /);
    assert.match(r.out, /PREVIEW \(not run\): create user skinora with uid\/gid 42002/);
    assert.match(readFileSync(join(state, "r1", "ids-in-use-skinora.txt"), "utf8"), /^42000 process 3675709 \(0::\/system\.slice\/docker-f1e2\.scope\)$/m);
    noChange();
  });

  test("a root Docker container's Config.User alone holds the candidate (stopped, no process) → not chosen; a name comes from a running container of the same image", () => {
    writeFileSync(join(fake, "root", "all.txt"), "c1\nc2\nc3\n");
    cuser("c1", "sha256:old|false|0|42000"); // stopped, numeric
    cuser("c2", "sha256:front|true|4242|nextjs"); // running, a name
    writeFileSync(join(fake, "ps_pid_4242"), "  42001  42002\n");
    cuser("c3", "sha256:front|false|0|nextjs"); // stopped, same image and user → resolved from c2's process
    const r = prepare();
    assert.equal(r.code, 0, r.out);
    assert.match(r.out, /container c1 Config\.User '42000'/);
    assert.match(r.out, /42001 container c3 Config\.User 'nextjs' \(uid of pid 4242\)/);
    assert.match(r.out, /42002 container c2 Config\.User 'nextjs' \(gid of pid 4242\)/);
    assert.match(r.out, /uid\/gid for the new user skinora: 42003 /);
    assert.doesNotMatch(r.out, /WARN: ids in use not measured/);
    noChange();
  });

  test("bozma: a name in Config.User that cannot be resolved → preview warns, --apply stops before any change", () => {
    cuser("c2", "sha256:other|false|0|app:app"); // stopped; no running container of that image
    let r = prepare();
    assert.equal(r.code, 0, r.out);
    assert.match(r.out, /WARN: ids in use not measured: root Docker container c2: Config\.User 'app:app' holds a name and no running container of its image \(sha256:other\) has that Config\.User — not resolved — the value below is not final/);
    r = apply();
    assert.notEqual(r.code, 0);
    assert.match(r.out, /STOP: ids in use not measured: .*Config\.User 'app:app'.* --apply stops \(fail-closed/);
    assert.doesNotMatch(r.out, /DO: /);
    noChange();
  });

  for (const [what, file, msg] of [
    ["root Docker unreadable", ["root", "ps_fail"], /root Docker containers \(docker ps -a exit 1\)/],
    ["a container's inspect fails", ["root", "cuser_fail"], /root Docker container c1 \(inspect exit 1\)/],
    ["ps fails", ["hostps_fail"], /processes \(ps exit 1\)/],
    ["getent fails", ["getent_fail"], /getent passwd \(exit 1\)/],
  ]) {
    test(`bozma: measurement fails (${what}) → preview warns, --apply stops`, () => {
      writeFileSync(join(fake, ...file), "");
      let r = prepare();
      assert.equal(r.code, 0, r.out);
      assert.match(r.out, /WARN: ids in use not measured: /);
      assert.match(r.out, msg);
      r = apply();
      assert.notEqual(r.code, 0);
      assert.match(r.out, /STOP: ids in use not measured: /);
      assert.match(r.out, msg);
      assert.doesNotMatch(r.out, /DO: /);
      noChange();
    });
  }

  test("an existing user whose uid is used outside its own slice stops before any change; its own slice does not count", () => {
    writeFileSync(join(fake, "users", "skinora"), `skinora:x:1001:1001::${posix(join(work, "home", "skinora"))}:/usr/sbin/nologin\n`);
    writeFileSync(join(fake, "ps_ids.txt"), proc(100, 1001, 1001, inSlice(1001)) + proc(101, 165537, 165537, inSlice(1001)));
    let r = prepare();
    assert.equal(r.code, 0, r.out);
    assert.match(r.out, /OK uid 1001 \/ gid 1001 of skinora are used by nothing else/);
    // the live frontend: root Docker, host uid 1001
    appendFileSync(join(fake, "ps_ids.txt"), proc(3675709, 1001, 1001, LIVE_FRONTEND));
    for (const rr of [prepare(), apply()]) {
      assert.notEqual(rr.code, 0);
      assert.match(rr.out, /STOP: uid collision: user skinora exists with uid 1001 \/ gid 1001, and that id is also used by:\n\s+1001 process 3675709 \(0::\/system\.slice\/docker-f1e2\.scope\)/);
      assert.match(rr.out, /Nothing was changed\. Way out .*stop ITS units \(systemctl stop user@1001\.service user-1001\.slice — never a uid-wide kill\)/);
      assert.doesNotMatch(rr.out, /DO: /);
    }
    // only a stopped root Docker container's Config.User holds it: stops too
    writeFileSync(join(fake, "ps_ids.txt"), proc(100, 1001, 1001, inSlice(1001)));
    cuser("c1", "sha256:front|false|0|1001:1001");
    r = prepare();
    assert.notEqual(r.code, 0);
    assert.match(r.out, /STOP: uid collision: .*\n\s+1001 container c1 Config\.User '1001:1001'/);
    noChange();
  });

  test("--apply measures again, then creates the user with the explicit uid and gid (never useradd's next free uid)", () => {
    writeFileSync(join(fake, "ps_ids.txt"), proc(3675709, 42000, 42000, LIVE_FRONTEND));
    for (const f of ["subuid", "subgid"]) writeFileSync(join(fake, f), "ubuntu:100000:65536\n");
    const r = apply();
    // The fakes cut the run at the next step (usermod --add-subuids is only recorded): a known stop.
    assert.match(r.out, /STOP: skinora has no range in /, r.out);
    assert.equal((r.out.match(/measured set: /g) || []).length, 2, "measured before the preview of the steps and again right before useradd");
    const c = calls();
    assert.match(c, /^groupadd --gid 42001 skinora$/m);
    assert.match(c, /^useradd --create-home --shell \/usr\/sbin\/nologin --uid 42001 --gid 42001 skinora$/m);
    assert.doesNotMatch(c, /^useradd (?!.*--uid 42001 --gid 42001)/m);
  });

  test("stop time: --apply writes the drop-in of the user's own unit before linger, a second run finds it, a value that does not take effect stops", () => {
    writeFileSync(join(fake, "users", "skinora"), `skinora:x:1001:1001::${posix(join(work, "home", "skinora"))}:/usr/sbin/nologin\n`);
    // cut the run at the next step (no user manager in a test)
    writeFileSync(join(bin, "loginctl"), '#!/usr/bin/env bash\nprintf \'loginctl %s\\n\' "$*" >> "$FAKE_DIR/calls.log"\nexit 1\n');
    chmodSync(join(bin, "loginctl"), 0o755);
    const file = join(work, "systemd", "user@1001.service.d", "zz-skinora-stop.conf");
    let r = prepare();
    assert.equal(r.code, 0, r.out);
    assert.match(r.out, /PREVIEW \(not run\): TimeoutStopSec=90 on user@<uid>\.service/);
    assert.ok(!existsSync(file));
    r = apply();
    assert.match(r.out, /OK user@1001\.service TimeoutStopUSec=1min 30s/, r.out);
    assert.equal(readFileSync(file, "utf8"), "[Service]\nTimeoutStopSec=90\n");
    const c = calls();
    assert.ok(c.indexOf("systemctl daemon-reload") >= 0 && c.indexOf("systemctl daemon-reload") < c.indexOf("loginctl enable-linger"), c);
    assert.doesNotMatch(c, /^systemctl (restart|stop)/m);
    r = prepare();
    assert.equal(r.code, 0, r.out);
    assert.match(r.out, /stop time of user@1001\.service already set/);
    // bozma: another drop-in wins
    rmSync(file);
    writeFileSync(join(fake, "stop_time"), "5s\n");
    r = apply();
    assert.notEqual(r.code, 0);
    assert.match(r.out, /STOP: user@1001\.service has TimeoutStopUSec '5s', not '1min 30s'/);
  });

  test("the user manager's stop time stays above every stop_grace_period in docker-compose.yml", () => {
    const script00 = readFileSync(new URL("./00-host-prepare.sh", import.meta.url), "utf8");
    const manager = Number(script00.match(/^TimeoutStopSec=(\d+)'$/m)[1]);
    const compose = readFileSync(new URL("../../docker-compose.yml", import.meta.url), "utf8");
    const graces = [...compose.matchAll(/^\s+stop_grace_period: (\S+)/gm)].map((m) => m[1]);
    assert.ok(graces.length > 0);
    for (const g of graces) {
      assert.match(g, /^\d+s$/, "write it in seconds");
      assert.ok(Number.parseInt(g, 10) + 20 <= manager, `${g} against ${manager} s`);
    }
  });

  // validation round 1, S4-1 (a): the choice skips every subordinate range, of both files
  test("bozma: a subordinate uid range and a subordinate gid range cover the candidates → the first id after both", () => {
    appendFileSync(join(fake, "subuid"), "other:42000:10\n");
    appendFileSync(join(fake, "subgid"), "other:42010:5\n");
    const r = prepare();
    assert.equal(r.code, 0, r.out);
    assert.match(r.out, /subordinate range 42000\+10 \(other, /);
    assert.match(r.out, /subordinate range 42010\+5 \(other, /);
    assert.match(r.out, /uid\/gid for the new user skinora: 42015 /);
    assert.match(r.out, /PREVIEW \(not run\): create user skinora with uid\/gid 42015/);
    noChange();
  });

  // validation round 1, S4-1 (b): a group left over without its user stops in both modes
  test("bozma: a group with the user's name but no user (left over) → stops before any change (preview and --apply)", () => {
    writeFileSync(join(fake, "group.extra"), "skinora:x:5000:\n");
    for (const r of [prepare(), apply()]) {
      assert.notEqual(r.code, 0, r.out);
      assert.match(r.out, /STOP: group skinora exists without the user skinora \(left over\?\) — check and remove it \(groupdel skinora\), then run again/);
      assert.doesNotMatch(r.out, /DO: |uid\/gid for the new user/);
    }
    noChange();
  });
});

describe("70-prova.sh teardown — by the rehearsal's units, after a uid pre-check (T172p)", () => {
  let home, residue, control;
  beforeEach(() => {
    setup();
    // a rehearsal run (setup ran in this run-id); skinora-prova = uid/gid 59002, ranges 231072+65536
    mkdirSync(join(state, "r1"), { recursive: true });
    writeFileSync(join(state, "r1", "prova-setup.txt"), "commit=x\n");
    home = join(work, "prova-home-gone");
    residue = join(work, "residue");
    control = join(work, "system.control");
    mkdirSync(residue);
    mkdirSync(join(control, "user-59002.slice.d"), { recursive: true });
    mkdirSync(join(work, "systemd", "user@59002.service.d"), { recursive: true });
  });
  afterEach(() => rmSync(work, { recursive: true, force: true }));
  const teardown = (args = []) => run("70-prova.sh", ["teardown", "--run-id", "r1", ...args], {
    ROOTLESS_PROVA_HOME: posix(home), ROOTLESS_RESIDUE_DIRS: posix(residue), ROOTLESS_SYSTEMD_CONTROL_DIR: posix(control),
    ...(args.includes("--apply") ? { ROOTLESS_TEST_EUID: "0" } : {}),
  });
  const nothingStopped = () => assert.doesNotMatch(calls(), /^(userdel|loginctl|systemctl (stop|daemon-reload)|pkill|killall|setuptool|docker compose)/m);

  test("bozma: a process with the rehearsal's uid outside its slice → stops before anything (preview and --apply)", () => {
    writeFileSync(join(fake, "ps_ids.txt"), proc(100, 59002, 59002, inSlice(59002)) + proc(3675709, 59002, 59002, LIVE_FRONTEND));
    for (const r of [teardown(), teardown(["--apply"])]) {
      assert.notEqual(r.code, 0);
      assert.match(r.out, /STOP: uid collision: 1 process\(es\) run with the rehearsal's uid 59002 \/ gid 59002 or its subordinate ranges \(231072\+65536, 231072\+65536\) but are NOT in user-59002\.slice/);
      assert.match(r.out, /pid 3675709 uids 59002\/59002\/59002\/59002 gids 59002\/59002\/59002\/59002 cgroup 0::\/system\.slice\/docker-f1e2\.scope/);
      assert.match(r.out, /Nothing was changed/);
      assert.doesNotMatch(r.out, /DO: |PREVIEW \(not run\): remove the rehearsal/);
    }
    nothingStopped();
    assert.ok(existsSync(join(fake, "users", "skinora-prova")));
    // an id of the subordinate range (a container uid of the rehearsal's mapping), outside the slice: stops too
    writeFileSync(join(fake, "ps_ids.txt"), proc(9, 231077, 0, "0::/system.slice/other.service"));
    const r = teardown(["--apply"]);
    assert.notEqual(r.code, 0);
    assert.match(r.out, /STOP: uid collision: .*\n\s+pid 9 uids 231077/);
    nothingStopped();
  });

  test("teardown stops the rehearsal by user@<uid>.service and user-<uid>.slice; a live process of another uid stays; the residue check passes", () => {
    writeFileSync(join(fake, "ps_ids.txt"),
      proc(100, 59002, 59002, inSlice(59002)) + proc(101, 231073, 231073, inSlice(59002)) + proc(3675709, 1001, 1001, LIVE_FRONTEND));
    const r = teardown(["--apply"]);
    assert.equal(r.code, 0, r.out);
    assert.match(r.out, /OK pre-check: no process with uid 59002 \/ gid 59002 or an id of 231072\+65536 \/ 231072\+65536 outside user-59002\.slice/);
    assert.match(r.out, /units stopped: user@59002\.service, user-59002\.slice/);
    assert.match(r.out, /OK rehearsal removed: user, ids, home, processes, archives/);
    const c = calls();
    assert.match(c, /^systemctl stop user@59002\.service user-59002\.slice$/m);
    assert.match(c, /^userdel -r skinora-prova$/m);
    assert.ok(c.indexOf("systemctl stop user@59002") < c.indexOf("userdel -r"), "units stopped before userdel");
    assert.doesNotMatch(c, /^(pkill|killall)/m);
    assert.equal(readFileSync(join(fake, "ps_ids.txt"), "utf8"), proc(3675709, 1001, 1001, LIVE_FRONTEND), "only the rehearsal's slice ended");
    assert.ok(!existsSync(join(control, "user-59002.slice.d")));
    assert.ok(!existsSync(join(work, "systemd", "user@59002.service.d")), "the stop-time drop-in goes too");
  });

  test("bozma: the slice still active after systemctl stop → stops, userdel not run", () => {
    writeFileSync(join(fake, "unit_state"), "deactivating\n");
    const r = teardown(["--apply"]);
    assert.notEqual(r.code, 0);
    assert.match(r.out, /STOP: user@59002\.service is 'deactivating' after systemctl stop — userdel not run/);
    assert.doesNotMatch(calls(), /^userdel/m);
  });

  test("bozma: a process of the rehearsal's ids appears after the pre-check → the residue check stops (kept from T172o)", () => {
    writeFileSync(join(fake, "ps_ids.txt"), proc(100, 59002, 59002, inSlice(59002)));
    writeFileSync(join(fake, "ps_after_stop"), proc(4711, 59002, 59002, "0::/system.slice/docker-late.scope"));
    const r = teardown(["--apply"]);
    assert.notEqual(r.code, 0);
    assert.match(r.out, /STOP: 1 process\(es\) still run under the rehearsal's ids \(first 5\):\n\s+pid 4711 /);
    assert.doesNotMatch(calls(), /^(pkill|killall)/m);
  });

  // validation round 1, S4-1 (c): the other tests give both ranges the same start, so the
  // subgid range was never checked on its own
  test("bozma: a process with a gid of the rehearsal's subgid range (not its subuid range) outside its slice → stops before anything", () => {
    writeFileSync(join(fake, "subgid"), "ubuntu:100000:65536\nskinora:165536:65536\nskinora-prova:300000:65536\n");
    writeFileSync(join(fake, "ps_ids.txt"), proc(100, 59002, 59002, inSlice(59002)) + proc(9, 0, 300005, "0::/system.slice/other.service"));
    for (const r of [teardown(), teardown(["--apply"])]) {
      assert.notEqual(r.code, 0, r.out);
      assert.match(r.out, /STOP: uid collision: 1 process\(es\) run with the rehearsal's uid 59002 \/ gid 59002 or its subordinate ranges \(231072\+65536, 300000\+65536\)/);
      assert.match(r.out, /pid 9 uids 0\/0\/0\/0 gids 300005\/300005\/300005\/300005 cgroup 0::\/system\.slice\/other\.service/);
      assert.doesNotMatch(r.out, /DO: |PREVIEW \(not run\): remove the rehearsal/);
    }
    nothingStopped();
    assert.ok(existsSync(join(fake, "users", "skinora-prova")));
  });

  test("bozma: the pre-check cannot read the processes → stops before anything", () => {
    writeFileSync(join(fake, "hostps_fail"), "");
    const r = teardown(["--apply"]);
    assert.notEqual(r.code, 0);
    assert.match(r.out, /STOP: ps failed \(exit 1\) — the processes of the rehearsal's ids are not measured; teardown stops/);
    nothingStopped();
  });
});

describe("T172p (3) — the STOP line is not lost", () => {
  beforeEach(setup);
  afterEach(() => rmSync(work, { recursive: true, force: true }));
  const newestLog = (dir) => {
    const d = join(dir, "logs");
    return readFileSync(join(d, readdirSync(d).sort().pop()), "utf8");
  };

  test("an exit under set -e without die gets a STOP line; a die in a subshell writes it once", () => {
    const dir = posix(join(state, "x"));
    let r = lib(`start_log "${dir}"; log "before"; false; log "never"`);
    assert.equal(r.code, 1);
    let l = newestLog(join(state, "x"));
    assert.match(l, /before\n.*STOP: exit status 1 without a STOP message \(a command failed under set -e; last failed command: false \(line \d+(?: of \S+)?\)\)\n$/);
    assert.match(r.out, /STOP: exit status 1 without a STOP message/);
    assert.doesNotMatch(l, /never/);
    rmSync(join(state, "x"), { recursive: true });
    r = lib(`start_log "${dir}"; v="$(die "inner reason")"; log "never"`);
    assert.equal(r.code, 1);
    l = newestLog(join(state, "x"));
    assert.equal((l.match(/STOP: /g) || []).length, 1, l);
    assert.equal((r.out.match(/STOP: /g) || []).length, 1, r.out);
    assert.match(l, /STOP: inner reason/);
  });

  // validation round 1, S4-3: without errtrace the ERR trap did not hold inside functions and
  // the name was "unknown" — and every changing step runs in a function (act … step_*).
  test("errtrace: a command failing inside a function (act … step_*) is named in the STOP line", () => {
    const dir = posix(join(state, "x"));
    const r = lib(`APPLY=1; start_log "${dir}"; step_x() { log "in step"; false; log "never"; }; act "a step" "none" step_x`);
    assert.equal(r.code, 1, r.out);
    assert.match(newestLog(join(state, "x")),
      /in step\n.*STOP: exit status 1 without a STOP message \(a command failed under set -e; last failed command: false \(line \d+(?: of \S+)?, in step_x\)\)\n$/);
  });

  test("errtrace changes nothing where set -e does not stop (|| true, if, !, a function in ||) nor first_lines", () => {
    const dir = posix(join(state, "x"));
    let r = lib(`start_log "${dir}"; f() { false || true; if false; then :; fi; ! false; x="$(false)" || true; return 0; }; f; ` +
      `g() { false; return 3; }; g || log "g failed, handled"; v="$(first_lines 1 printf 'a\\nb\\n')"; log "v=$v"; log "done"`);
    assert.equal(r.code, 0, r.out);
    let l = newestLog(join(state, "x"));
    assert.match(l, /g failed, handled\n.*v=a\n.*done\n$/);
    assert.doesNotMatch(l, /STOP/);
    // first_lines inside a function: a failing command stops with its own reason, once
    rmSync(join(state, "x"), { recursive: true });
    r = lib(`start_log "${dir}"; f() { local v; v="$(first_lines 1 false)"; log "never"; }; f`);
    assert.equal(r.code, 1, r.out);
    l = newestLog(join(state, "x"));
    assert.match(l, /STOP: 'false' failed \(exit 1\) — not measured, stopping\n$/);
    assert.equal((l.match(/STOP: /g) || []).length, 1, l);
    assert.doesNotMatch(l, /never/);
  });

  // validation round 1, S4-2: a die in a subshell wrote its line straight into the file and the
  // starter's output, ahead of the lines tee had not written yet. One output stream (2>&1) so
  // that the starter's order can be read; tee starts reading 1 s late.
  const slowBin = (teeDelay) => {
    const slow = join(work, `slowbin-${teeDelay}`);
    if (!existsSync(slow)) {
      mkdirSync(slow);
      const realTee = spawnSync("bash", ["-c", "command -v tee"], { encoding: "utf8", env: env() }).stdout.trim();
      writeFileSync(join(slow, "tee"), `#!/usr/bin/env bash\nsleep ${teeDelay}\nexec ${realTee} "$@"\n`);
      chmodSync(join(slow, "tee"), 0o755);
    }
    return slow;
  };
  test("a die in a subshell keeps the order: its STOP line after every earlier line, in the log file and the starter's output (tee 1 s late)", () => {
    const dir = posix(join(state, "x"));
    const e = env();
    e.PATH = `${slowBin(1)}${delimiter}${e.PATH}`;
    const r = spawnSync("bash", ["-c", `exec 2>&1; set -euo pipefail; . "${script("lib.sh")}"; ` +
      `start_log "${dir}"; log "before 1"; log "before 2"; v="$(die "inner reason")"; log "never"`], { encoding: "utf8", env: e });
    assert.equal(r.status, 1, r.stdout);
    const order = /log: [^\n]*\n[^\n]*mode: PREVIEW\n[^\n]*before 1\n[^\n]*before 2\n[^\n]*STOP: inner reason\n$/;
    assert.match(newestLog(join(state, "x")), order);
    assert.match(r.stdout, order);
    assert.equal((r.stdout.match(/STOP: /g) || []).length, 1, r.stdout);
    assert.deepEqual(readdirSync(join(state, "x", "logs")).filter((n) => n.endsWith(".stop-pending")), [], "pending file removed");
  });

  // systemd-run --wait (KillMode=control-group): once the main process ends, what is left of
  // the unit is killed. Emulated: the script runs in its own process group, killed with SIGKILL
  // the moment the main process exits. The log writer (tee) starts reading 1 s late — what the
  // kill races with, made deterministic (measured with the real tee: lost in 1 of 40 runs under
  // CPU load before T172p).
  // killedRun(args, teeDelay): 70-prova.sh in its own process group, SIGKILL to the group when
  // the main process exits; tee starts reading teeDelay seconds late.
  const killedRun = (args, teeDelay) => new Promise((res) => {
    const e = env();
    e.PATH = `${slowBin(teeDelay)}${delimiter}${e.PATH}`;
    const ch = spawn("bash", [script("70-prova.sh"), ...args], { env: e, detached: true });
    let out = "";
    ch.stdout.on("data", (d) => { out += d; });
    ch.stderr.on("data", (d) => { out += d; });
    ch.on("exit", () => { try { process.kill(-ch.pid, "SIGKILL"); } catch { /* group already gone */ } });
    ch.on("close", (code) => res({ code, out }));
  });
  const stop = /STOP: \S+export-root has no export\.done and this run has no prova-setup\.txt/;

  test("STOP line in the log file and in the starter's output although the process group is killed as soon as the main process ends",
    { skip: IS_WIN && "needs POSIX process groups" }, async () => {
      // a stop: export-root of a run that is no rehearsal
      mkdirSync(join(state, "r1", "export-root"), { recursive: true });
      let r = await killedRun(["teardown", "--run-id", "r1"], 1);
      assert.equal(r.code, 1, r.out);
      assert.match(r.out, stop);
      assert.match(newestLog(join(state, "r1")), stop);
      assert.match(newestLog(join(state, "r1")), /mode: PREVIEW\n[^]*STOP: /, "the lines before the STOP line too, in order");
      // a normal end: every line, the last one included
      rmSync(join(state, "r1", "logs"), { recursive: true });
      writeFileSync(join(state, "r1", "prova-setup.txt"), "commit=x\n");
      r = await killedRun(["teardown", "--run-id", "r1"], 1);
      assert.equal(r.code, 0, r.out);
      assert.match(r.out, /\[70-prova\.sh\] done\n/);
      assert.match(newestLog(join(state, "r1")), /PREVIEW \(not run\): remove the rehearsal[^]*\[70-prova\.sh\] done\n$/);
    });

  // die does not wait for tee forever (10 s): a stuck writer still gets no say over the STOP line
  test("a log writer stuck longer than 10 s: the STOP line is still in the log file and the starter's output",
    { skip: IS_WIN && "needs POSIX process groups" }, async () => {
      mkdirSync(join(state, "r1", "export-root"), { recursive: true });
      const r = await killedRun(["teardown", "--run-id", "r1"], 30);
      assert.equal(r.code, 1, r.out);
      assert.match(r.out, /WARN: the log writer \(tee, pid \d+\) still runs after 10 s/);
      assert.match(r.out, stop);
      assert.match(newestLog(join(state, "r1")), stop);
    });

  // S4-2 in a real script: the teardown reads the rehearsal's range in a subshell
  // (`read … < <(subid_range …)`); no range → die there. Tee 1 s late: the line comes after the
  // earlier lines, once; tee stuck: the pending file still brings it into both places.
  const subStop = /STOP: skinora-prova has no range in \S+subuid/;
  test("a die in a subshell of the script, the group killed as soon as the main process ends: the STOP line once, after the earlier lines; also with a stuck log writer",
    { skip: IS_WIN && "needs POSIX process groups" }, async () => {
      writeFileSync(join(fake, "subuid"), "ubuntu:100000:65536\nskinora:165536:65536\n");
      let r = await killedRun(["teardown", "--run-id", "r1"], 1);
      assert.equal(r.code, 1, r.out);
      assert.match(r.out, subStop);
      let l = newestLog(join(state, "r1"));
      assert.match(l, /^[^\n]*log: [^\n]*\n[^\n]*mode: PREVIEW\n[^]*STOP: skinora-prova has no range in \S+subuid\n$/, l);
      assert.equal((l.match(/STOP: /g) || []).length, 1, l);
      assert.match(r.out, /mode: PREVIEW\n[^]*STOP: skinora-prova has no range/, "the starter's output in order too");
      rmSync(join(state, "r1", "logs"), { recursive: true });
      r = await killedRun(["teardown", "--run-id", "r1"], 30);
      assert.equal(r.code, 1, r.out);
      assert.match(r.out, /WARN: the log writer \(tee, pid \d+\) still runs after 10 s/);
      assert.match(r.out, subStop);
      l = newestLog(join(state, "r1"));
      assert.match(l, subStop);
      assert.equal((l.match(/STOP: /g) || []).length, 1, l);
    });
});

describe("40-ownership.sh — stops before changing an owner (Linux modes and uids)", { skip: IS_WIN && "needs Linux file modes" }, () => {
  let deploy;
  beforeEach(() => {
    setup();
    deploy = join(work, "deploy");
    for (const d of ["secrets/trial", "backups/trial/db"]) mkdirSync(join(deploy, d), { recursive: true });
    writeFileSync(join(deploy, "secrets", "trial", "jwt_secret.txt"), "");
    writeFileSync(join(deploy, ".env.trial"), "SKINORA_TRIAL_STACK=1\n");
    writeFileSync(join(deploy, "backups", "trial", "db", "Skinora_FULL_20261215T000000Z.bak"), "");
    chmodSync(join(deploy, "secrets"), 0o700);
    chmodSync(join(deploy, "secrets", "trial"), 0o700);
    chmodSync(join(deploy, "secrets", "trial", "jwt_secret.txt"), 0o444);
    chmodSync(join(deploy, ".env.trial"), 0o600);
    chmodSync(join(deploy, "backups", "trial", "db"), 0o700);
  });
  afterEach(() => rmSync(work, { recursive: true, force: true }));
  const args = () => ["--to", "user", "--user", "skinora-prova", "--deploy-dir", posix(deploy), "--run-id", "r1"];

  test("bozma: a backup file owned by an unexpected uid stops (wrong uid)", () => {
    const r = run("40-ownership.sh", args());
    assert.notEqual(r.code, 0);
    assert.match(r.out, /container 10001:10001 = host 241072:241072/);
    assert.match(r.out, /owned by neither 10001:10001 nor 241072:241072 \(wrong uid\?\)/);
  });

  test("S4-6: the preview lists the entries that are not root:root (recorded; a rollback gives them back)", () => {
    const r = run("40-ownership.sh", args());
    assert.match(r.out, /entries NOT owned by root:root \(backup dir: not 10001:10001\) — recorded, a rollback gives them back: \d+/);
    assert.match(r.out, /^\s+\d+:\d+ \S*\/deploy\/\.env\.trial$/m);
  });

  test("bozma: a secret file that is not 444 stops", () => {
    chmodSync(join(deploy, "secrets", "trial", "jwt_secret.txt"), 0o644);
    const r = run("40-ownership.sh", args());
    assert.notEqual(r.code, 0);
    assert.match(r.out, /jwt_secret\.txt=644\(want 444\)/);
  });
});
