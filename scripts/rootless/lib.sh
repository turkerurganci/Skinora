#!/usr/bin/env bash
# =============================================================================
# T172o — shared functions of the rootless Docker migration scripts
# (DEPLOY_RUNBOOK §K.11). Sourced by every scripts/rootless/NN-*.sh; never run
# on its own.
#
# Rules every script follows (11 T172o criterion 2):
#   * PREVIEW by default. Without --apply nothing on the host changes: only
#     read-only measurements run, every changing step is logged as
#     "PREVIEW (not run)". With --apply each changing step is logged before it
#     runs, together with its rollback.
#   * Every run writes a log file under the run directory (root only, 700).
#   * No secret content is read, printed or copied by these scripts. Secrets
#     are only chown'ed (metadata). The database password is read INSIDE the
#     database container from its own secret file (same pattern as
#     scripts/trial/steam-fake.sh); the Grafana password inside the Grafana
#     container.
#   * The host uid of a container uid is COMPUTED from /etc/subuid (never a
#     constant): rootlesskit maps container uid 0 to the user itself and
#     container uid n (1 <= n <= count) to start + n - 1.
# =============================================================================
# The constants below are used by the scripts that source this file.
# shellcheck disable=SC2034

# ---- configuration (environment overrides exist for the tests) --------------
ROOTLESS_PROJECT="${ROOTLESS_PROJECT:-skinora-trial}"
ROOTLESS_STATE_DIR="${ROOTLESS_STATE_DIR:-/root/skinora-rootless}"
ROOTLESS_SUBUID_FILE="${ROOTLESS_SUBUID_FILE:-/etc/subuid}"
ROOTLESS_SUBGID_FILE="${ROOTLESS_SUBGID_FILE:-/etc/subgid}"
ROOTLESS_ROOT_DOCKER_HOST="${ROOTLESS_ROOT_DOCKER_HOST:-unix:///var/run/docker.sock}"
# where the stop-time drop-in of user@<uid>.service goes (00-host-prepare.sh, removed by 70-prova.sh teardown)
ROOTLESS_SYSTEMD_DIR="${ROOTLESS_SYSTEMD_DIR:-/etc/systemd/system}"
# 70-prova.sh teardown: where the MemoryMax drop-in lives, where leftover files are searched
ROOTLESS_SYSTEMD_CONTROL_DIR="${ROOTLESS_SYSTEMD_CONTROL_DIR:-/run/systemd/system.control}"
ROOTLESS_RESIDUE_DIRS="${ROOTLESS_RESIDUE_DIRS:-/home /tmp /var/tmp}"
# The database image: Ubuntu-based, so it carries GNU tar and GNU find. It is
# already in both image stores (15-images.sh moves it), so no pull is needed.
ROOTLESS_HELPER_IMAGE="${ROOTLESS_HELPER_IMAGE:-mcr.microsoft.com/mssql/server:2022-latest}"
ROOTLESS_DEFAULT_DEPLOY_DIR="/opt/skinora"
ROOTLESS_DEFAULT_PROFILES="ethereum tunnel"

# Container uid of SQL Server (mssql user of the image) — the owner of the
# backup bind mount (DEPLOY_RUNBOOK §N.3). Image fact, not a host uid.
readonly DB_CONTAINER_UID=10001
readonly DB_CONTAINER_GID=10001

# The only users these scripts accept: the real one and the rehearsal one.
readonly ALLOWED_USERS="skinora skinora-prova"
readonly PROVA_USER="skinora-prova"

# Named volumes of the trial (docker-compose.yml top-level `volumes:`).
# scripts/rootless/rootless.test.mjs fails when this list and the compose file
# drift apart.
readonly VOLUME_KEYS=(
  skinora-db-data
  skinora-redis-data
  skinora-loki-data
  skinora-prometheus-data
  skinora-grafana-data
  skinora-grafana-provisioning
  skinora-uptime-kuma-data
  skinora-ethereum-tx-journal
  skinora-tron-deposit-refunds
)

# Money tables compared before / after (criterion 2e). Row count, newest
# creation time (CreatedAt, or ProcessedAt for the two dedup tables that have
# no CreatedAt) and newest UpdatedAt (when the table has the column).
# The last five (validation round 1, S4-5): outbox, consumer/webhook dedup and
# the external idempotency records — a lost row there can replay a money event.
# (TradeOffers is not here: dropped by migration T117_P2P_Pivot.)
readonly MONEY_TABLES=(
  Transactions
  TransactionHistory
  TransactionNetworkOptions
  BlockchainTransactions
  PaymentAddresses
  ColdWalletTransfers
  OutboundRowClosures
  SellerPayoutIssues
  DepositRefundLimitLocks
  UserWalletAddresses
  WalletAddressHistory
  AuditLogs
  SystemSettings
  __EFMigrationsHistory
  OutboxMessages
  ProcessedEvents
  ProcessedNonces
  ExternalIdempotencyRecords
  Disputes
)

APPLY=0
LOG_FILE=""
LOG_TEE_PID="" LOG_MAIN_PID="" LOG_OUT_FD="" LOG_ERR_FD="" LOG_PIPE_FD="" LOG_PENDING="" LOG_STOPPED="" LOG_LAST_CMD=""
SCRIPT_NAME="$(basename "${0:-rootless}")"

# ---- logging -----------------------------------------------------------------
# After start_log every line goes through a pipe to `tee`, a process of its own
# that writes the log file and the starter's output (under systemd-run: the
# unit's journal). When the main process exits, systemd kills what is left of
# the unit (KillMode=control-group) — a tee that had not yet read the last lines
# lost them, the STOP line included (T172p; measured locally with the group
# killed as soon as the main process ended: 1 in 40 runs under CPU load, every
# run with a slow tee). So:
#   * die in the main shell writes its STOP line itself, straight into the log
#     file and the starter's output — never only through tee — after letting
#     tee drain (the order of the lines is kept);
#   * die in a subshell ($(…), < <(…)) cannot wait for tee (the main shell
#     still holds the pipe): it writes the line into the pipe, behind every
#     earlier line (the order is kept), and into a pending file; at exit the
#     main shell, once tee has drained, writes every pending line that is not
#     in the log file itself (validation round 1, S4-2: written straight, the
#     line could come before earlier ones);
#   * on every exit the main shell waits (at most 10 s) until tee has written
#     everything (log_finish, the EXIT trap);
#   * an exit with a non-zero status and no STOP line (a command failed under
#     set -e) gets a STOP line naming the last failed command, its line and
#     the function it ran in (set -E: the ERR trap holds inside functions too —
#     validation round 1, S4-3; without it the name was mostly "unknown").
ts() { date -u +%Y-%m-%dT%H:%M:%SZ; }
log() { printf '%s [%s] %s\n' "$(ts)" "$SCRIPT_NAME" "$*"; }
warn() { log "WARN: $*" >&2; }

# log_drain — main shell only: give back the original stdout/stderr (closes
# this shell's end of the pipe) and wait until tee has written everything.
log_drain() {
  local i=0
  [ -n "$LOG_TEE_PID" ] || return 0
  [ "$BASHPID" = "$LOG_MAIN_PID" ] || return 0
  exec 1>&"$LOG_OUT_FD" 2>&"$LOG_ERR_FD" {LOG_PIPE_FD}>&-
  while kill -0 "$LOG_TEE_PID" 2>/dev/null; do
    i=$((i + 1))
    if [ "$i" -gt 100 ]; then
      printf '%s [%s] WARN: the log writer (tee, pid %s) still runs after 10 s — a process started by this script keeps its output open\n' \
        "$(ts)" "$SCRIPT_NAME" "$LOG_TEE_PID" >&2
      break
    fi
    sleep 0.1
  done
  LOG_TEE_PID=""
}

# stop_line <text> — one STOP line into the log file AND the starter's output.
# Main shell: written by this shell itself once tee has drained. Subshell
# ($(…), < <(…)): the main shell still holds the pipe, so tee cannot drain;
# the line goes into the pipe (behind the earlier lines, whatever this
# subshell's stdout/stderr are redirected to) and into the pending file that
# log_finish writes out if tee did not.
stop_line() {
  local line
  line="$(ts) [$SCRIPT_NAME] STOP: $*"
  if [ -z "$LOG_FILE" ]; then
    printf '%s\n' "$line" >&2
    return 0
  fi
  if [ "$BASHPID" = "$LOG_MAIN_PID" ]; then
    log_drain
    log_pending_out
    printf '%s\n' "$line" >&2
    printf '%s\n' "$line" >> "$LOG_FILE"
  else
    printf '%s\n' "$line" >> "$LOG_PENDING"
    printf '%s\n' "$line" >&"$LOG_PIPE_FD"
  fi
}

# log_pending_out — main shell, after log_drain: every pending STOP line of a
# subshell that tee did not write (stuck, or killed) goes into the log file and
# the starter's output now.
log_pending_out() {
  local line
  [ -n "$LOG_PENDING" ] && [ -f "$LOG_PENDING" ] || return 0
  while IFS= read -r line; do
    grep -qxF -- "$line" "$LOG_FILE" 2>/dev/null && continue
    printf '%s\n' "$line" >&2
    printf '%s\n' "$line" >> "$LOG_FILE"
  done < "$LOG_PENDING"
  rm -f "$LOG_PENDING"
}

die() {
  LOG_STOPPED=1
  stop_line "$*"
  exit 1
}

# log_finish — the EXIT trap of every script that called start_log.
log_finish() {
  local rc=$?
  [ "$BASHPID" = "$LOG_MAIN_PID" ] || return "$rc"
  log_drain
  log_pending_out
  if [ "$rc" != 0 ] && [ -z "$LOG_STOPPED" ] && ! grep -qF "[$SCRIPT_NAME] STOP: " "$LOG_FILE" 2>/dev/null; then
    stop_line "exit status $rc without a STOP message (a command failed under set -e; last failed command: ${LOG_LAST_CMD:-unknown})"
  fi
  return "$rc"
}

# first_lines <n> <command...> — the first n output lines of the command. A
# failing command stops WITH its name and exit code. (A plain `x="$(cmd | head)"`
# under pipefail ends the script without a word when cmd fails or is killed by
# SIGPIPE once head has enough — validation round 1, S4-4.) The output is read
# whole, so nothing is cut off early.
first_lines() {
  local n="$1" out rc=0
  shift
  out="$("$@")" || rc=$?
  [ "$rc" = 0 ] || die "'$1' failed (exit $rc) — not measured, stopping"
  [ -z "$out" ] || sed -n "1,${n}p" <<<"$out"
}

# A list or a query result is read from a command's stdout only; its stderr goes
# to a file of its own. Compose writes warnings there (e.g. a variable missing
# from .env.trial) even when it succeeds — mixed in with `2>&1` such a line became
# a "service" or a result row (validation round 3, S4-1).
# log_stderr <file> <what> — the file's first lines into the log; nothing when empty.
log_stderr() {
  [ -s "$1" ] || return 0
  log "stderr of $2 ($(wc -l < "$1") line(s), kept in $1):"
  sed -n '1,10p' "$1" | sed 's/^/    /'
}

# stderr_tail <file> — "stderr → <file>: <last non-empty line>", for a FAIL/STOP reason.
stderr_tail() {
  local l
  l="$(grep -v '^[[:space:]]*$' "$1" 2>/dev/null || true)"
  l="${l##*$'\n'}"
  printf 'stderr → %s%s' "$1" "${l:+: ${l:0:200}}"
}

# start_log <run_dir> — every later line also goes to <run_dir>/logs/<script>-<time>.log
start_log() {
  local dir="$1/logs"
  mkdir -p "$dir"
  chmod 700 "$1" "$dir" 2>/dev/null || true
  LOG_FILE="$dir/${SCRIPT_NAME%.sh}-$(date -u +%Y%m%dT%H%M%SZ).log"
  : > "$LOG_FILE"
  chmod 600 "$LOG_FILE" 2>/dev/null || true
  # the starter's output, kept for log_drain / stop_line
  exec {LOG_OUT_FD}>&1 {LOG_ERR_FD}>&2
  exec > >(tee -a "$LOG_FILE") 2>&1
  LOG_TEE_PID=$!
  LOG_MAIN_PID=$BASHPID
  # the pipe to tee, for a STOP line of a subshell (stop_line); its pending file
  exec {LOG_PIPE_FD}>&1
  LOG_PENDING="$dir/.$(basename "$LOG_FILE").stop-pending"
  # errtrace: the ERR trap also inside functions, $(…) and subshells — the
  # changing steps all run in functions (act … step_*). It only records the
  # command; where set -e does not stop (`|| true`, `if`, `!`) it does not run.
  set -E
  trap 'LOG_LAST_CMD="$BASH_COMMAND (line $LINENO${BASH_SOURCE[0]:+ of ${BASH_SOURCE[0]##*/}}${FUNCNAME[0]:+, in ${FUNCNAME[0]}})"' ERR
  trap log_finish EXIT
  log "log: $LOG_FILE"
  log "mode: $([ "$APPLY" = 1 ] && echo APPLY || echo PREVIEW)"
}

# act <description> <rollback> <command...> — the only way a script changes the host.
act() {
  local desc="$1" rollback="$2"
  shift 2
  if [ "$APPLY" = 1 ]; then
    log "DO: $desc"
    log "    rollback: $rollback"
    "$@"
  else
    log "PREVIEW (not run): $desc"
    log "    rollback: $rollback"
  fi
}

# ---- argument checks -----------------------------------------------------------
is_uint() { [[ "${1:-}" =~ ^[0-9]+$ ]]; }

# validate_user <name> — only the two dedicated users, never root/ubuntu/anything else.
validate_user() {
  local u="${1:-}" a
  [ -n "$u" ] || die "--user is required (one of: $ALLOWED_USERS)"
  for a in $ALLOWED_USERS; do
    [ "$u" = "$a" ] && return 0
  done
  die "--user '$u' is not allowed (only: $ALLOWED_USERS)"
}

# validate_deploy_dir <user> <dir> — the rehearsal user must never point at the
# live deployment, the real user must use it.
validate_deploy_dir() {
  local u="$1" d="$2"
  [[ "$d" = /* ]] || die "--deploy-dir must be an absolute path: '$d'"
  case "$d" in *..*) die "--deploy-dir must not contain '..': '$d'";; esac
  if [ "$u" = "$PROVA_USER" ] && [ "${d%/}" = "$ROOTLESS_DEFAULT_DEPLOY_DIR" ]; then
    die "the rehearsal user ($PROVA_USER) must not use the live deployment $ROOTLESS_DEFAULT_DEPLOY_DIR (criterion 5: the live stack is not touched)"
  fi
  if [ "$u" != "$PROVA_USER" ] && [ "${d%/}" != "$ROOTLESS_DEFAULT_DEPLOY_DIR" ]; then
    die "--user $u works on $ROOTLESS_DEFAULT_DEPLOY_DIR only (got '$d')"
  fi
}

validate_side() {
  case "${1:-}" in root|user) ;; *) die "side must be 'root' or 'user' (got '${1:-}')";; esac
}

validate_run_id() {
  [[ "${1:-}" =~ ^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$ ]] || die "--run-id must match [A-Za-z0-9][A-Za-z0-9._-]* (got '${1:-}')"
}

# run_dir_of <run_id> — absolute run directory under the state directory.
run_dir_of() { printf '%s/%s' "${ROOTLESS_STATE_DIR%/}" "$1"; }

require_root_for_apply() {
  local euid="${ROOTLESS_TEST_EUID:-$EUID}"
  if [ "$APPLY" = 1 ] && [ "$euid" != 0 ]; then
    die "--apply needs root (sudo)"
  fi
}

# ---- subordinate id ranges and the uid mapping -----------------------------------
# subid_range <name> <uid> <file> — prints "start count" of the user's ONLY range.
# Stops when the user has no range, more than one range, a malformed line or a
# range smaller than 65536 (container uids up to 65534 — nobody — must map).
subid_range() {
  local name="$1" uid="$2" file="$3" owner start count n=0 out=""
  [ -r "$file" ] || die "cannot read $file"
  while IFS=: read -r owner start count || [ -n "${owner:-}" ]; do
    [ -z "${owner:-}" ] && continue
    case "$owner" in \#*) continue ;; esac
    if [ "$owner" = "$name" ] || [ "$owner" = "$uid" ]; then
      if ! is_uint "$start" || ! is_uint "$count"; then die "malformed line for $name in $file: '$owner:$start:$count'"; fi
      n=$((n + 1))
      out="$start $count"
    fi
  done < "$file"
  [ "$n" -ge 1 ] || die "$name has no range in $file"
  [ "$n" -eq 1 ] || die "$name has $n ranges in $file — exactly one is supported (the uid mapping would be ambiguous)"
  start="${out% *}"
  count="${out#* }"
  [ "$count" -ge 65536 ] || die "$name's range in $file has $count ids; at least 65536 are needed"
  printf '%s %s\n' "$start" "$count"
}

# map_container_id <container_id> <user_host_id> <start> <count> — host id of a container id.
map_container_id() {
  local cid="$1" huid="$2" start="$3" count="$4"
  if ! is_uint "$cid" || ! is_uint "$huid" || ! is_uint "$start" || ! is_uint "$count"; then
    die "map_container_id: non-numeric argument ('$cid' '$huid' '$start' '$count')"
  fi
  if [ "$cid" -eq 0 ]; then
    printf '%s\n' "$huid"
    return 0
  fi
  [ "$cid" -le "$count" ] || die "container id $cid is outside the mapped range 1..$count"
  printf '%s\n' $((start + cid - 1))
}

# next_free_subid_start <file...> — first id after every existing range, at least 100000.
next_free_subid_start() {
  local f owner start count max=100000
  for f in "$@"; do
    [ -r "$f" ] || continue
    while IFS=: read -r owner start count || [ -n "${owner:-}" ]; do
      [ -z "${owner:-}" ] && continue
      case "$owner" in \#*) continue ;; esac
      if ! is_uint "$start" || ! is_uint "$count"; then die "malformed line in $f: '$owner:$start:$count'"; fi
      [ $((start + count)) -gt "$max" ] && max=$((start + count))
    done < "$f"
  done
  printf '%s\n' "$max"
}

# subid_check_no_overlap <name> <uid> <file> — stops when the user's range overlaps another entry.
subid_check_no_overlap() {
  local name="$1" uid="$2" file="$3" owner start count s c
  read -r s c < <(subid_range "$name" "$uid" "$file")
  while IFS=: read -r owner start count || [ -n "${owner:-}" ]; do
    [ -z "${owner:-}" ] && continue
    case "$owner" in \#*) continue ;; esac
    if [ "$owner" = "$name" ] || [ "$owner" = "$uid" ]; then continue; fi
    if [ "$start" -lt $((s + c)) ] && [ "$s" -lt $((start + count)) ]; then
      die "$name's range $s+$c in $file overlaps $owner's range $start+$count"
    fi
  done < "$file"
}

# ---- ids in use on the host (T172p) ------------------------------------------------
# A rootless user's uid must be shared with nothing else on the host: a process
# of a root Docker container runs with the container's uid AS the host uid
# (2026-12-16: the frontend's `nextjs` = host uid 1001 = the uid useradd gave
# skinora-prova; the teardown's `pkill -u 1001` killed the live frontend).

# Range of a new user's uid/gid (00-host-prepare.sh header: the rule and why).
readonly NEW_ID_BASE=42000
readonly NEW_ID_MAX=59999

# host_processes — one line per process: "pid ruid euid suid fuid rgid egid sgid fgid cgroup".
# cgroup (procps-ng, cgroup v2): "0::/<path>"; "-" for the root cgroup.
host_processes() {
  ps -e -ww -o pid=,ruid=,euid=,suid=,fuid=,rgid=,egid=,sgid=,fgid=,cgroup=
}

# The awk part shared by the two readers of host_processes' lines: cg() is the
# cgroup column (a path with spaces is joined back), in_slice(u) is true when the
# process is in user-<u>.slice or below it (a user's systemd manager, its
# rootless dockerd and every container of it live there).
# shellcheck disable=SC2016 # awk program
readonly AWK_PROC_LIB='
function cg(   s, i) { s = $10; for (i = 11; i <= NF; i++) s = s " " $i; return s }
function in_slice(u,   p, c) { if (u == "") return 0; p = "0::/user.slice/user-" u ".slice"; c = cg()
  return (c == p || substr(c, 1, length(p) + 1) == p "/") }'

# processes_using_ids <uid> <gid> <subuid start> <count> <subgid start> <count> [<slice uid>]
# Reads host_processes lines on stdin; prints those that run with the uid (real,
# effective, saved or filesystem), the gid, or an id of the two subordinate
# ranges — leaving out the processes in user-<slice uid>.slice.
processes_using_ids() {
  awk -v u="$1" -v g="$2" -v us="$3" -v uc="$4" -v gs="$5" -v gc="$6" -v own="${7:-}" "$AWK_PROC_LIB"'
    NF >= 10 {
      hit = 0
      for (i = 2; i <= 5; i++) if ($i == u || ($i >= us && $i < us + uc)) hit = 1
      for (i = 6; i <= 9; i++) if ($i == g || ($i >= gs && $i < gs + gc)) hit = 1
      if (hit && !in_slice(own)) print "pid " $1 " uids " $2 "/" $3 "/" $4 "/" $5 " gids " $6 "/" $7 "/" $8 "/" $9 " cgroup " cg()
    }'
}

# id_set_measure <set file> <ranges file> <own name> <own uid>
# Every uid and gid in use on the host, one "<id> <source>" line each, into
# <set file>; every subordinate range "<start> <count> <owner> <file>" into
# <ranges file>. Left out: the given user's own passwd entry, its own group
# (same name) and the processes in its own user-<uid>.slice (an existing
# user's uid is in use by itself). Sources:
#   * every process (real/effective/saved/fs uid and gid) — root Docker
#     containers' processes included;
#   * every root Docker container, stopped ones included: Config.User; a name
#     is resolved from the process of a RUNNING container of the same image with
#     the same Config.User (no container is started or created for it);
#   * every passwd and group entry;
#   * every subordinate uid/gid range.
# What could not be measured goes into IDSET_GAPS (callers: preview warns,
# --apply stops).
IDSET_GAPS=""
idset_gap() { IDSET_GAPS="${IDSET_GAPS:+$IDSET_GAPS; }$*"; }
id_set_measure() {
  local set="$1" ranges="$2" own="$3" own_uid="$4" out rc f tbl cs c line
  local img user u g rpid ids src
  IDSET_GAPS=""
  : > "$set"
  : > "$ranges"

  rc=0; out="$(host_processes)" || rc=$?
  if [ "$rc" = 0 ]; then
    awk -v own="$own_uid" "$AWK_PROC_LIB"'
      NF >= 10 && !in_slice(own) { for (i = 2; i <= 9; i++) print $i " process " $1 " (" cg() ")" }' <<<"$out" >> "$set"
  else
    idset_gap "processes (ps exit $rc)"
  fi

  # Root Docker: one "id|image|running|pid|Config.User" line per container.
  tbl="$set.containers"
  : > "$tbl"
  rc=0; cs="$(dk root ps -aq --no-trunc)" || rc=$?
  if [ "$rc" != 0 ]; then
    idset_gap "root Docker containers (docker ps -a exit $rc)"
  else
    for c in $cs; do
      rc=0; line="$(dk root inspect --format '{{.Image}}|{{.State.Running}}|{{.State.Pid}}|{{.Config.User}}' "$c")" || rc=$?
      if [ "$rc" != 0 ]; then idset_gap "root Docker container ${c:0:12} (inspect exit $rc)"; continue; fi
      printf '%s|%s\n' "$c" "${line%%$'\n'*}" >> "$tbl"
    done
  fi
  local rows
  rows="$(cat "$tbl")"
  while IFS="|" read -r c img _ _ user; do
    [ -n "$c" ] || continue
    src="container ${c:0:12} Config.User '$user'"
    # "user", "user:group"; empty user = root; no group = the user's primary group
    u="${user%%:*}"
    g=""
    [[ "$user" != *:* ]] || g="${user#*:}"
    [ -n "$u" ] || u=0
    is_uint "$u" && printf '%s %s\n' "$u" "$src" >> "$set"
    [ -n "$g" ] && is_uint "$g" && printf '%s %s\n' "$g" "$src" >> "$set"
    # a name (or a name's primary group) only from a running container's process
    if ! is_uint "$u" || { [ -n "$g" ] && ! is_uint "$g"; }; then
      rpid="$(awk -F'|' -v i="$img" -v u="$user" '$2 == i && $5 == u && $3 == "true" && $4 + 0 > 0 { print $4; exit }' "$tbl")"
      if [ -z "$rpid" ]; then
        idset_gap "root Docker container ${c:0:12}: Config.User '$user' holds a name and no running container of its image (${img:0:19}) has that Config.User — not resolved"
        continue
      fi
      rc=0; ids="$(ps -o euid=,egid= -p "$rpid")" || rc=$?
      ids="$(awk 'NR == 1 { print $1 " " $2 }' <<<"$ids")"
      if [ "$rc" != 0 ] || ! is_uint "${ids% *}" || ! is_uint "${ids#* }"; then
        idset_gap "root Docker container ${c:0:12}: Config.User '$user' — process $rpid not readable (ps exit $rc)"
        continue
      fi
      is_uint "$u" || printf '%s %s (uid of pid %s)\n' "${ids% *}" "$src" "$rpid" >> "$set"
      { [ -n "$g" ] && is_uint "$g"; } || printf '%s %s (gid of pid %s)\n' "${ids#* }" "$src" "$rpid" >> "$set"
    fi
  done <<<"$rows"

  for f in passwd group; do
    rc=0; out="$(getent "$f")" || rc=$?
    if [ "$rc" != 0 ]; then idset_gap "getent $f (exit $rc)"; continue; fi
    awk -F: -v own="$own" -v f="$f" '$1 != "" && $1 != own { print $3 " " f " " $1 }' <<<"$out" >> "$set"
  done

  for f in "$ROOTLESS_SUBUID_FILE" "$ROOTLESS_SUBGID_FILE"; do
    [ -e "$f" ] || continue
    if [ ! -r "$f" ]; then idset_gap "cannot read $f"; continue; fi
    awk -F: -v f="$f" '$1 !~ /^#/ && $2 ~ /^[0-9]+$/ && $3 ~ /^[0-9]+$/ { print $2 " " $3 " " $1 " " f }' "$f" >> "$ranges"
  done
}

# id_set_summary <set file> <ranges file> — the measured set for the log.
id_set_summary() {
  printf 'ids in use (%s): %s\n' "$(awk '{print $1}' "$1" | sort -un | wc -l)" "$(awk '{print $1}' "$1" | sort -un | tr '\n' ' ')"
  printf '  by source: processes %s, root Docker Config.User %s, passwd %s, group %s\n' \
    "$(awk '$2 == "process"' "$1" | wc -l)" "$(awk '$2 == "container"' "$1" | wc -l)" \
    "$(awk '$2 == "passwd"' "$1" | wc -l)" "$(awk '$2 == "group"' "$1" | wc -l)"
  awk '$2 == "container" { print "  " $0 }' "$1"
  awk '{ printf "  subordinate range %s+%s (%s, %s)\n", $1, $2, $3, $4 }' "$2"
}

# id_users <id> <set file> <ranges file> — what uses the id (empty: free).
id_users() {
  awk -v id="$1" '$1 == id' "$2" | sort -u | sed -n '1,10p'
  awk -v id="$1" 'id >= $1 && id < $1 + $2 { print id " in subordinate range " $1 "+" $2 " of " $3 " (" $4 ")" }' "$3"
}

# id_choose <set file> <ranges file> — the smallest id in NEW_ID_BASE..NEW_ID_MAX
# that is in neither file; empty when there is none.
id_choose() {
  awk -v lo="$NEW_ID_BASE" -v hi="$NEW_ID_MAX" '
    FILENAME == ARGV[1] { used[$1] = 1; next }
    { rs[++n] = $1; rc[n] = $2 }
    END { for (v = lo; v <= hi; v++) { if (v in used) continue
            free = 1; for (i = 1; i <= n; i++) if (v >= rs[i] && v < rs[i] + rc[i]) free = 0
            if (free) { print v; exit } } }' "$1" "$2"
}

# ---- the rootless user -----------------------------------------------------------
# load_user <name> — sets U_NAME U_UID U_GID U_HOME U_RUNTIME U_DOCKER_HOST. Stops when missing.
load_user() {
  local line
  line="$(getent passwd "$1" || true)"
  [ -n "$line" ] || die "user $1 does not exist (run 00-host-prepare.sh --user $1 first)"
  U_NAME="$1"
  U_UID="$(printf '%s' "$line" | cut -d: -f3)"
  U_GID="$(printf '%s' "$line" | cut -d: -f4)"
  U_HOME="$(printf '%s' "$line" | cut -d: -f6)"
  U_RUNTIME="/run/user/$U_UID"
  U_DOCKER_HOST="unix://$U_RUNTIME/docker.sock"
  if ! is_uint "$U_UID" || ! is_uint "$U_GID"; then die "bad passwd entry for $1"; fi
  [ "$U_UID" != 0 ] || die "user $1 has uid 0"
}

# as_user <command...> — run as the rootless user with its runtime directory and
# Docker socket spelled out (sudo/runuser do not set XDG_RUNTIME_DIR).
as_user() {
  (cd "$U_HOME" 2>/dev/null || cd /
   runuser -u "$U_NAME" -- env \
     HOME="$U_HOME" \
     XDG_RUNTIME_DIR="$U_RUNTIME" \
     DBUS_SESSION_BUS_ADDRESS="unix:path=$U_RUNTIME/bus" \
     DOCKER_HOST="$U_DOCKER_HOST" \
     "$@")
}

# dk <side> <docker args...> — Docker CLI against the root daemon or the user's daemon.
dk() {
  local side="$1"
  shift
  if [ "$side" = root ]; then
    DOCKER_HOST="$ROOTLESS_ROOT_DOCKER_HOST" docker "$@"
  else
    as_user docker "$@"
  fi
}

# compose <side> <deploy_dir> <profiles> <compose args...>
compose() {
  local side="$1" dir="$2" profiles="$3" p
  shift 3
  local args=(compose -p "$ROOTLESS_PROJECT" --project-directory "$dir" --env-file "$dir/.env.trial"
              -f "$dir/docker-compose.yml" -f "$dir/docker-compose.trial.yml")
  for p in $profiles; do args+=(--profile "$p"); done
  dk "$side" "${args[@]}" "$@"
}

# is_rootless_daemon <side> — 0 when that daemon reports the rootless security option.
is_rootless_daemon() {
  local sec
  sec="$(dk "$1" info --format '{{json .SecurityOptions}}' 2>/dev/null)" || return 2
  [[ "$sec" == *name=rootless* ]]
}

# image_ref_norm <ref> — one spelling per image reference, so that compose's
# `config --images` and a container's .Config.Image compare: no docker.io/ or
# library/ prefix, ":latest" when neither a tag nor a digest is given.
image_ref_norm() {
  local r="$1"
  r="${r#docker.io/}"
  r="${r#library/}"
  case "${r##*/}" in *:*|*@*) ;; *) r="$r:latest" ;; esac
  printf '%s\n' "$r"
}

# volume_name <key> — full name of a compose volume.
volume_name() { printf '%s_%s' "$ROOTLESS_PROJECT" "$1"; }

# check_volume_set <side> — stops when an expected volume is missing or an
# unexpected project volume exists (a silent extra volume would be left behind).
check_volume_set() {
  local side="$1" have k found extra=""
  have="$(dk "$side" volume ls --format '{{.Name}}')" || die "cannot list volumes on the $side daemon"
  for k in "${VOLUME_KEYS[@]}"; do
    found=0
    grep -qx -- "$(volume_name "$k")" <<<"$have" && found=1
    [ "$found" = 1 ] || die "volume $(volume_name "$k") is missing on the $side daemon"
  done
  while IFS= read -r v; do
    [ -n "$v" ] || continue
    case "$v" in "${ROOTLESS_PROJECT}_"*) ;; *) continue ;; esac
    found=0
    for k in "${VOLUME_KEYS[@]}"; do [ "$v" = "$(volume_name "$k")" ] && found=1; done
    [ "$found" = 1 ] || extra="$extra $v"
  done <<<"$have"
  [ -z "$extra" ] || die "unexpected project volume(s) on the $side daemon:$extra — not in the migration list (scripts/rootless/lib.sh VOLUME_KEYS)"
}

# project_running <side> — prints the ids of running project containers.
project_running() {
  dk "$1" ps -q --filter "label=com.docker.compose.project=$ROOTLESS_PROJECT" --filter status=running
}

# check_helper_image <side> — the helper must exist there and carry GNU tar.
check_helper_image() {
  local side="$1" v
  dk "$side" image inspect "$ROOTLESS_HELPER_IMAGE" >/dev/null 2>&1 \
    || die "helper image $ROOTLESS_HELPER_IMAGE is not on the $side daemon (15-images.sh moves it)"
  # A throwaway container is still a change on the host: preview stops at the inspect.
  [ "$APPLY" = 1 ] || return 0
  # (|| true: a failing run must reach the check below and say why, not end the
  # script silently under pipefail)
  v="$(dk "$side" run --rm --network none --user 0:0 --entrypoint tar "$ROOTLESS_HELPER_IMAGE" --version 2>&1 || true)"
  v="${v%%$'\n'*}"
  [[ "$v" == *"GNU tar"* ]] || die "helper image on the $side daemon: no GNU tar or the container did not run ('$v')"
}

# ---- archives and manifests ----------------------------------------------------------
# archive_manifest <archive> — one line per entry, sorted: type+mode owner size path,
# then one line per regular file: sha256 path. No mtime (a restored directory may
# differ in mtime without any data difference). Computed with the HOST's GNU tar
# so that both sides of every comparison come from the same program.
archive_manifest() {
  local a="$1"
  [ -f "$a" ] || die "archive not found: $a"
  {
    tar --numeric-owner -tvf "$a" \
      | awk '{ mode=$1; own=$2; size=$3; line=$0;
               sub(/^[^ ]+ +[^ ]+ +[^ ]+ +[^ ]+ +[^ ]+ /, "", line);
               print "E " mode " " own " " size " " line }' \
      | LC_ALL=C sort
    # shellcheck disable=SC2016 # expanded by the sh that GNU tar starts for each file
    tar -xf "$a" --to-command='h=$(sha256sum); printf "F %s %s\n" "${h%% *}" "$TAR_FILENAME"' \
      | LC_ALL=C sort
  }
}

# manifest_summary <manifest> — "entries files bytes max_uid max_gid"
manifest_summary() {
  awk '$1=="E"{ e++; split($3, o, "/"); if (o[1]+0 > mu) mu=o[1]+0; if (o[2]+0 > mg) mg=o[2]+0;
                 if (substr($2,1,1)=="-") { f++; b+=$4 } }
       END { printf "%d %d %d %d %d\n", e, f, b, mu, mg }' "$1"
}

# compare_manifests <expected> <actual> <label> — stops on any difference; prints
# at most 40 differing lines (paths, owners, sizes, hashes — never file content).
compare_manifests() {
  local exp="$1" act="$2" label="$3"
  if ! cmp -s "$exp" "$act"; then
    log "MISMATCH in $label (first differing lines, - expected / + actual):"
    diff "$exp" "$act" | grep -E '^[<>]' | head -n 40 | sed -e 's/^</-/' -e 's/^>/+/'
    die "$label: imported content differs from the exported archive"
  fi
  log "OK $label: manifest equal ($(manifest_summary "$exp"))"
}

sha256_of() { sha256sum "$1" | cut -d' ' -f1; }

# GNU tar's two "the file moved under me" warnings (exit 1 when creating) — the
# only tar complaints a --live-copy export accepts (20-export.sh, round 2 S4-1).
readonly LIVE_TAR_WARNING='^tar: .+: (file changed as we read it|File removed before we read it)$'

# live_tar_warnings_only <stderr file> — 0 when it holds at least one line and
# every non-empty line is one of those two warnings.
live_tar_warnings_only() {
  local other
  grep -qE "$LIVE_TAR_WARNING" "$1" || return 1
  other="$(grep -cvE "$LIVE_TAR_WARNING|^$" "$1" || true)"
  [ "$other" = 0 ]
}

# ---- ownership record ------------------------------------------------------------------
# owners_off_default <listing> <db_dir> — entries of a `%U:%G %m %p` listing
# (40-ownership.sh, ownership-before.txt) whose owner is not what the root
# daemon's layout gives by default: 0:0, and under the database backup
# directory the container uid/gid. Prints "uid:gid path", one per line. These
# are the owners a rollback (--to root) must give back one by one.
owners_off_default() {
  awk -v db="$2" -v dbo="$DB_CONTAINER_UID:$DB_CONTAINER_GID" '
    { own = $1; p = $0; sub(/^[^ ]+ [^ ]+ /, "", p)
      want = (p == db || index(p, db "/") == 1) ? dbo : "0:0"
      if (own != want) print own " " p }' "$1"
}

# ownership_compare <record> <listing> — for every path in both `%U:%G %m %p`
# listings: "OWNER <before> -> <now> <path>" when the owner differs, "MODE
# <before> -> <now> <path>" when the mode differs. Paths in only one are skipped.
ownership_compare() {
  awk 'NR == FNR { k = $0; sub(/^[^ ]+ [^ ]+ /, "", k); bo[k] = $1; bm[k] = $2; next }
       { k = $0; sub(/^[^ ]+ [^ ]+ /, "", k)
         if (!(k in bo)) next
         if (bo[k] != $1) print "OWNER " bo[k] " -> " $1 " " k
         if (bm[k] != $2) print "MODE " bm[k] " -> " $2 " " k }' "$1" "$2"
}

# ownership_rollback_check <record> <listing> — the last check of a rollback
# (40-ownership.sh --to root): an owner that is not the recorded one stops; a
# mode that is not the recorded one is only listed. After the move a mode can
# change for a good reason (a checkout with skinora's umask, a deliberate chmod
# of §K.10); the modes that matter — secrets 700/444, .env.trial 600, backup
# dir 700 — are checked on their own and stop there (check_modes; round 2, S4-3).
ownership_rollback_check() {
  local cmp owners modes
  cmp="$(ownership_compare "$1" "$2")" || die "could not compare $2 with $1"
  owners="$(grep '^OWNER ' <<<"$cmp" || true)"
  modes="$(grep '^MODE ' <<<"$cmp" || true)"
  if [ -n "$modes" ]; then
    log "INFO (not a stop) $(wc -l <<<"$modes") path(s) have another mode than in $1 (before -> now, path):"
    sed -n '1,20p' <<<"$modes" | sed 's/^MODE /    /'
  fi
  [ -z "$owners" ] || die "owner differs from $1 (before -> now, path):
$(sed -n '1,20p' <<<"$owners" | sed 's/^OWNER /    /')"
  log "OK every path that existed before the migration has its old owner back${modes:+ (mode differences above: information only)}"
}

# ---- database (read only) ------------------------------------------------------------
# db_query <side> <deploy_dir> <profiles> <database> <query> — the sa password is
# read inside the database container from its own secret file; -b makes a SQL
# error a non-zero exit.
db_query() {
  local side="$1" dir="$2" profiles="$3" db="$4" q="$5"
  # shellcheck disable=SC2016 # expanded inside the container
  compose "$side" "$dir" "$profiles" exec -T skinora-db bash -c \
    'SQLCMDPASSWORD="$(cat /run/secrets/mssql_sa_password)" exec /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -b -I -h -1 -W -s "|" -d "$1" -Q "$2"' \
    db_query "$db" "$q"
}

# money_snapshot_sql [as_of] — read-only; table names come from MONEY_TABLES only.
# A missing table is a SQL error (fail closed). With as_of only rows created up to
# that instant are counted (rehearsal: the restored backup ends at as_of). The
# creation column is CreatedAt, else ProcessedAt (ProcessedEvents, ProcessedNonces);
# a table with neither is counted whole.
money_snapshot_sql() {
  local asof="${1:-}" values="" t
  if [ -n "$asof" ]; then
    [[ "$asof" =~ ^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,7})?Z?$ ]] \
      || die "--as-of must be an ISO-8601 UTC instant (got '$asof')"
    asof="'${asof%Z}'"
  else
    asof="NULL"
  fi
  for t in "${MONEY_TABLES[@]}"; do values="$values${values:+,}(N'$t')"; done
  printf '%s' "SET NOCOUNT ON; DECLARE @asof datetime2 = $asof; DECLARE @sql nvarchar(max) = N''; \
SELECT @sql = @sql + CASE WHEN @sql = N'' THEN N'' ELSE N' UNION ALL ' END \
 + N'SELECT N''' + t.n + N''' AS t, COUNT_BIG(*) AS c, ' \
 + CASE WHEN k.tc IS NULL THEN N'''-''' ELSE N'ISNULL(CONVERT(varchar(33), MAX(' + QUOTENAME(k.tc) + N'), 126), ''-'')' END + N' AS lc, ' \
 + CASE WHEN COL_LENGTH(N'dbo.' + t.n, 'UpdatedAt') IS NULL OR @asof IS NOT NULL THEN N'''-''' ELSE N'ISNULL(CONVERT(varchar(33), MAX(UpdatedAt), 126), ''-'')' END + N' AS lu FROM dbo.' + QUOTENAME(t.n) \
 + CASE WHEN @asof IS NOT NULL AND k.tc IS NOT NULL THEN N' WHERE ' + QUOTENAME(k.tc) + N' <= @asof' ELSE N'' END \
FROM (VALUES $values) AS t(n) \
CROSS APPLY (SELECT CASE WHEN COL_LENGTH(N'dbo.' + t.n, 'CreatedAt') IS NOT NULL THEN N'CreatedAt' \
                         WHEN COL_LENGTH(N'dbo.' + t.n, 'ProcessedAt') IS NOT NULL THEN N'ProcessedAt' END) AS k(tc); \
SET @sql = N'SELECT t, c, lc, lu FROM (' + @sql + N') x ORDER BY t'; \
EXEC sp_executesql @sql, N'@asof datetime2', @asof = @asof;"
}
