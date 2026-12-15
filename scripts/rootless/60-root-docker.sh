#!/usr/bin/env bash
# =============================================================================
# T172o (2e, 2f) — switch the ROOT Docker daemon off (after the export) or back
# on (rollback) (DEPLOY_RUNBOOK §K.11).
#
#   sudo scripts/rootless/60-root-docker.sh --state off --run-id <id> [--apply]
#   sudo scripts/rootless/60-root-docker.sh --state on  --run-id <id> [--apply]
#
# off: refuses while any container runs on the root daemon; then
#      `systemctl disable --now docker.service docker.socket` and
#      `systemctl mask docker.service docker.socket` — masked, so neither a boot,
#      a socket activation (`docker` CLI as root) nor a package script starts it.
#      /var/lib/docker is NOT touched: the root data stays for at least 7 days
#      (deleting it is a separate, approved step — §K.11).
# on:  `systemctl unmask` + `enable --now` the same units (rollback).
# containerd.service stays as it is (the rootless daemon runs its own).
# =============================================================================
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=scripts/rootless/lib.sh
. "$HERE/lib.sh"

STATE="" RUN_ID=""
while [ $# -gt 0 ]; do
  case "$1" in
    --state) STATE="${2:-}"; shift 2 ;;
    --run-id) RUN_ID="${2:-}"; shift 2 ;;
    --apply) APPLY=1; shift ;;
    -h|--help) sed -n '3,6p' "${BASH_SOURCE[0]}"; exit 2 ;;
    *) die "unknown argument: $1" ;;
  esac
done
case "$STATE" in on|off) ;; *) die "--state must be 'on' or 'off' (got '$STATE')" ;; esac
validate_run_id "$RUN_ID"
require_root_for_apply
RUN_DIR="$(run_dir_of "$RUN_ID")"
start_log "$RUN_DIR"

UNITS=(docker.service docker.socket)
log "now: active=$(systemctl is-active "${UNITS[@]}" 2>/dev/null | tr '\n' ' ') enabled=$(systemctl is-enabled "${UNITS[@]}" 2>/dev/null | tr '\n' ' ')"

step_off() {
  systemctl disable --now "${UNITS[@]}"
  systemctl mask "${UNITS[@]}"
}
step_on() {
  systemctl unmask "${UNITS[@]}"
  systemctl enable --now "${UNITS[@]}"
}

if [ "$STATE" = off ]; then
  if systemctl is-active --quiet docker.service; then
    running="$(dk root ps -q)"
    [ -z "$running" ] || die "$(wc -l <<<"$running") container(s) still run on the root daemon — stop the stack first"
  fi
  act "root Docker off: disable --now + mask ${UNITS[*]} (/var/lib/docker kept)" \
      "60-root-docker.sh --state on (unmask + enable --now)" step_off
else
  act "root Docker on: unmask + enable --now ${UNITS[*]}" \
      "60-root-docker.sh --state off" step_on
fi

if [ "$APPLY" = 1 ]; then
  a="$(systemctl is-active "${UNITS[@]}" 2>/dev/null | tr '\n' ' ' || true)"
  e="$(systemctl is-enabled "${UNITS[@]}" 2>/dev/null | tr '\n' ' ' || true)"
  log "after: active=$a enabled=$e"
  if [ "$STATE" = off ]; then
    grep -qE '(^| )active' <<<"$a" && die "root Docker still active"
    [ ! -S /var/run/docker.sock ] || warn "/var/run/docker.sock still exists (stale socket file; harmless while masked)"
  else
    systemctl is-active --quiet docker.service || die "root Docker did not start"
  fi
fi
log "done"
