#!/usr/bin/env bash
# =============================================================================
# T172o (2b) — export every named volume of the trial into archives
# (DEPLOY_RUNBOOK §K.11).
#
#   sudo scripts/rootless/20-export.sh --from root --run-id <id> [--apply]
#   sudo scripts/rootless/20-export.sh --from user --user skinora --run-id <id> [--apply]   (rollback, 2f)
#   sudo scripts/rootless/20-export.sh --from root --live-copy --run-id <id> [--apply]      (rehearsal only, 5)
#
# Writes <state>/<run-id>/export-<from>/ (root only, 700): per volume
#   <key>.tar          tar --numeric-owner of the volume (numeric uid/gid as the
#                      containers see them; made by the helper image's GNU tar
#                      on THAT daemon, volume mounted read-only, no network)
#   <key>.tar.sha256   archive hash
#   <key>.manifest     owner/mode/size per entry + sha256 per file (host GNU tar)
#   export.tsv         key, sha256, entries, files, bytes, max uid, max gid
#   db-backup-dir      host path of the database backup bind mount
#   inventory.tsv      container, image, configured user, bind mounts (no content)
#   export.done        written last; import refuses an export without it
#   <key>.tar.changed  --live-copy only: files tar saw change while reading
# The stack must be STOPPED on that daemon (a running SQL Server's files are not
# a consistent copy). --live-copy skips that check for the rehearsal; such an
# export is marked and 30-import.sh refuses it for the real user. On a live copy
# GNU tar's exit 1 with only "file changed/removed as we read it" is recorded
# (<key>.tar.changed, export.done live_changed_files) and the export goes on.
# Stops on: a missing or unexpected project volume, a running stack, an
# archive that would be overwritten, a uid/gid above 65535 (cannot map rootless),
# any other tar failure, and tar exit 1 without --live-copy.
# Rollback: none needed — reads volumes, writes only into the run directory.
# =============================================================================
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=scripts/rootless/lib.sh
. "$HERE/lib.sh"

FROM="" USER_NAME="" RUN_ID="" LIVE_COPY=0
while [ $# -gt 0 ]; do
  case "$1" in
    --from) FROM="${2:-}"; shift 2 ;;
    --user) USER_NAME="${2:-}"; shift 2 ;;
    --run-id) RUN_ID="${2:-}"; shift 2 ;;
    --live-copy) LIVE_COPY=1; shift ;;
    --apply) APPLY=1; shift ;;
    -h|--help) sed -n '3,8p' "${BASH_SOURCE[0]}"; exit 2 ;;
    *) die "unknown argument: $1" ;;
  esac
done
validate_side "$FROM"
validate_run_id "$RUN_ID"
if [ "$FROM" = user ]; then
  validate_user "$USER_NAME"
  [ "$LIVE_COPY" = 0 ] || die "--live-copy is for the rehearsal's export from the root daemon only"
else
  [ -z "$USER_NAME" ] || die "--user is not used with --from root"
fi
require_root_for_apply
RUN_DIR="$(run_dir_of "$RUN_ID")"
OUT="$RUN_DIR/export-$FROM"
start_log "$RUN_DIR"
umask 077

[ "$FROM" = user ] && load_user "$USER_NAME"
if [ "$FROM" = user ]; then
  is_rootless_daemon user || die "the daemon of $U_NAME is not rootless/not running"
else
  if is_rootless_daemon root; then die "the root daemon reports rootless — wrong socket?"; fi
fi

check_volume_set "$FROM"
log "volumes: ${VOLUME_KEYS[*]}"

running="$(project_running "$FROM")"
if [ -n "$running" ]; then
  if [ "$LIVE_COPY" = 1 ]; then
    warn "LIVE COPY: $(wc -l <<<"$running") containers are running — rehearsal copy only, not a consistent backup"
  else
    die "the $ROOTLESS_PROJECT stack runs on the $FROM daemon ($(wc -l <<<"$running") containers) — stop it first (§K.11)"
  fi
fi

if [ -e "$OUT/export.done" ] || ls "$OUT"/*.tar >/dev/null 2>&1; then
  die "$OUT already holds an export — use a new --run-id, never overwrite an archive"
fi
check_helper_image "$FROM"

# The backup bind mount's host path, from the database container itself (never from .env.trial).
DB_CONTAINER="$(first_lines 1 dk "$FROM" ps -aq --filter "label=com.docker.compose.project=$ROOTLESS_PROJECT" --filter "label=com.docker.compose.service=skinora-db")"
[ -n "$DB_CONTAINER" ] || die "no skinora-db container on the $FROM daemon"
DB_BACKUP_DIR="$(dk "$FROM" inspect -f '{{range .Mounts}}{{if eq .Destination "/var/opt/mssql/backup"}}{{.Source}}{{end}}{{end}}' "$DB_CONTAINER")"
[ -n "$DB_BACKUP_DIR" ] || die "skinora-db has no /var/opt/mssql/backup mount"
log "database backup bind mount: $DB_BACKUP_DIR"

CHANGED_TOTAL=0
step_export() {
  local k vol a sum
  mkdir -p "$OUT"
  chmod 700 "$RUN_DIR" "$OUT"
  printf '%s\n' "$DB_BACKUP_DIR" > "$OUT/db-backup-dir"
  for c in $(dk "$FROM" ps -aq --filter "label=com.docker.compose.project=$ROOTLESS_PROJECT"); do
    dk "$FROM" inspect -f '{{.Name}}	{{.Config.Image}}	user={{.Config.User}}	{{range .Mounts}}{{if eq .Type "bind"}}{{.Source}}:{{.Destination}}:{{if .RW}}rw{{else}}ro{{end}} {{end}}{{end}}' "$c"
  done | sort > "$OUT/inventory.tsv"
  printf 'key\tsha256\tentries\tfiles\tbytes\tmax_uid\tmax_gid\n' > "$OUT/export.tsv"
  for k in "${VOLUME_KEYS[@]}"; do
    vol="$(volume_name "$k")"
    a="$OUT/$k.tar"
    local started=$SECONDS rc=0 n
    dk "$FROM" run --rm --network none --user 0:0 -v "$vol:/v:ro" --entrypoint tar "$ROOTLESS_HELPER_IMAGE" \
      --numeric-owner -C /v -cf - . > "$a.part" 2> "$a.err" || rc=$?
    if [ -s "$a.err" ]; then log "tar ($vol, exit $rc) wrote:"; sed -n '1,20p' "$a.err" | sed 's/^/    /'; fi
    if [ "$rc" != 0 ]; then
      # GNU tar exit 1 = a file changed (or vanished) while it was read. On a
      # running stack (--live-copy, rehearsal only) that is expected: the archive
      # holds every file as read, is hashed and compared on import as usual, and
      # the copy never claimed to be consistent — so it is recorded and the export
      # goes on. Any other exit or message, and exit 1 without --live-copy (the
      # stack must be stopped there), stops (validation round 2, S4-1).
      if [ "$rc" = 1 ] && [ "$LIVE_COPY" = 1 ] && live_tar_warnings_only "$a.err"; then
        grep -E "$LIVE_TAR_WARNING" "$a.err" | sed -E 's/^tar: (.*): [^:]*$/\1/' > "$a.changed"
        n="$(wc -l < "$a.changed")"
        CHANGED_TOTAL=$((CHANGED_TOTAL + n))
        warn "LIVE COPY: $vol — tar exit 1: $n file(s) changed or vanished while read (listed in $a.changed); recorded, the export goes on (rehearsal copy, not a consistent backup)"
      elif [ "$rc" = 1 ] && [ "$LIVE_COPY" = 1 ]; then
        die "tar exit 1 for $vol with a message other than 'file changed/removed while read' (lines above) — stops, also for a live copy"
      elif [ "$rc" = 1 ]; then
        die "tar exit 1 for $vol: a file changed while read (lines above) — the $ROOTLESS_PROJECT stack is not stopped or something writes into the volume; a real export never accepts that"
      else
        die "tar in the helper container failed for $vol (exit $rc; lines above)"
      fi
    fi
    rm -f "$a.err"
    mv "$a.part" "$a"
    sum="$(sha256_of "$a")"
    printf '%s  %s\n' "$sum" "$k.tar" > "$a.sha256"
    archive_manifest "$a" > "$OUT/$k.manifest"
    read -r e f b mu mg < <(manifest_summary "$OUT/$k.manifest")
    printf '%s\t%s\t%s\t%s\t%s\t%s\t%s\n' "$k" "$sum" "$e" "$f" "$b" "$mu" "$mg" >> "$OUT/export.tsv"
    log "exported $vol: entries=$e files=$f bytes=$b max_uid=$mu max_gid=$mg sha256=$sum ($((SECONDS - started)) s)"
    if [ "$mu" -gt 65535 ] || [ "$mg" -gt 65535 ]; then
      die "$vol holds uid/gid above 65535 — not mappable by a 65536-id rootless range"
    fi
  done
  printf 'from=%s\nlive_copy=%s\nlive_changed_files=%s\ntime=%s\n' "$FROM" "$LIVE_COPY" "$CHANGED_TOTAL" "$(ts)" > "$OUT/export.done"
  [ "$CHANGED_TOTAL" = 0 ] || warn "LIVE COPY: $CHANGED_TOTAL file(s) in all changed while read — see $OUT/*.tar.changed"
}
act "export ${#VOLUME_KEYS[@]} volumes from the $FROM daemon into $OUT (root only, 700)" \
    "none — volumes are only read; delete $OUT when it is no longer needed (it holds database data)" step_export
log "done"
