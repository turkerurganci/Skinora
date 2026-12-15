#!/usr/bin/env bash
# =============================================================================
# T172o (2c) — import the exported volumes into the target daemon and prove
# that what arrived equals what left (DEPLOY_RUNBOOK §K.11).
#
#   sudo scripts/rootless/30-import.sh --to user --user skinora --run-id <id> [--apply]
#   sudo scripts/rootless/30-import.sh --to root --user skinora --run-id <id> [--apply]      (rollback, 2f)
#   sudo scripts/rootless/30-import.sh --to user --user skinora-prova \
#        --deploy-dir /home/skinora-prova/skinora --run-id <id> [--apply]                     (rehearsal, 5)
#
# 1. The source export (export-root for --to user, export-user for --to root)
#    must be complete (export.done) and every archive must match its sha256.
#    A --live-copy export is refused for the real user.
# 2. The volumes are created BY COMPOSE (`up --no-start --no-build --pull never`)
#    on the target, so their labels are compose's own (com.docker.compose.project /
#    .volume) and compose later treats them as its volumes, not as foreign ones.
#    Containers are created, not started.
# 3. Per volume: emptied (a fresh volume may already hold the image's files),
#    the archive streamed in on stdin (the run directory stays root only) and
#    unpacked INSIDE a container of the target daemon as uid 0 with
#    --numeric-owner — inside a rootless container uid n is the container's n,
#    so ownership is the same as the containers saw it before.
# 4. The volume is archived again and its manifest compared with the export's:
#    owner, mode, size per entry and sha256 per file. Any difference stops.
# Guards: --to user refuses a target where a project container was ever
# started (it would be overwriting live data); --to root refuses unless the
# pre-migration export (export-root) is still present and intact — the old
# root volumes are overwritten with the CURRENT data, never reused blindly.
# Rollback: --to user — `docker compose down -v` as the user (the root volumes
# were never touched); --to root — re-import export-root (the pre-migration data).
# =============================================================================
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=scripts/rootless/lib.sh
. "$HERE/lib.sh"

TO="" USER_NAME="" RUN_ID="" DEPLOY_DIR="$ROOTLESS_DEFAULT_DEPLOY_DIR" PROFILES="$ROOTLESS_DEFAULT_PROFILES"
while [ $# -gt 0 ]; do
  case "$1" in
    --to) TO="${2:-}"; shift 2 ;;
    --user) USER_NAME="${2:-}"; shift 2 ;;
    --run-id) RUN_ID="${2:-}"; shift 2 ;;
    --deploy-dir) DEPLOY_DIR="${2:-}"; shift 2 ;;
    --profiles) PROFILES="${2:-}"; shift 2 ;;
    --apply) APPLY=1; shift ;;
    -h|--help) sed -n '3,9p' "${BASH_SOURCE[0]}"; exit 2 ;;
    *) die "unknown argument: $1" ;;
  esac
done
validate_side "$TO"
validate_user "$USER_NAME"
validate_run_id "$RUN_ID"
validate_deploy_dir "$USER_NAME" "$DEPLOY_DIR"
[[ "$PROFILES" =~ ^[a-z\ ]*$ ]] || die "--profiles takes lower-case profile names separated by spaces"
if [ "$TO" = root ] && [ "$USER_NAME" = "$PROVA_USER" ]; then
  die "--to root is the rollback of the real migration; the rehearsal never imports into the root daemon"
fi
require_root_for_apply
RUN_DIR="$(run_dir_of "$RUN_ID")"
start_log "$RUN_DIR"
umask 077

if [ "$TO" = user ]; then SRC="$RUN_DIR/export-root"; else SRC="$RUN_DIR/export-user"; fi
VERIFY="$RUN_DIR/verify-$TO"
log "source: $SRC target: $TO daemon deploy_dir=$DEPLOY_DIR profiles='$PROFILES'"

# ---- 1. the source export ------------------------------------------------------------
verify_export_dir() {
  local dir="$1" k
  [ -f "$dir/export.done" ] || die "$dir has no export.done — the export is missing or incomplete"
  for k in "${VOLUME_KEYS[@]}"; do
    [ -f "$dir/$k.tar" ] && [ -f "$dir/$k.tar.sha256" ] && [ -f "$dir/$k.manifest" ] \
      || die "$dir: archive, hash or manifest of $k is missing"
  done
  (cd "$dir" && sha256sum --quiet -c ./*.tar.sha256) || die "$dir: an archive does not match its sha256 — corrupted, do not import"
  log "OK $dir: ${#VOLUME_KEYS[@]} archives match their sha256"
}
verify_export_dir "$SRC"
if grep -qx 'live_copy=1' "$SRC/export.done" && [ "$USER_NAME" != "$PROVA_USER" ]; then
  die "$SRC is a --live-copy (rehearsal) export — never imported for the real user"
fi
if [ "$TO" = root ]; then
  log "rollback guard: the pre-migration export must still be intact"
  verify_export_dir "$RUN_DIR/export-root"
fi

# ---- 2. the target -----------------------------------------------------------------------
load_user "$USER_NAME"
if [ "$TO" = user ]; then
  is_rootless_daemon user || die "the daemon of $U_NAME is not rootless/not running"
else
  if is_rootless_daemon root; then die "the root daemon reports rootless — wrong socket?"; fi
fi
[ -z "$(project_running "$TO")" ] || die "the $ROOTLESS_PROJECT stack runs on the $TO daemon — stop it first"
check_helper_image "$TO"

if [ "$TO" = user ]; then
  for c in $(dk user ps -aq --filter "label=com.docker.compose.project=$ROOTLESS_PROJECT"); do
    started="$(dk user inspect -f '{{.State.StartedAt}}' "$c")"
    case "$started" in
      0001-01-01T00:00:00Z) ;;
      *) die "container $c on $U_NAME's daemon has run before ($started) — its volumes may hold data written there; refusing to overwrite" ;;
    esac
  done
fi

step_create() {
  compose "$TO" "$DEPLOY_DIR" "$PROFILES" up --no-start --no-build --pull never
}
act "compose up --no-start on the $TO daemon (creates network, volumes with compose labels, containers — nothing starts)" \
    "compose down -v on the $TO daemon (--to user only; the root volumes are not touched)" step_create

check_labels() {
  local k vol labels
  check_volume_set "$TO"
  for k in "${VOLUME_KEYS[@]}"; do
    vol="$(volume_name "$k")"
    labels="$(dk "$TO" volume inspect -f '{{index .Labels "com.docker.compose.project"}} {{index .Labels "com.docker.compose.volume"}}' "$vol")"
    [ "$labels" = "$ROOTLESS_PROJECT $k" ] || die "volume $vol carries labels '$labels', expected '$ROOTLESS_PROJECT $k' (not created by compose?)"
  done
  log "OK ${#VOLUME_KEYS[@]} volumes exist with compose labels on the $TO daemon"
}
if [ "$APPLY" = 1 ]; then check_labels; fi

# ---- 3 + 4. content -------------------------------------------------------------------------
step_import() {
  local k vol a started
  mkdir -p "$VERIFY"
  chmod 700 "$VERIFY"
  printf 'key\tmanifest_sha256\tseconds\n' > "$VERIFY/import.tsv"
  for k in "${VOLUME_KEYS[@]}"; do
    vol="$(volume_name "$k")"
    a="$SRC/$k.tar"
    started=$SECONDS
    dk "$TO" run --rm --network none --user 0:0 -v "$vol:/v" --entrypoint find "$ROOTLESS_HELPER_IMAGE" /v -mindepth 1 -delete
    dk "$TO" run --rm -i --network none --user 0:0 -v "$vol:/v" --entrypoint tar "$ROOTLESS_HELPER_IMAGE" \
      --numeric-owner --same-owner -C /v -xpf - < "$a"
    dk "$TO" run --rm --network none --user 0:0 -v "$vol:/v:ro" --entrypoint tar "$ROOTLESS_HELPER_IMAGE" \
      --numeric-owner -C /v -cf - . > "$VERIFY/$k.tar"
    archive_manifest "$VERIFY/$k.tar" > "$VERIFY/$k.manifest"
    compare_manifests "$SRC/$k.manifest" "$VERIFY/$k.manifest" "$vol"
    rm -f "$VERIFY/$k.tar"
    printf '%s\t%s\t%s\n' "$k" "$(sha256_of "$VERIFY/$k.manifest")" "$((SECONDS - started))" >> "$VERIFY/import.tsv"
  done
  printf 'to=%s\nuser=%s\ntime=%s\n' "$TO" "$USER_NAME" "$(ts)" > "$VERIFY/import.done"
}
act "empty, unpack and re-check ${#VOLUME_KEYS[@]} volumes on the $TO daemon" \
    "$([ "$TO" = user ] && echo "compose down -v as $USER_NAME" || echo "re-import $RUN_DIR/export-root (pre-migration data)")" step_import
log "done"
