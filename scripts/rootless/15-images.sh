#!/usr/bin/env bash
# =============================================================================
# T172o (2c, before the downtime) — copy the trial's images from the root
# daemon into the user's rootless daemon (DEPLOY_RUNBOOK §K.11).
#
#   sudo scripts/rootless/15-images.sh --user skinora --run-id <id> [--apply]
#
# The rootless daemon has its own image store: without this step compose would
# rebuild backend / frontend / sidecars (28 min measured, §K.10) and could pull
# newer tags than the ones that run today. The images run unchanged, so this
# runs while the live stack is still up — it is not part of the downtime.
# Every image of every project container (running or exited) plus the helper
# image, `docker save | docker load` as one stream (no file on disk). Check:
# the layer list (RootFS.Layers) of every image is equal on both daemons.
# Rollback: as the user, `docker image rm <images>` (or leave them; nothing uses
# them while the root stack runs).
# =============================================================================
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=scripts/rootless/lib.sh
. "$HERE/lib.sh"

USER_NAME="" RUN_ID=""
while [ $# -gt 0 ]; do
  case "$1" in
    --user) USER_NAME="${2:-}"; shift 2 ;;
    --run-id) RUN_ID="${2:-}"; shift 2 ;;
    --apply) APPLY=1; shift ;;
    -h|--help) sed -n '3,6p' "${BASH_SOURCE[0]}"; exit 2 ;;
    *) die "unknown argument: $1" ;;
  esac
done
validate_user "$USER_NAME"
validate_run_id "$RUN_ID"
require_root_for_apply
RUN_DIR="$(run_dir_of "$RUN_ID")"
start_log "$RUN_DIR"

mapfile -t CONTAINERS < <(dk root ps -aq --filter "label=com.docker.compose.project=$ROOTLESS_PROJECT")
[ "${#CONTAINERS[@]}" -gt 0 ] || die "no $ROOTLESS_PROJECT container on the root daemon — nothing to take the image list from"
mapfile -t IMAGES < <({ for c in "${CONTAINERS[@]}"; do dk root inspect -f '{{.Config.Image}}' "$c"; done; printf '%s\n' "$ROOTLESS_HELPER_IMAGE"; } | sort -u)
log "images (${#IMAGES[@]}):"
for i in "${IMAGES[@]}"; do
  dk root image inspect "$i" >/dev/null 2>&1 || die "image $i (used by a project container) is not on the root daemon"
  log "  $i  size=$(dk root image inspect -f '{{.Size}}' "$i") bytes"
done

load_user "$USER_NAME"
is_rootless_daemon user || die "the daemon of $U_NAME is not rootless/not running (00-host-prepare.sh first)"

step_transfer() {
  local started=$SECONDS
  dk root save "${IMAGES[@]}" | dk user load
  log "transfer took $((SECONDS - started)) s"
}
act "docker save (root) | docker load ($USER_NAME): ${#IMAGES[@]} images" \
    "as $USER_NAME: docker image rm ${IMAGES[*]}" step_transfer

if [ "$APPLY" = 1 ]; then
  TSV="$RUN_DIR/images-$USER_NAME.tsv"
  : > "$TSV"
  for i in "${IMAGES[@]}"; do
    a="$(dk root image inspect -f '{{json .RootFS.Layers}}' "$i")"
    b="$(dk user image inspect -f '{{json .RootFS.Layers}}' "$i" 2>/dev/null || echo missing)"
    [ "$a" = "$b" ] || die "image $i: layer list differs between the root daemon and $U_NAME's daemon"
    printf '%s\t%s\n' "$i" "$(printf '%s' "$a" | sha256sum | cut -d' ' -f1)" >> "$TSV"
    log "OK $i: same layers"
  done
  log "image list: $TSV"
fi
log "done"
