#!/usr/bin/env bash
# =============================================================================
# T172o (2d) — ownership of the deployment directory for the rootless daemon
# (DEPLOY_RUNBOOK §K.11).
#
#   sudo scripts/rootless/40-ownership.sh --to user --user skinora --run-id <id> [--apply]
#   sudo scripts/rootless/40-ownership.sh --to root --user skinora --run-id <id> [--apply]   (rollback, 2f)
#   sudo scripts/rootless/40-ownership.sh --to user --user skinora-prova \
#        --deploy-dir /home/skinora-prova/skinora --run-id <id> [--apply]                   (rehearsal, 5)
#
# Why: the rootless daemon is "root" only inside its user namespace. Files owned
# by the real root are outside that namespace, so the daemon could no longer
# open /opt/skinora (700) to bind-mount the compose files and secrets, and SQL
# Server (container uid 10001) could no longer write its backups.
#
# --to user:
#   * <deploy-dir> and everything below it → <user>:<user>, EXCEPT the database
#     backup directory; modes are NOT changed (secret files stay 444, the
#     secrets directories 700, .env.trial 600 — checked before and after);
#   * the backup directory → the host uid/gid that container uid/gid 10001 maps
#     to, COMPUTED from /etc/subuid and /etc/subgid (start + 10001 - 1).
#   Before anything changes: every entry's owner and mode is written to
#   ownership-before.txt (paths and numbers only, never content). The preview
#   lists the entries that are NOT root-owned today (they are given back one by
#   one in a rollback).
# --to root (needs ownership-before.txt): root:root and the backup directory
#   10001:10001, then every entry the record holds with another owner gets THAT
#   owner back (not root:root wholesale); entries created after the move stay
#   root:root. Then compared with ownership-before.txt.
# Stops on: a secret file that is not 444, a secrets directory that is not 700,
# .env.trial not 600, a backup directory entry owned by anything other than the
# expected container uid (wrong uid), a backup directory outside <deploy-dir>.
# =============================================================================
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=scripts/rootless/lib.sh
. "$HERE/lib.sh"

TO="" USER_NAME="" RUN_ID="" DEPLOY_DIR="$ROOTLESS_DEFAULT_DEPLOY_DIR"
while [ $# -gt 0 ]; do
  case "$1" in
    --to) TO="${2:-}"; shift 2 ;;
    --user) USER_NAME="${2:-}"; shift 2 ;;
    --run-id) RUN_ID="${2:-}"; shift 2 ;;
    --deploy-dir) DEPLOY_DIR="${2:-}"; shift 2 ;;
    --apply) APPLY=1; shift ;;
    -h|--help) sed -n '3,9p' "${BASH_SOURCE[0]}"; exit 2 ;;
    *) die "unknown argument: $1" ;;
  esac
done
validate_side "$TO"
validate_user "$USER_NAME"
validate_run_id "$RUN_ID"
validate_deploy_dir "$USER_NAME" "$DEPLOY_DIR"
DEPLOY_DIR="${DEPLOY_DIR%/}"
if [ "$TO" = root ] && [ "$USER_NAME" = "$PROVA_USER" ]; then
  die "--to root is the rollback of the real migration; the rehearsal directory is deleted, not given back"
fi
require_root_for_apply
RUN_DIR="$(run_dir_of "$RUN_ID")"
start_log "$RUN_DIR"
[ -d "$DEPLOY_DIR" ] || die "$DEPLOY_DIR does not exist"

# The backup directory: as recorded from the database container by the export
# (forward) — for the rehearsal its own copy inside its deploy directory.
DB_DIR="$DEPLOY_DIR/backups/trial/db"
if [ "$USER_NAME" != "$PROVA_USER" ]; then
  REC="$RUN_DIR/export-root/db-backup-dir"
  [ -f "$REC" ] || die "$REC missing — run 20-export.sh --from root first (it records the backup bind mount)"
  [ "$(cat "$REC")" = "$DB_DIR" ] \
    || die "the database backup bind mount is '$(cat "$REC")', not $DB_DIR (TRIAL_DB_BACKUP_DIR set?) — a directory outside the deployment is not handled by this script"
fi
[ -d "$DB_DIR" ] || die "$DB_DIR does not exist"
log "deploy_dir=$DEPLOY_DIR db_dir=$DB_DIR"

load_user "$USER_NAME"
read -r SUBUID_START SUBUID_COUNT < <(subid_range "$U_NAME" "$U_UID" "$ROOTLESS_SUBUID_FILE")
read -r SUBGID_START SUBGID_COUNT < <(subid_range "$U_NAME" "$U_UID" "$ROOTLESS_SUBGID_FILE")
MAPPED_UID="$(map_container_id "$DB_CONTAINER_UID" "$U_UID" "$SUBUID_START" "$SUBUID_COUNT")"
MAPPED_GID="$(map_container_id "$DB_CONTAINER_GID" "$U_GID" "$SUBGID_START" "$SUBGID_COUNT")"
log "subuid $SUBUID_START+$SUBUID_COUNT subgid $SUBGID_START+$SUBGID_COUNT → container $DB_CONTAINER_UID:$DB_CONTAINER_GID = host $MAPPED_UID:$MAPPED_GID"

if [ "$TO" = user ]; then
  WANT_OWNER="$U_UID:$U_GID" WANT_DB="$MAPPED_UID:$MAPPED_GID" FROM_DB="$DB_CONTAINER_UID:$DB_CONTAINER_GID"
else
  WANT_OWNER="0:0" WANT_DB="$DB_CONTAINER_UID:$DB_CONTAINER_GID" FROM_DB="$MAPPED_UID:$MAPPED_GID"
fi

listing() {
  find "$DEPLOY_DIR" -xdev -printf '%U:%G %m %p\n' | LC_ALL=C sort -k3
}
BEFORE="$RUN_DIR/ownership-before.txt"

# ---- owners that are not root's default (validation round 1, S4-6) ---------------------------
# --to user: measured now — they go into the record and a rollback gives them back.
# --to root: read from the record — these are restored one by one after root:root.
if [ "$TO" = user ]; then
  [ ! -e "$BEFORE" ] || log "record already exists (re-run): $BEFORE — it is kept, not rewritten"
  # (informational; the record itself is written by step_chown)
  OFF="$(owners_off_default <(listing) "$DB_DIR")"
  if [ -n "$OFF" ]; then
    log "entries NOT owned by root:root (backup dir: not $DB_CONTAINER_UID:$DB_CONTAINER_GID) — recorded, a rollback gives them back: $(wc -l <<<"$OFF")"
    sed -n '1,20p' <<<"$OFF" | sed 's/^/    /'
  else
    log "every entry is root:root (backup dir $DB_CONTAINER_UID:$DB_CONTAINER_GID)"
  fi
else
  if [ ! -f "$BEFORE" ]; then
    if [ "$APPLY" = 1 ]; then
      die "$BEFORE missing — without the record the old owners cannot be given back (did 40-ownership.sh --to user run in this run-id?)"
    fi
    warn "$BEFORE missing — --apply will stop"
  else
    OFF="$(owners_off_default "$BEFORE" "$DB_DIR")"
    if [ -n "$OFF" ]; then
      log "owners to give back from the record (not root:root): $(wc -l <<<"$OFF")"
      sed -n '1,20p' <<<"$OFF" | sed 's/^/    /'
    else
      log "the record holds only root:root (backup dir $DB_CONTAINER_UID:$DB_CONTAINER_GID) — nothing to give back one by one"
    fi
  fi
fi

# ---- modes that must survive (criterion 2d) -------------------------------------------------
check_modes() {
  local bad="" f m
  for f in "$DEPLOY_DIR/secrets" "$DEPLOY_DIR/secrets/trial" "$DB_DIR"; do
    [ -d "$f" ] || continue
    m="$(stat -c '%a' "$f")"
    [ "$m" = 700 ] || bad="$bad $f=$m(want 700)"
  done
  if [ -d "$DEPLOY_DIR/secrets/trial" ]; then
    while IFS= read -r -d '' f; do
      m="$(stat -c '%a' "$f")"
      [ "$m" = 444 ] || bad="$bad $f=$m(want 444)"
    done < <(find "$DEPLOY_DIR/secrets/trial" -mindepth 1 -maxdepth 1 -type f -print0)
  fi
  if [ -e "$DEPLOY_DIR/.env.trial" ]; then
    m="$(stat -c '%a' "$DEPLOY_DIR/.env.trial")"
    [ "$m" = 600 ] || bad="$bad $DEPLOY_DIR/.env.trial=$m(want 600)"
  else
    bad="$bad $DEPLOY_DIR/.env.trial=missing"
  fi
  [ -z "$bad" ] || die "unexpected modes:$bad — fix them deliberately (§K.10 İzinler) before changing owners"
  log "OK modes: secrets 700, secret files 444, .env.trial 600, backup dir 700"
}
check_modes

# Every entry of the backup directory must belong to the container uid we are
# moving away from (or already to the target — a re-run).
check_db_owners() {
  local odd
  odd="$(first_lines 20 find "$DB_DIR" \( ! -uid "${FROM_DB%:*}" -o ! -gid "${FROM_DB#*:}" \) \( ! -uid "${WANT_DB%:*}" -o ! -gid "${WANT_DB#*:}" \) -printf '%U:%G %p\n')"
  [ -z "$odd" ] || die "entries in $DB_DIR owned by neither $FROM_DB nor $WANT_DB (wrong uid?):
$odd"
  log "OK $DB_DIR: every entry is $FROM_DB or already $WANT_DB"
}
check_db_owners

step_chown() {
  if [ "$TO" = user ]; then
    if [ ! -e "$BEFORE" ]; then
      listing > "$BEFORE" || die "could not list $DEPLOY_DIR into $BEFORE"
    fi
    chmod 600 "$BEFORE"
    log "owners and modes before: $BEFORE ($(wc -l < "$BEFORE") entries)"
  fi
  local mbefore line own p n=0
  mbefore="$(listing | cut -d' ' -f2-)"
  find "$DEPLOY_DIR" -xdev -path "$DB_DIR" -prune -o -exec chown -h "$WANT_OWNER" {} +
  chown -R -h "$WANT_DB" "$DB_DIR"
  if [ "$TO" = root ]; then
    # The recorded owners that were not root's default, one by one (S4-6).
    while IFS= read -r line; do
      [ -n "$line" ] || continue
      own="${line%% *}" p="${line#* }"
      if [ -e "$p" ] || [ -L "$p" ]; then
        chown -h "$own" "$p"
        n=$((n + 1))
      else
        log "  recorded but not there any more: $p"
      fi
    done < <(owners_off_default "$BEFORE" "$DB_DIR")
    log "gave $n recorded owner(s) back"
  fi
  [ "$(listing | cut -d' ' -f2-)" = "$mbefore" ] || die "a mode changed while changing owners (setuid/setgid bit?) — compare with $BEFORE"
  log "OK modes unchanged"
}
if [ "$TO" = user ]; then
  act "chown $DEPLOY_DIR → $WANT_OWNER (backup dir excluded), $DB_DIR → $WANT_DB" \
      "40-ownership.sh --to root (root:root, backup dir $DB_CONTAINER_UID:$DB_CONTAINER_GID, recorded non-root owners back)" step_chown
else
  act "chown $DEPLOY_DIR → $WANT_OWNER (backup dir excluded), $DB_DIR → $WANT_DB, then the recorded non-root owners back" \
      "40-ownership.sh --to user" step_chown
fi

if [ "$APPLY" = 1 ]; then
  check_modes
  if [ "$TO" = user ]; then
    odd="$(first_lines 20 find "$DEPLOY_DIR" -xdev -path "$DB_DIR" -prune -o \( ! -uid "${WANT_OWNER%:*}" -o ! -gid "${WANT_OWNER#*:}" \) -printf '%U:%G %p\n')"
    [ -z "$odd" ] || die "entries not owned by $WANT_OWNER after chown:
$odd"
    odd="$(first_lines 20 find "$DB_DIR" \( ! -uid "${WANT_DB%:*}" -o ! -gid "${WANT_DB#*:}" \) -printf '%U:%G %p\n')"
    [ -z "$odd" ] || die "entries in $DB_DIR not owned by $WANT_DB after chown:
$odd"
    log "OK owners: $DEPLOY_DIR $WANT_OWNER, $DB_DIR $WANT_DB"
  else
    # Paths present before and now: owner and mode must be what they were.
    # shellcheck disable=SC2016 # awk program, not shell
    diffs="$(first_lines 20 awk 'NR == FNR { k = $0; sub(/^[^ ]+ [^ ]+ /, "", k); b[k] = $1 " " $2; next }
                  { k = $0; sub(/^[^ ]+ [^ ]+ /, "", k); if ((k in b) && b[k] != $1 " " $2) print b[k] " -> " $1 " " $2 " " k }' \
             "$BEFORE" <(listing))"
    [ -z "$diffs" ] || die "owner/mode differs from $BEFORE (before, now, path):
$diffs"
    log "OK every path that existed before the migration has its old owner and mode back"
    # Paths made after the move: root's default (root:root, backup dir container uid).
    # shellcheck disable=SC2016 # awk program, not shell
    newodd="$(first_lines 20 awk 'NR == FNR { k = $0; sub(/^[^ ]+ [^ ]+ /, "", k); b[k] = 1; next }
                  { k = $0; sub(/^[^ ]+ /, "", k); if (!(k in b)) print }' \
             "$BEFORE" <(owners_off_default <(listing) "$DB_DIR"))"
    [ -z "$newodd" ] || die "entries made after the move are not root's default owner:
$newodd"
    log "OK owners: the recorded ones back, the rest $WANT_OWNER, $DB_DIR $WANT_DB"
  fi
fi
log "done"
