#!/usr/bin/env bash
# =============================================================================
# T172o (5) — dry rehearsal on the server, before the real move
# (DEPLOY_RUNBOOK §K.11 "Kuru prova"). The live stack is NOT stopped.
#
#   sudo scripts/rootless/70-prova.sh setup    --run-id <id> [--apply]
#   sudo scripts/rootless/70-prova.sh db       --run-id <id> [--db-memory 2560m] [--apply]
#   sudo scripts/rootless/70-prova.sh teardown --run-id <id> [--apply]
#
# Uses the user skinora-prova (00-host-prepare.sh --memory-max) with its own
# rootless daemon and its own directory /home/skinora-prova/skinora.
#
# setup:    the repository at the deployed commit (git archive — no .git, no
#           secrets), secrets/trial/ with an EMPTY file per secret the compose
#           file names (no live secret is copied: no money key ever reaches the
#           rehearsal) and a freshly generated sa password, .env.trial with only
#           SKINORA_TRIAL_STACK=1, and a copy of the newest full backup plus the
#           log backups after it.
# db:       the imported database volume is emptied (it is a live, inconsistent
#           copy — 20-export.sh --live-copy), ONLY skinora-db starts (with a
#           container memory limit, --db-memory, below the slice MemoryMax), the backup
#           chain is restored into Skinora_restored (db-backup.sh restore, the
#           §N.6 path) and 50-verify.sh measures CHECKDB and the money tables
#           against the live database counted up to the same instant (--as-of).
#           Then (criterion 3, before the real move) from a rehearsal container: an
#           outside name resolves, the host's 127.0.0.1:8090 does not answer.
#           Money services, tunnel, heartbeat and notification channels never
#           start. The database is stopped again at the end.
# teardown: first a pre-check (T172p): a process that runs with the rehearsal's
#           uid/gid or an id of its subordinate ranges but is NOT in its
#           user-<uid>.slice (e.g. a root Docker container whose image user has
#           the same uid) stops the teardown before anything changes ("uid
#           collision"). Then compose down -v, the user's daemon uninstalled,
#           linger off, its processes stopped BY ITS UNITS (user@<uid>.service,
#           user-<uid>.slice — never by uid: a uid-wide kill reached the live
#           frontend on 2026-12-16), `userdel -r`, the MemoryMax drop-in removed,
#           the run's archives (live data) deleted; logs and measurements kept;
#           the residue check (user, ids, home, processes, files) at the end.
# Order and the other steps: §K.11.
# =============================================================================
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=scripts/rootless/lib.sh
. "$HERE/lib.sh"

CMD="${1:-}"
[ $# -gt 0 ] && shift
RUN_ID="" PROFILES="$ROOTLESS_DEFAULT_PROFILES" DB_MEMORY="2560m"
while [ $# -gt 0 ]; do
  case "$1" in
    --run-id) RUN_ID="${2:-}"; shift 2 ;;
    --db-memory) DB_MEMORY="${2:-}"; shift 2 ;;
    --apply) APPLY=1; shift ;;
    -h|--help) sed -n '3,9p' "${BASH_SOURCE[0]}"; exit 2 ;;
    *) die "unknown argument: $1" ;;
  esac
done
case "$CMD" in setup|db|teardown) ;; *) die "first argument must be setup, db or teardown (got '$CMD')" ;; esac
validate_run_id "$RUN_ID"
[[ "$DB_MEMORY" =~ ^[1-9][0-9]*[mg]$ ]] || die "--db-memory must look like 2560m or 3g (got '$DB_MEMORY')"
require_root_for_apply
RUN_DIR="$(run_dir_of "$RUN_ID")"
start_log "$RUN_DIR"
umask 077

LIVE_DIR="$ROOTLESS_DEFAULT_DEPLOY_DIR"
PROVA_HOME="${ROOTLESS_PROVA_HOME:-/home/$PROVA_USER}"
PDIR="$PROVA_HOME/skinora"
validate_deploy_dir "$PROVA_USER" "$PDIR"

# ---------------------------------------------------------------------------------------------------
if [ "$CMD" = setup ]; then
  load_user "$PROVA_USER"
  [ "$U_HOME" = "$PROVA_HOME" ] || die "$PROVA_USER's home is $U_HOME, expected $PROVA_HOME"
  is_rootless_daemon user || die "$PROVA_USER has no running rootless daemon (00-host-prepare.sh first)"
  [ ! -e "$PDIR" ] || die "$PDIR already exists — teardown first or use it as it is"
  LIVE_DB="$LIVE_DIR/backups/trial/db"
  FULL="$(find "$LIVE_DB" -maxdepth 1 -type f -name 'Skinora_FULL_*.bak' -printf '%f\n')" || die "cannot list $LIVE_DB"
  FULL="$(LC_ALL=C sort <<<"$FULL")"
  FULL="${FULL##*$'\n'}"
  [ -n "$FULL" ] || die "no Skinora_FULL_*.bak in $LIVE_DB"
  TS="$(sed -E 's/^Skinora_FULL_([0-9]{8}T[0-9]{6}Z).*/\1/' <<<"$FULL")"
  mapfile -t LOGS < <(find "$LIVE_DB" -maxdepth 1 -type f -name 'Skinora_LOG_*.trn' -printf '%f\n' | LC_ALL=C sort | awk -v t="Skinora_LOG_$TS" '$0 > t')
  COMMIT="$(git -c safe.directory="$LIVE_DIR" -C "$LIVE_DIR" rev-parse HEAD)"
  log "deployed commit: $COMMIT; newest full backup: $FULL; log backups after it: ${#LOGS[@]}"
  log "size of the backup copy: $(cd "$LIVE_DB" && du -ch "$FULL" "${LOGS[@]}" | tail -n 1 | cut -f1)"

  step_setup() {
    local f
    install -d -m 700 "$PDIR"
    git -c safe.directory="$LIVE_DIR" -C "$LIVE_DIR" archive --format=tar "$COMMIT" | tar -x -C "$PDIR"
    # Same modes as §K.10 (repo files readable by the container users).
    chmod -R u+rwX,go+rX "$PDIR"
    chmod 700 "$PDIR"
    install -d -m 700 "$PDIR/secrets" "$PDIR/secrets/trial"
    grep -o 'secrets/trial/[a-z0-9_]*\.txt' "$PDIR/docker-compose.trial.yml" | sort -u | while read -r f; do
      install -m 444 /dev/null "$PDIR/$f"
    done
    # A NEW sa password for the rehearsal's own SQL Server (its master is new;
    # the restored user database does not carry it). Never printed.
    # (not `tr < /dev/urandom | head -c 32`: tr dies of SIGPIPE, and under
    # pipefail + set -e that ended the setup silently — found in round 1)
    local pw
    pw="$(head -c 32 < <(LC_ALL=C tr -dc 'A-Za-z0-9' < /dev/urandom))"
    [ "${#pw}" = 32 ] || die "could not generate the rehearsal sa password"
    ( umask 077; printf '%sAa1' "$pw" > "$PDIR/secrets/trial/mssql_sa_password.txt" )
    pw=""
    chmod 444 "$PDIR/secrets/trial/mssql_sa_password.txt"
    printf 'SKINORA_TRIAL_STACK=1\n' > "$PDIR/.env.trial"
    chmod 600 "$PDIR/.env.trial"
    install -d -m 700 -o "$DB_CONTAINER_UID" -g "$DB_CONTAINER_GID" "$PDIR/backups" "$PDIR/backups/trial" "$PDIR/backups/trial/db"
    chown 0:0 "$PDIR/backups" "$PDIR/backups/trial"
    (cd "$LIVE_DB" && cp -p "$FULL" "${LOGS[@]}" "$PDIR/backups/trial/db/")
    printf 'commit=%s\nfull=%s\nlogs=%s\n' "$COMMIT" "$FULL" "${#LOGS[@]}" > "$RUN_DIR/prova-setup.txt"
  }
  act "rehearsal directory $PDIR: repo at $COMMIT, empty secret files + new sa password, minimal .env.trial, backup chain copy" \
      "70-prova.sh teardown" step_setup
  log "next: 40-ownership.sh --to user --user $PROVA_USER --deploy-dir $PDIR, 15-images.sh --user $PROVA_USER --deploy-dir $PDIR, 20-export.sh --from root --live-copy, 30-import.sh --to user --user $PROVA_USER --deploy-dir $PDIR (§K.11)"
fi

# ---------------------------------------------------------------------------------------------------
if [ "$CMD" = db ]; then
  load_user "$PROVA_USER"
  is_rootless_daemon user || die "$PROVA_USER has no running rootless daemon"
  [ -f "$RUN_DIR/verify-user/import.done" ] || die "no import for this run ($RUN_DIR/verify-user/import.done) — 30-import.sh first"
  P() { compose user "$PDIR" "$PROFILES" "$@"; }

  step_db() {
    local started=$SECONDS out asof
    dk user run --rm --network none --user 0:0 -v "$(volume_name skinora-db-data):/v" --entrypoint find \
      "$ROOTLESS_HELPER_IMAGE" /v -mindepth 1 -delete
    # SQL Server sizes itself from ITS cgroup's limit; the slice's MemoryMax is
    # one level up and invisible to it. A container limit keeps it below the
    # slice (otherwise the rehearsal's database would be OOM-killed, not the
    # live stack — still safe, but the rehearsal would fail).
    local dbc
    dbc="$(first_lines 1 dk user ps -aq --filter "label=com.docker.compose.project=$ROOTLESS_PROJECT" --filter "label=com.docker.compose.service=skinora-db")"
    [ -n "$dbc" ] || die "no skinora-db container for $PROVA_USER (30-import.sh creates it)"
    dk user update --memory "$DB_MEMORY" --memory-swap "$DB_MEMORY" "$dbc" >/dev/null
    log "skinora-db memory limit: $(dk user inspect -f '{{.HostConfig.Memory}}' "$dbc") bytes"
    P up -d --wait --no-build --pull never skinora-db
    # compose must have started THAT container, not a recreated one without the limit
    [ "$(P ps -q skinora-db | head -n 1 | cut -c1-12)" = "$(printf '%s' "$dbc" | cut -c1-12)" ] \
      || { P stop; die "compose recreated skinora-db (the memory limit is gone) — stopped"; }
    log "SQL Server up in $((SECONDS - started)) s"
    out="$(P run --rm --no-deps -T skinora-db-backup restore Skinora_restored 2>&1)" || { printf '%s\n' "$out"; die "restore failed"; }
    printf '%s\n' "$out" | tail -n 5
    asof="$(sed -nE 's/.*OK restored .*\(taken ([0-9TZ:-]+)\).*/\1/p' <<<"$out")"
    asof="${asof##*$'\n'}"
    [ -n "$asof" ] || die "could not read the restore point from db-backup.sh's output"
    printf 'as_of=%s\nrestore_seconds=%s\n' "$asof" "$((SECONDS - started))" > "$RUN_DIR/prova-db.txt"
    log "restored to $asof in $((SECONDS - started)) s"
    "$HERE/50-verify.sh" --side root --stage before --db-only --skip-checkdb --as-of "$asof" --run-id "$RUN_ID"
    "$HERE/50-verify.sh" --side user --user "$PROVA_USER" --deploy-dir "$PDIR" --stage after --db-only \
      --database Skinora_restored --as-of "$asof" --run-id "$RUN_ID" || warn "rehearsal measurement not all PASS — read verify/result-after-user-db.txt"
    P stop
    log "rehearsal database part took $((SECONDS - started)) s"
    # Criterion 3 measured before the real move, on the rehearsal daemon (same
    # network setup): an outside name resolves; the host's 127.0.0.1:8090 (the
    # LIVE stack, slirp4netns 10.0.2.2) does not answer.
    local name loop
    name="$(dk user run --rm --entrypoint getent "$ROOTLESS_HELPER_IMAGE" hosts api.telegram.org 2>&1 | head -n 1 || true)"
    # shellcheck disable=SC2016 # runs inside the container
    loop="$(dk user run --rm --entrypoint bash "$ROOTLESS_HELPER_IMAGE" -c \
      'if timeout 5 bash -c "exec 3<>/dev/tcp/10.0.2.2/8090" 2>/dev/null; then echo OPEN; else echo CLOSED; fi' 2>&1 | tail -n 1 || true)"
    printf 'outside_name=%s\nhost_loopback_8090=%s\n' "${name:-none}" "$loop" > "$RUN_DIR/prova-network.txt"
    log "network: api.telegram.org → '${name:-none}'; host 127.0.0.1:8090 from a container → $loop (want CLOSED)"
    [ -n "$name" ] || warn "outside name did not resolve from a rehearsal container"
    [ "$loop" = CLOSED ] || warn "host loopback answered from a rehearsal container — disable-host-loopback not in effect"
  }
  act "rehearsal database: empty the copied volume, start ONLY skinora-db, restore the backup chain, measure (e), stop" \
      "70-prova.sh teardown" step_db
fi

# ---------------------------------------------------------------------------------------------------
if [ "$CMD" = teardown ]; then
  # Teardown deletes this run's export-root/. Only a REHEARSAL run's: with the
  # real migration's run-id that archive is the pre-migration copy the rollback
  # needs (validation round 1, S4-3). Rehearsal = its export says live_copy=1,
  # or (no finished export yet) 70-prova.sh setup ran in this run-id.
  if [ -e "$RUN_DIR/export-root" ]; then
    if [ -f "$RUN_DIR/export-root/export.done" ]; then
      grep -qx 'live_copy=1' "$RUN_DIR/export-root/export.done" \
        || die "$RUN_DIR/export-root is not a rehearsal export (export.done has no live_copy=1) — teardown deletes only a rehearsal run's archives; wrong --run-id?"
    else
      [ -f "$RUN_DIR/prova-setup.txt" ] \
        || die "$RUN_DIR/export-root has no export.done and this run has no prova-setup.txt — not a rehearsal run, teardown does not delete it; wrong --run-id?"
    fi
    log "export-root of run $RUN_ID is a rehearsal's — teardown may delete it"
  fi
  if ! getent passwd "$PROVA_USER" >/dev/null; then
    log "$PROVA_USER does not exist — nothing to remove"
  else
    load_user "$PROVA_USER"
    read -r S C < <(subid_range "$U_NAME" "$U_UID" "$ROOTLESS_SUBUID_FILE")
    read -r SG CG < <(subid_range "$U_NAME" "$U_UID" "$ROOTLESS_SUBGID_FILE")
    SLICE="user-$U_UID.slice"
    # rehearsal_processes [<slice uid>] — processes with the rehearsal's ids (outside that slice).
    rehearsal_processes() {
      local out rc=0
      out="$(host_processes)" || rc=$?
      [ "$rc" = 0 ] || die "ps failed (exit $rc) — the processes of the rehearsal's ids are not measured; teardown stops (fail-closed)"
      processes_using_ids "$U_UID" "$U_GID" "$S" "$C" "$SG" "$CG" "${1:-}" <<<"$out"
    }
    # Pre-check (T172p), before anything is changed — also in preview.
    clash="$(rehearsal_processes "$U_UID")"
    if [ -n "$clash" ]; then
      die "uid collision: $(wc -l <<<"$clash") process(es) run with the rehearsal's uid $U_UID / gid $U_GID or its subordinate ranges ($S+$C, $SG+$CG) but are NOT in $SLICE (first 10):
$(sed -n '1,10p' <<<"$clash" | sed 's/^/    /')
  Nothing was changed. Such a process belongs to something else (e.g. a root Docker container whose image user has this uid); teardown stops the rehearsal only by its units and would leave the user's ids shared. Way out: DEPLOY_RUNBOOK §K.11 'uid çakışması'."
    fi
    log "OK pre-check: no process with uid $U_UID / gid $U_GID or an id of $S+$C / $SG+$CG outside $SLICE"
    step_teardown() {
      local state u
      if [ -S "$U_DOCKER_HOST_PATH" ]; then
        [ -d "$PDIR" ] && compose user "$PDIR" "$PROFILES" down -v --remove-orphans || true
        as_user dockerd-rootless-setuptool.sh uninstall || true
      fi
      loginctl disable-linger "$U_NAME" || true
      # By the units only: everything of the rehearsal (its systemd manager, its
      # rootless dockerd, every container) is in its slice; stop waits for the
      # processes to end. (A unit that is not loaded any more answers non-zero.)
      systemctl stop "user@$U_UID.service" "$SLICE" || true
      for u in "user@$U_UID.service" "$SLICE"; do
        state="$(systemctl show -p ActiveState --value "$u")"
        case "$state" in inactive|failed) ;; *) die "$u is '$state' after systemctl stop — userdel not run (the user and its ids stay; see the unit's journal)";; esac
      done
      log "units stopped: user@$U_UID.service, $SLICE"
      userdel -r "$U_NAME" 2>&1 | grep -v 'mail spool' || true
      rm -rf "$ROOTLESS_SYSTEMD_CONTROL_DIR/$SLICE.d" "$ROOTLESS_SYSTEMD_DIR/user@$U_UID.service.d"
      systemctl daemon-reload
      rm -rf "$RUN_DIR/export-root" "$RUN_DIR/verify-user"
    }
    U_DOCKER_HOST_PATH="$U_RUNTIME/docker.sock"
    act "remove the rehearsal: stack + volumes, daemon, linger, its units (user@$U_UID.service, $SLICE), user and home, MemoryMax and stop-time drop-ins, this run's archives" \
        "none (the rehearsal holds nothing that is not on the live stack)" step_teardown
    if [ "$APPLY" = 1 ]; then
      getent passwd "$PROVA_USER" >/dev/null && die "$PROVA_USER still exists"
      grep -qE "^($PROVA_USER|$U_UID):" "$ROOTLESS_SUBUID_FILE" "$ROOTLESS_SUBGID_FILE" && die "subordinate ids of $PROVA_USER still listed"
      [ ! -e "$PROVA_HOME" ] || die "$PROVA_HOME still exists"
      left="$(rehearsal_processes)"
      [ -z "$left" ] || die "$(wc -l <<<"$left") process(es) still run under the rehearsal's ids (first 5):
$(sed -n '1,5p' <<<"$left" | sed 's/^/    /')"
      # shellcheck disable=SC2086 # a list of directories
      left="$(first_lines 5 find $ROOTLESS_RESIDUE_DIRS -xdev \( -uid "$U_UID" -o \( -uid +"$((S - 1))" -uid -"$((S + C))" \) \) -print)"
      [ -z "$left" ] || die "files still owned by the rehearsal's uids: $left"
      log "OK rehearsal removed: user, ids, home, processes, archives"
    fi
  fi
fi
log "done"
