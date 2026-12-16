# T172p — yerel ölçümler (2026-12-16)

Bu dosyadaki bütün ölçümler yerel makinede, Docker kaplarında yapıldı. Sunucuya bağlanılmadı (kriter 6). Sunucu adı, IP ya da kontrol merkezi ayrıntısı yoktur; geçici klasör yolları (`/tmp/tmp.*`) kabın içindedir.

## §1 STOP satırı kaybı — yeniden üretim (Adım 4)

Betik (`stop-line-repro.sh`, Linux'ta koşar): `systemd-run --wait`'in ana süreç bitince birimde kalan süreçleri öldürmesini benzetir. `70-prova.sh teardown` kendi süreç grubunda başlatılır, ana süreç biter bitmez grup SIGKILL'le öldürülür. Ardından STOP satırı kayıt dosyasında ve başlatanın çıktısında aranır. `slow=1`: kayıt yazıcısı (`tee`) okumaya 1 sn geç başlar; zamanlama gecikmesinin belirlenimli hâli. `slow=0`: gerçek `tee`, gerçek yarış.

```bash
#!/usr/bin/env bash
set -u
REPO="$1" SLOW="$2" N="$3"
work="$(mktemp -d)"
mkdir -p "$work/bin" "$work/state/r1/export-root"
REAL_TEE="$(command -v tee)"
if [ "$SLOW" = 1 ]; then
  printf '#!/bin/bash\nsleep 1\nexec %s "$@"\n' "$REAL_TEE" > "$work/bin/tee"
  chmod +x "$work/bin/tee"
fi
lost_file=0 lost_out=0 rc=0
for _ in $(seq 1 "$N"); do
  rm -rf "$work/state/r1/logs"
  set -m
  ROOTLESS_STATE_DIR="$work/state" PATH="$work/bin:$PATH" \
    bash "$REPO/scripts/rootless/70-prova.sh" teardown --run-id r1 > "$work/out.txt" 2>&1 &
  pid=$!
  set +m
  wait "$pid"; rc=$?
  kill -KILL -- "-$pid" 2>/dev/null
  sleep 0.3
  grep -q 'STOP:' "$work"/state/r1/logs/*.log 2>/dev/null || lost_file=$((lost_file + 1))
  grep -q 'STOP:' "$work/out.txt" || lost_out=$((lost_out + 1))
done
echo "runs=$N slow=$SLOW last_exit=$rc lost_in_log_file=$lost_file lost_in_output=$lost_out"
echo "--- last log file:"; cat "$work"/state/r1/logs/*.log 2>/dev/null
echo "--- last output:"; cat "$work/out.txt"
rm -rf "$work"
```

Kap: `node:24-bookworm` (bash 5.2, GNU coreutils `tee`), root olmayan kullanıcı.

**Değişmemiş kod (`origin/main` `98ef6102`):**

```
runs=5 slow=1 last_exit=1 lost_in_log_file=5 lost_in_output=5
--- last log file:
--- last output:
======
runs=50 slow=0 last_exit=1 lost_in_log_file=0 lost_in_output=0
```

Aynı kod, gerçek `tee`, kap `--cpus 1` ve yanında 4 meşgul döngü (yük altında zamanlama):

```
runs=40 slow=0 last_exit=1 lost_in_log_file=1 lost_in_output=1
```

**T172p sonrası:**

```
runs=5 slow=1 last_exit=1 lost_in_log_file=0 lost_in_output=0
--- last log file:
2026-12-16T09:41:46Z [70-prova.sh] log: /tmp/tmp.BrFEPkAVIn/state/r1/logs/70-prova-20261216T094146Z.log
2026-12-16T09:41:46Z [70-prova.sh] mode: PREVIEW
2026-12-16T09:41:46Z [70-prova.sh] STOP: /tmp/tmp.BrFEPkAVIn/state/r1/export-root has no export.done and this run has no prova-setup.txt — not a rehearsal run, teardown does not delete it; wrong --run-id?
--- last output:
2026-12-16T09:41:46Z [70-prova.sh] log: /tmp/tmp.BrFEPkAVIn/state/r1/logs/70-prova-20261216T094146Z.log
2026-12-16T09:41:46Z [70-prova.sh] mode: PREVIEW
2026-12-16T09:41:46Z [70-prova.sh] STOP: /tmp/tmp.BrFEPkAVIn/state/r1/export-root has no export.done and this run has no prova-setup.txt — not a rehearsal run, teardown does not delete it; wrong --run-id?
======
runs=50 slow=0 last_exit=1 lost_in_log_file=0 lost_in_output=0
```

Sonuç: varsayım yerelde doğrulandı. Değişmemiş kodda STOP satırı ana süreçten sonra `tee` tarafından yazılır; grup ana süreç biter bitmez öldürülürse satır kaybolur. Bu bir yarıştır: `tee` geciktiğinde her koşuda, yük altında gerçek `tee` ile 40 koşuda 1 kez. Sunucudaki `systemd-run` altında ölçülmedi.

## §2 `useradd`, `ps` ve kullanıcı araçları — Ubuntu 24.04 kabı

Kap: `ubuntu:24.04` (`VERSION="24.04.5 LTS (Noble Numbat)"`).

**`useradd` uid vermeden** (eski `00-host-prepare.sh` gibi): `ubuntu` 1000 varken prova kullanıcısı 1001 alır; silinip `skinora` açılınca o da 1001 alır.

```
VERSION="24.04.5 LTS (Noble Numbat)"
ubuntu:x:1000:1000:Ubuntu:/home/ubuntu:/bin/bash
uid=1001(skinora-prova) gid=1001(skinora-prova) groups=1001(skinora-prova)
uid=1001(skinora) gid=1001(skinora) groups=1001(skinora)
UID_MIN			 1000
UID_MAX			60000
SUB_UID_MIN		   100000
ubuntu:100000:65536
skinora:165536:65536
```

**`groupadd --gid` + `useradd --uid --gid`:** değer tutulur. `useradd` subuid/subgid aralığını yine kendisi ayırır, `passwd -S` `L` verir, `userdel -r` aynı adlı grubu siler, gid boşalır. Son satırlar, `ps -e -ww -o pid=,ruid=,euid=,suid=,fuid=,rgid=,egid=,sgid=,fgid=,cgroup=` çıktısıdır: kabın kendi cgroup ad alanında kök cgroup `-` yazılır.

```
uid=42000(skinora-prova) gid=42000(skinora-prova) groups=42000(skinora-prova)
skinora-prova L 2026-12-16 0 99999 7 -1
ubuntu:100000:65536
skinora-prova:165536:65536
ubuntu:100000:65536
skinora-prova:165536:65536
group removed
ubuntu:100000:65536
uid=1001(other) gid=1001(other) groups=1001(other)
      1     0     0     0     0     0     0     0     0 -
     44     0     0     0     0     0     0     0     0 -
     45     0     0     0     0     0     0     0     0 -
    0     0
```

`ps --version` → `procps-ng 4.0.4`. `--cgroupns host` ile koşulan kapta `cgroup` sütunu `0::/docker/<kimlik>` biçimindedir (cgroup v2). Betiğin dilim denetimi bu biçimi bekler: `0::/user.slice/user-<uid>.slice/…`.

## §3 Bozma tablosu — betik ve tam çıktı

Betik (`bozma.mjs`, Linux'ta koşar): `scripts/rootless`'ın bir kopyasında tek bir kuralı bozar (değişiklik tam bir kez uygulanmazsa "PATCH NOT APPLIED" yazar), bütün test dosyasını koşar, kırmızı testleri yazar. Kap: `node:24-bookworm`, `--user 1000:1000`.

```js
// T172p bozma table: every new stop / choice rule is broken on a copy of
// scripts/rootless, the suite runs, the red tests are listed. Run on Linux:
//   node bozma.mjs <repo> [<break name>...]
// Without a break name the unmodified copy runs first (must be all green).
import { cpSync, mkdtempSync, readFileSync, writeFileSync, rmSync } from "node:fs";
import { spawnSync } from "node:child_process";
import { tmpdir } from "node:os";
import { join } from "node:path";

const repo = process.argv[2];
const only = process.argv.slice(3);

const BREAKS = [
  ["B1 choice ignores the host processes", "lib.sh",
    '      NF >= 10 && !in_slice(own) { for (i = 2; i <= 9; i++) print $i " process "',
    '      0 { for (i = 2; i <= 9; i++) print $i " process "'],
  ["B2 a numeric Config.User is not counted", "lib.sh",
    `    is_uint "$u" && printf '%s %s\\n' "$u" "$src" >> "$set"`, "    :"],
  ["B3 an unresolved Config.User name is no gap", "lib.sh",
    `        idset_gap "root Docker container \${c:0:12}: Config.User '$user' holds a name`,
    `        : "root Docker container \${c:0:12}: Config.User '$user' holds a name`],
  ["B4 root Docker unreadable is no gap", "lib.sh",
    '    idset_gap "root Docker containers (docker ps -a exit $rc)"', "    :"],
  ["B5 a measurement gap does not stop --apply", "00-host-prepare.sh",
    '    [ "$APPLY" = 1 ] && die "ids in use not measured:', '    [ "$APPLY" = 9 ] && die "ids in use not measured:'],
  ["B6 an existing user's collision does not stop", "00-host-prepare.sh",
    '  if [ -n "$clash" ]; then\n    die "uid collision: user', '  if false; then\n    die "uid collision: user'],
  ["B7 useradd without an explicit uid/gid", "00-host-prepare.sh",
    'useradd --create-home --shell /usr/sbin/nologin --uid "$NEW_ID" --gid "$NEW_ID" "$USER_NAME"',
    'useradd --create-home --shell /usr/sbin/nologin --user-group "$USER_NAME"'],
  ["B8 no second measurement right before useradd", "00-host-prepare.sh",
    "  # measured again right before: a container may have started since\n  measure_ids\n", ""],
  ["B9 teardown without the uid pre-check", "70-prova.sh",
    '    if [ -n "$clash" ]; then\n      die "uid collision: $(wc -l', '    if false; then\n      die "uid collision: $(wc -l'],
  ["B10 teardown back to a uid-wide kill", "70-prova.sh",
    '      systemctl stop "user@$U_UID.service" "$SLICE" || true',
    '      systemctl stop "user@$U_UID.service" || true\n      pkill -KILL -u "$U_UID" 2>/dev/null || true'],
  ["B11 pre-check counts the rehearsal's own slice", "70-prova.sh",
    '      processes_using_ids "$U_UID" "$U_GID" "$S" "$C" "$SG" "$CG" "${1:-}" <<<"$out"',
    '      processes_using_ids "$U_UID" "$U_GID" "$S" "$C" "$SG" "$CG" "" <<<"$out"'],
  ["B12 units still active do not stop userdel", "70-prova.sh",
    "case \"$state\" in inactive|failed) ;; *) die", "case \"$state\" in *) ;; x) die"],
  ["B13 die writes the STOP line only through tee", "lib.sh",
    'die() {\n  LOG_STOPPED=1\n  stop_line "$*"\n  exit 1\n}', 'die() { LOG_STOPPED=1; log "STOP: $*" >&2; exit 1; }'],
  ["B14 no drain of tee on exit (EXIT trap)", "lib.sh", "  trap log_finish EXIT\n", ""],
  ["B15 a silent set -e exit gets no STOP line", "lib.sh",
    '    stop_line "exit status $rc without a STOP message', '    : "exit status $rc without a STOP message'],
];

function suite(dir) {
  const r = spawnSync("node", ["--test", "--test-reporter=tap", join(dir, "scripts/rootless/rootless.test.mjs")], { encoding: "utf8", maxBuffer: 64 << 20 });
  const failed = [...r.stdout.matchAll(/^\s*not ok \d+ - (.*)$/gm)].map((m) => m[1]);
  const pass = (r.stdout.match(/^# pass (\d+)/m) || [])[1];
  const fail = (r.stdout.match(/^# fail (\d+)/m) || [])[1];
  return { pass, fail, failed };
}

function copy() {
  const dir = mkdtempSync(join(tmpdir(), "t172p-bozma-"));
  cpSync(join(repo, "scripts/rootless"), join(dir, "scripts/rootless"), { recursive: true });
  cpSync(join(repo, "docker-compose.yml"), join(dir, "docker-compose.yml"));
  return dir;
}

if (only.length === 0) {
  const dir = copy();
  const s = suite(dir);
  console.log(`BASE (unmodified): pass ${s.pass} fail ${s.fail}`);
  rmSync(dir, { recursive: true, force: true });
}
for (const [name, file, from, to] of BREAKS) {
  if (only.length && !only.some((o) => name.startsWith(o))) continue;
  const dir = copy();
  const p = join(dir, "scripts/rootless", file);
  const src = readFileSync(p, "utf8").replace(/\r/g, "");
  const n = src.split(from).length - 1;
  if (n !== 1) { console.log(`${name}: PATCH NOT APPLIED (found ${n}x)`); continue; }
  writeFileSync(p, src.replace(from, to));
  const s = suite(dir);
  // the leaf tests that failed (suites that only fail because a child failed are left out)
  const leaves = s.failed;
  console.log(`${name}: pass ${s.pass} fail ${s.fail}`);
  for (const t of leaves) console.log(`    red: ${t}`);
  rmSync(dir, { recursive: true, force: true });
}
```

Çıktı (tam koşu). Not: bu koşudan sonra bir testin adı değişti. Eski ad virgülsüz 12 küçük harfli kelimeyle başlıyordu ve deponun sır kalıbı denetimi (BIP-39 benzeri kelime dizisi) commit'i durdurdu. Yeni ad `--apply measures again, then creates …`; test gövdesi değişmedi. Aşağıdaki çıktıda o test yeni adıyla yazılıdır. Bu adı kırmızıya çeviren üç bozma (B1, B7, B8) yeni adla yeniden koşuldu; çıktısı en altta.

```
BASE (unmodified): pass 101 fail 0
B1 choice ignores the host processes: pass 98 fail 3
    red: a process with the candidate uid (or gid) → the next free value; the preview writes the value and the measured set
    red: an existing user whose uid is used outside its own slice stops before any change; its own slice does not count
    red: --apply measures again, then creates the user with the explicit uid and gid (never useradd's next free uid)
    red: 00-host-prepare.sh — uid/gid of the user (T172p)
B2 a numeric Config.User is not counted: pass 99 fail 2
    red: a process with the candidate uid (or gid) → the next free value; the preview writes the value and the measured set
    red: a root Docker container's Config.User alone holds the candidate (stopped, no process) → not chosen; a name comes from a running container of the same image
    red: 00-host-prepare.sh — uid/gid of the user (T172p)
B3 an unresolved Config.User name is no gap: pass 100 fail 1
    red: bozma: a name in Config.User that cannot be resolved → preview warns, --apply stops before any change
    red: 00-host-prepare.sh — uid/gid of the user (T172p)
B4 root Docker unreadable is no gap: pass 100 fail 1
    red: bozma: measurement fails (root Docker unreadable) → preview warns, --apply stops
    red: 00-host-prepare.sh — uid/gid of the user (T172p)
B5 a measurement gap does not stop --apply: pass 96 fail 5
    red: bozma: a name in Config.User that cannot be resolved → preview warns, --apply stops before any change
    red: bozma: measurement fails (root Docker unreadable) → preview warns, --apply stops
    red: bozma: measurement fails (a container's inspect fails) → preview warns, --apply stops
    red: bozma: measurement fails (ps fails) → preview warns, --apply stops
    red: bozma: measurement fails (getent fails) → preview warns, --apply stops
    red: 00-host-prepare.sh — uid/gid of the user (T172p)
B6 an existing user's collision does not stop: pass 100 fail 1
    red: an existing user whose uid is used outside its own slice stops before any change; its own slice does not count
    red: 00-host-prepare.sh — uid/gid of the user (T172p)
B7 useradd without an explicit uid/gid: pass 100 fail 1
    red: --apply measures again, then creates the user with the explicit uid and gid (never useradd's next free uid)
    red: 00-host-prepare.sh — uid/gid of the user (T172p)
B8 no second measurement right before useradd: pass 100 fail 1
    red: --apply measures again, then creates the user with the explicit uid and gid (never useradd's next free uid)
    red: 00-host-prepare.sh — uid/gid of the user (T172p)
B9 teardown without the uid pre-check: pass 100 fail 1
    red: bozma: a process with the rehearsal's uid outside its slice → stops before anything (preview and --apply)
    red: 70-prova.sh teardown — by the rehearsal's units, after a uid pre-check (T172p)
B10 teardown back to a uid-wide kill: pass 98 fail 3
    red: no script selects processes by uid or user name and signals them
    red: T172p — no uid-wide signal in scripts/rootless
    red: teardown stops the rehearsal by user@<uid>.service and user-<uid>.slice; a live process of another uid stays; the residue check passes
    red: bozma: a process of the rehearsal's ids appears after the pre-check → the residue check stops (kept from T172o)
    red: 70-prova.sh teardown — by the rehearsal's units, after a uid pre-check (T172p)
B11 pre-check counts the rehearsal's own slice: pass 98 fail 3
    red: bozma: a process with the rehearsal's uid outside its slice → stops before anything (preview and --apply)
    red: teardown stops the rehearsal by user@<uid>.service and user-<uid>.slice; a live process of another uid stays; the residue check passes
    red: bozma: a process of the rehearsal's ids appears after the pre-check → the residue check stops (kept from T172o)
    red: 70-prova.sh teardown — by the rehearsal's units, after a uid pre-check (T172p)
B12 units still active do not stop userdel: pass 100 fail 1
    red: bozma: the slice still active after systemctl stop → stops, userdel not run
    red: 70-prova.sh teardown — by the rehearsal's units, after a uid pre-check (T172p)
B13 die writes the STOP line only through tee: pass 100 fail 1
    red: a log writer stuck longer than 10 s: the STOP line is still in the log file and the starter's output
    red: T172p (3) — the STOP line is not lost
B14 no drain of tee on exit (EXIT trap): pass 99 fail 2
    red: an exit under set -e without die gets a STOP line; a die in a subshell writes it once
    red: STOP line in the log file and in the starter's output although the process group is killed as soon as the main process ends
    red: T172p (3) — the STOP line is not lost
B15 a silent set -e exit gets no STOP line: pass 100 fail 1
    red: an exit under set -e without die gets a STOP line; a die in a subshell writes it once
    red: T172p (3) — the STOP line is not lost
```

Yeniden koşu (yeni test adıyla; `node bozma.mjs <repo> "B1 " "B7 " "B8 "`):

```
B1 choice ignores the host processes: pass 98 fail 3
    red: a process with the candidate uid (or gid) → the next free value; the preview writes the value and the measured set
    red: an existing user whose uid is used outside its own slice stops before any change; its own slice does not count
    red: --apply measures again, then creates the user with the explicit uid and gid (never useradd's next free uid)
    red: 00-host-prepare.sh — uid/gid of the user (T172p)
B7 useradd without an explicit uid/gid: pass 100 fail 1
    red: --apply measures again, then creates the user with the explicit uid and gid (never useradd's next free uid)
    red: 00-host-prepare.sh — uid/gid of the user (T172p)
B8 no second measurement right before useradd: pass 100 fail 1
    red: --apply measures again, then creates the user with the explicit uid and gid (never useradd's next free uid)
    red: 00-host-prepare.sh — uid/gid of the user (T172p)
```

## §4 Doğrulama tur 1 sonrası — S4-1/S4-2/S4-3 bozmaları ve yeniden koşu

Doğrulama tur 1 (✓ PASS, 4 × S4) üç kuralın testi olmadığını (S4-1), alt kabuktaki `die`'ın STOP satırını önceki satırlardan önce yazabildiğini (S4-2) ve ERR trap'inin `set -E` olmadan fonksiyonlara geçmediğini (S4-3) buldu. Yedi test eklendi, `lib.sh` düzeltildi; §3'teki `bozma.mjs`'in `BREAKS` listesine altı bozma eklendi (B16–B21) ve **21 bozmanın hepsi** yeniden koşuldu (`lib.sh` değiştiği için B1–B15 de). Kap: `node:24-bookworm`, `--user 1000:1000`, dal çalışma ağacı salt okur bağlı; bozmalar dört kapta paralel koştu.

Eklenen bozmalar:

```js
  ["B16 the choice ignores the subordinate ranges", "lib.sh",
    "if (v >= rs[i] && v < rs[i] + rc[i]) free = 0", "if (v >= rs[i] && v < rs[i] + rc[i]) free = 1"],
  ["B17 a left-over group without its user does not stop", "00-host-prepare.sh",
    '  ! getent group "$USER_NAME" >/dev/null \\\n', "  true \\\n"],
  ["B18 the teardown pre-check ignores the subgid range", "lib.sh",
    "if ($i == g || ($i >= gs && $i < gs + gc)) hit = 1", "if ($i == g) hit = 1"],
  ["B19 a die in a subshell writes straight (before tee's earlier lines)", "lib.sh",
    "    printf '%s\\n' \"$line\" >> \"$LOG_PENDING\"\n    printf '%s\\n' \"$line\" >&\"$LOG_PIPE_FD\"\n",
    "    printf '%s\\n' \"$line\" >&\"$LOG_ERR_FD\"\n    printf '%s\\n' \"$line\" >> \"$LOG_FILE\"\n"],
  ["B20 a die in a subshell leaves no pending line (only the pipe)", "lib.sh",
    "    printf '%s\\n' \"$line\" >> \"$LOG_PENDING\"\n", ""],
  ["B21 no errtrace (set -E)", "lib.sh", "  set -E\n", ""],
```

Bozulmamış kopya (aynı kap, `node --test scripts/rootless/rootless.test.mjs`): **108/108** geçti, 0 atlandı. "PATCH NOT APPLIED" yok. Çıktı:

```
B1 choice ignores the host processes: pass 105 fail 3
    red: a process with the candidate uid (or gid) → the next free value; the preview writes the value and the measured set
    red: an existing user whose uid is used outside its own slice stops before any change; its own slice does not count
    red: --apply measures again, then creates the user with the explicit uid and gid (never useradd's next free uid)
    red: 00-host-prepare.sh — uid/gid of the user (T172p)
B2 a numeric Config.User is not counted: pass 106 fail 2
    red: a process with the candidate uid (or gid) → the next free value; the preview writes the value and the measured set
    red: a root Docker container's Config.User alone holds the candidate (stopped, no process) → not chosen; a name comes from a running container of the same image
    red: 00-host-prepare.sh — uid/gid of the user (T172p)
B3 an unresolved Config.User name is no gap: pass 107 fail 1
    red: bozma: a name in Config.User that cannot be resolved → preview warns, --apply stops before any change
    red: 00-host-prepare.sh — uid/gid of the user (T172p)
B4 root Docker unreadable is no gap: pass 107 fail 1
    red: bozma: measurement fails (root Docker unreadable) → preview warns, --apply stops
    red: 00-host-prepare.sh — uid/gid of the user (T172p)
B5 a measurement gap does not stop --apply: pass 103 fail 5
    red: bozma: a name in Config.User that cannot be resolved → preview warns, --apply stops before any change
    red: bozma: measurement fails (root Docker unreadable) → preview warns, --apply stops
    red: bozma: measurement fails (a container's inspect fails) → preview warns, --apply stops
    red: bozma: measurement fails (ps fails) → preview warns, --apply stops
    red: bozma: measurement fails (getent fails) → preview warns, --apply stops
    red: 00-host-prepare.sh — uid/gid of the user (T172p)
B6 an existing user's collision does not stop: pass 107 fail 1
    red: an existing user whose uid is used outside its own slice stops before any change; its own slice does not count
    red: 00-host-prepare.sh — uid/gid of the user (T172p)
B7 useradd without an explicit uid/gid: pass 107 fail 1
    red: --apply measures again, then creates the user with the explicit uid and gid (never useradd's next free uid)
    red: 00-host-prepare.sh — uid/gid of the user (T172p)
B8 no second measurement right before useradd: pass 107 fail 1
    red: --apply measures again, then creates the user with the explicit uid and gid (never useradd's next free uid)
    red: 00-host-prepare.sh — uid/gid of the user (T172p)
B9 teardown without the uid pre-check: pass 106 fail 2
    red: bozma: a process with the rehearsal's uid outside its slice → stops before anything (preview and --apply)
    red: bozma: a process with a gid of the rehearsal's subgid range (not its subuid range) outside its slice → stops before anything
    red: 70-prova.sh teardown — by the rehearsal's units, after a uid pre-check (T172p)
B10 teardown back to a uid-wide kill: pass 105 fail 3
    red: no script selects processes by uid or user name and signals them
    red: T172p — no uid-wide signal in scripts/rootless
    red: teardown stops the rehearsal by user@<uid>.service and user-<uid>.slice; a live process of another uid stays; the residue check passes
    red: bozma: a process of the rehearsal's ids appears after the pre-check → the residue check stops (kept from T172o)
    red: 70-prova.sh teardown — by the rehearsal's units, after a uid pre-check (T172p)
B11 pre-check counts the rehearsal's own slice: pass 104 fail 4
    red: bozma: a process with the rehearsal's uid outside its slice → stops before anything (preview and --apply)
    red: teardown stops the rehearsal by user@<uid>.service and user-<uid>.slice; a live process of another uid stays; the residue check passes
    red: bozma: a process of the rehearsal's ids appears after the pre-check → the residue check stops (kept from T172o)
    red: bozma: a process with a gid of the rehearsal's subgid range (not its subuid range) outside its slice → stops before anything
    red: 70-prova.sh teardown — by the rehearsal's units, after a uid pre-check (T172p)
B12 units still active do not stop userdel: pass 107 fail 1
    red: bozma: the slice still active after systemctl stop → stops, userdel not run
    red: 70-prova.sh teardown — by the rehearsal's units, after a uid pre-check (T172p)
B13 die writes the STOP line only through tee: pass 106 fail 2
    red: a log writer stuck longer than 10 s: the STOP line is still in the log file and the starter's output
    red: a die in a subshell of the script, the group killed as soon as the main process ends: the STOP line once, after the earlier lines; also with a stuck log writer
    red: T172p (3) — the STOP line is not lost
B14 no drain of tee on exit (EXIT trap): pass 103 fail 5
    red: an exit under set -e without die gets a STOP line; a die in a subshell writes it once
    red: errtrace: a command failing inside a function (act … step_*) is named in the STOP line
    red: a die in a subshell keeps the order: its STOP line after every earlier line, in the log file and the starter's output (tee 1 s late)
    red: STOP line in the log file and in the starter's output although the process group is killed as soon as the main process ends
    red: a die in a subshell of the script, the group killed as soon as the main process ends: the STOP line once, after the earlier lines; also with a stuck log writer
    red: T172p (3) — the STOP line is not lost
B15 a silent set -e exit gets no STOP line: pass 106 fail 2
    red: an exit under set -e without die gets a STOP line; a die in a subshell writes it once
    red: errtrace: a command failing inside a function (act … step_*) is named in the STOP line
    red: T172p (3) — the STOP line is not lost
B16 the choice ignores the subordinate ranges: pass 107 fail 1
    red: bozma: a subordinate uid range and a subordinate gid range cover the candidates → the first id after both
    red: 00-host-prepare.sh — uid/gid of the user (T172p)
B17 a left-over group without its user does not stop: pass 107 fail 1
    red: bozma: a group with the user's name but no user (left over) → stops before any change (preview and --apply)
    red: 00-host-prepare.sh — uid/gid of the user (T172p)
B18 the teardown pre-check ignores the subgid range: pass 107 fail 1
    red: bozma: a process with a gid of the rehearsal's subgid range (not its subuid range) outside its slice → stops before anything
    red: 70-prova.sh teardown — by the rehearsal's units, after a uid pre-check (T172p)
B19 a die in a subshell writes straight (before tee's earlier lines): pass 106 fail 2
    red: a die in a subshell keeps the order: its STOP line after every earlier line, in the log file and the starter's output (tee 1 s late)
    red: a die in a subshell of the script, the group killed as soon as the main process ends: the STOP line once, after the earlier lines; also with a stuck log writer
    red: T172p (3) — the STOP line is not lost
B20 a die in a subshell leaves no pending line (only the pipe): pass 107 fail 1
    red: a die in a subshell of the script, the group killed as soon as the main process ends: the STOP line once, after the earlier lines; also with a stuck log writer
    red: T172p (3) — the STOP line is not lost
B21 no errtrace (set -E): pass 107 fail 1
    red: errtrace: a command failing inside a function (act … step_*) is named in the STOP line
    red: T172p (3) — the STOP line is not lost
```
