#!/usr/bin/env bash
# =============================================================================
# T172o (2a) — host preparation for rootless Docker (DEPLOY_RUNBOOK §K.11).
#
#   sudo scripts/rootless/00-host-prepare.sh --user skinora --run-id <id> [--apply]
#   sudo scripts/rootless/00-host-prepare.sh --user skinora-prova --memory-max 3G --run-id <id> [--apply]
#
# Steps (each with its rollback in the log):
#   1. packages uidmap + slirp4netns (apt-get install --no-upgrade, NEEDRESTART_MODE=l:
#      needrestart only lists, restarts nothing — a restarted root dockerd would
#      restart the live stack)
#   2. the user: no password (locked), no sudo, no SSH key, shell nologin,
#      not in the docker group (an existing user: the same is checked, or it stops),
#      with an EXPLICIT uid/gid (T172p — below; never useradd's next free uid)
#   3. one subordinate uid/gid range of 65536 ids that overlaps no other range
#   4. (rehearsal user only) systemd MemoryMax on user-<uid>.slice — protects the live stack
#   5. the stop time of user@<uid>.service: 90 s (Ubuntu ships 5 s — at a host
#      shutdown SQL Server was killed after 5 s, measured 2026-12-16). Must stay
#      above skinora-db's stop_grace_period (60 s, docker-compose.yml)
#   6. loginctl enable-linger (the user's systemd starts at boot without a login)
#   7. AppArmor: kernel.apparmor_restrict_unprivileged_userns stays 1; the
#      rootlesskit profile must attach to the rootlesskit binary that is
#      installed (measured, never assumed)
#   8. the user's daemon.json (log limits like /etc/docker/daemon.json) and a
#      docker.service drop-in pinning the network: slirp4netns, builtin port
#      driver, host loopback disabled
#   9. dockerd-rootless-setuptool.sh install → the user's docker.service
#   Criterion: `docker info` security options contain name=rootless.
#
# uid/gid of the user (T172p). A root Docker container's process runs with its
# container uid AS the host uid; useradd's next free uid (2026-12-16: 1001) was
# the uid of the live frontend (`nextjs`), and a uid-wide kill hit it. The ids
# in use are measured (lib.sh id_set_measure): every process' uids and gids
# (root Docker containers' included), every root Docker container's
# Config.User — stopped ones too; a name is resolved from a running container
# of the same image, otherwise --apply stops —, every passwd and group entry,
# every subordinate range. Rule: the smallest id >= 42000 used by none of them,
# the same value as uid and gid (groupadd --gid, useradd --uid --gid).
# Why 42000: inside the regular-user range of Ubuntu (login.defs UID_MIN 1000 ..
# UID_MAX 60000; above it systemd's reserved ranges and nobody 65534), and away
# from where container images put their users — 0..1099 (useradd's own band,
# node/nextjs 1000/1001, alpine/nginx 100/101, grafana 472, redis 999),
# 10000..10099 (mssql/loki 10001), 50000 (airflow), 65532/65534 (distroless,
# nobody) — so that an image pulled later is unlikely to bring this uid.
# Measured, never assumed: the preview writes the chosen value and the measured
# set; --apply measures again right before useradd. An EXISTING user whose
# uid or gid is in the set (its own slice, passwd entry and group left out)
# stops the script before any change, with the way out. Measurement that
# fails (Docker unreadable, ps/getent failing): preview warns, --apply stops.
# =============================================================================
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=scripts/rootless/lib.sh
. "$HERE/lib.sh"

usage() {
  sed -n '3,6p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'
  exit 2
}

USER_NAME="" RUN_ID="" MEMORY_MAX=""
while [ $# -gt 0 ]; do
  case "$1" in
    --user) USER_NAME="${2:-}"; shift 2 ;;
    --run-id) RUN_ID="${2:-}"; shift 2 ;;
    --memory-max) MEMORY_MAX="${2:-}"; shift 2 ;;
    --apply) APPLY=1; shift ;;
    -h|--help) usage ;;
    *) die "unknown argument: $1" ;;
  esac
done
validate_user "$USER_NAME"
validate_run_id "$RUN_ID"
if [ "$USER_NAME" = "$PROVA_USER" ]; then
  [ -n "$MEMORY_MAX" ] || die "the rehearsal user needs --memory-max (criterion 5: the live stack is protected)"
  [[ "$MEMORY_MAX" =~ ^[1-9][0-9]*[MG]$ ]] || die "--memory-max must look like 3G or 2560M (got '$MEMORY_MAX')"
else
  [ -z "$MEMORY_MAX" ] || die "--memory-max is for the rehearsal user only (no memory limit on the live stack was decided)"
fi
require_root_for_apply

RUN_DIR="$(run_dir_of "$RUN_ID")"
start_log "$RUN_DIR"
CHANGES="$RUN_DIR/host-prepare-$USER_NAME.changes"
log "user=$USER_NAME run_dir=$RUN_DIR memory_max=${MEMORY_MAX:-none}"

# ---- measurements (read only) ---------------------------------------------------
OS_RELEASE="${ROOTLESS_OS_RELEASE:-/etc/os-release}"
# shellcheck source=/dev/null
os_id="$(. "$OS_RELEASE" && printf '%s %s' "${ID:-?}" "${VERSION_ID:-?}")"
log "os: $os_id"
[ "$os_id" = "ubuntu 24.04" ] || die "measured on Ubuntu 24.04 only (AppArmor userns rule); got '$os_id'"

pkg_installed() { [[ "$(dpkg-query -W -f='${Status}' "$1" 2>/dev/null || true)" == *'install ok installed'* ]]; }
for p in docker-ce docker-ce-rootless-extras dbus-user-session; do
  pkg_installed "$p" || die "package $p is not installed — it is a precondition, not something this script installs"
  log "package $p: installed $(dpkg-query -W -f='${Version}' "$p")"
done
MISSING_PKGS=()
for p in uidmap slirp4netns; do
  if pkg_installed "$p"; then log "package $p: installed $(dpkg-query -W -f='${Version}' "$p")"
  else log "package $p: missing"; MISSING_PKGS+=("$p"); fi
done

userns="$(sysctl -n kernel.apparmor_restrict_unprivileged_userns 2>/dev/null || echo '?')"
log "kernel.apparmor_restrict_unprivileged_userns=$userns (kept as is)"

RK="$(command -v rootlesskit || true)"
[ -n "$RK" ] || die "rootlesskit not found (docker-ce-rootless-extras)"
APPARMOR_DIR="${ROOTLESS_APPARMOR_DIR:-/etc/apparmor.d}"
# Two profile forms attach to a path: `profile <name> <path> ...` (name given)
# and `<path> ...` / `"<path>" ...` (the path is the name — the form the Docker
# docs use for rootlesskit on Ubuntu 24.04).
NAMED_RE="^[[:space:]]*profile[[:space:]]+[^[:space:]]+[[:space:]]+\"?${RK}\"?([[:space:]]|\$)"
PATH_RE="^[[:space:]]*\"?${RK}\"?([[:space:]]|\{|\$)"
PROFILE_FILE="$(grep -lE "$NAMED_RE|$PATH_RE" "$APPARMOR_DIR"/* 2>/dev/null | head -n 1 || true)"
if [ "$userns" = 1 ]; then
  [ -n "$PROFILE_FILE" ] || die "no AppArmor profile in $APPARMOR_DIR attaches to $RK — with apparmor_restrict_unprivileged_userns=1 rootlesskit cannot create its user namespace. Create the profile (Docker docs, rootless on Ubuntu 24.04) as a separately approved change; this script does not."
  if grep -qE "$NAMED_RE" "$PROFILE_FILE"; then
    PROFILE_NAME="$(first_lines 1 grep -hE "$NAMED_RE" "$PROFILE_FILE")"
    PROFILE_NAME="$(awk '{print $2}' <<<"$PROFILE_NAME")"
  else
    PROFILE_NAME="$RK"
  fi
  log "AppArmor: $RK → profile '$PROFILE_NAME' in $PROFILE_FILE"
  # Loaded state. grep exit 1 = not loaded (stop); exit 2 = the file cannot be
  # read (missing, or "Permission denied" when not root even though -r may say
  # readable). Unreadable is not "not loaded": preview warns (not measured),
  # --apply stops (fail-closed — a root run must be able to read it).
  AA_LOADED="${ROOTLESS_APPARMOR_PROFILES:-/sys/kernel/security/apparmor/profiles}"
  loaded_rc=0
  loaded_line="$(grep -m 1 "^$PROFILE_NAME " "$AA_LOADED" 2>/dev/null)" || loaded_rc=$?
  case "$loaded_rc" in
    0) log "AppArmor: profile '$PROFILE_NAME' loaded: $loaded_line" ;;
    1) die "AppArmor profile '$PROFILE_NAME' exists but is not loaded (not in $AA_LOADED)" ;;
    *)
      if [ "$APPLY" = 1 ]; then
        die "cannot read $AA_LOADED (grep exit $loaded_rc) — loaded state of AppArmor profile '$PROFILE_NAME' not measured; --apply stops (fail-closed)"
      fi
      warn "cannot read $AA_LOADED (grep exit $loaded_rc; not root?) — loaded state of AppArmor profile '$PROFILE_NAME' not measured; --apply will stop here unless it can be read"
      ;;
  esac
fi
SETUPTOOL="$(command -v dockerd-rootless-setuptool.sh || true)"
[ -n "$SETUPTOOL" ] || die "dockerd-rootless-setuptool.sh not found (docker-ce-rootless-extras)"
log "setuptool: $SETUPTOOL"

USER_EXISTS=0
if getent passwd "$USER_NAME" >/dev/null; then
  USER_EXISTS=1
  load_user "$USER_NAME"
  log "user $U_NAME exists: uid=$U_UID home=$U_HOME"
  for g in $(id -nG "$U_NAME"); do
    case "$g" in docker|sudo|admin|wheel) die "user $U_NAME is in group '$g' — it must have no root Docker access and no sudo";; esac
  done
  [ ! -e "$U_HOME/.ssh/authorized_keys" ] || die "user $U_NAME has $U_HOME/.ssh/authorized_keys — no SSH key is allowed"
  # An existing user must not be able to log in either, as step 2 would have
  # made it: shell nologin and password locked (`passwd -S` field 2 = L;
  # validation round 3, S4-6). passwd -S needs root: unreadable in preview
  # warns (not measured), --apply stops (fail-closed).
  pw="$(getent passwd "$U_NAME")" || die "cannot read the passwd entry of $U_NAME"
  shell="${pw##*:}"
  case "$shell" in
    */nologin) ;;
    *) die "user $U_NAME exists with shell '$shell' — it must be nologin (usermod --shell /usr/sbin/nologin $U_NAME, then run again)" ;;
  esac
  PERR="$RUN_DIR/passwd-S-$U_NAME.err" prc=0
  pst="$(passwd -S "$U_NAME" 2>"$PERR")" || prc=$?
  if [ "$prc" != 0 ]; then
    if [ "$APPLY" = 1 ]; then
      die "passwd -S $U_NAME failed (exit $prc; $(stderr_tail "$PERR")) — password state not measured; --apply stops (fail-closed)"
    fi
    warn "passwd -S $U_NAME failed (exit $prc; not root?) — password state not measured; --apply will stop here unless it can be read"
  else
    read -r _ pstate _ <<<"$pst"
    [ "$pstate" = L ] || die "user $U_NAME exists and its password is not locked (passwd -S: '$pst') — lock it (passwd -l $U_NAME), then run again"
    log "user $U_NAME: password locked (passwd -S: L), shell $shell"
  fi
else
  log "user $USER_NAME does not exist (created by step 2)"
  ! getent group "$USER_NAME" >/dev/null \
    || die "group $USER_NAME exists without the user $USER_NAME (left over?) — check and remove it (groupdel $USER_NAME), then run again"
fi

# ---- uid/gid: measured against every id in use on the host (header, T172p) ----------
IDSET="$RUN_DIR/ids-in-use-$USER_NAME.txt"
IDRANGES="$RUN_DIR/subid-ranges-$USER_NAME.txt"
# measure_ids — measures; a gap stops --apply, preview only warns.
measure_ids() {
  if [ "$USER_EXISTS" = 1 ]; then id_set_measure "$IDSET" "$IDRANGES" "$U_NAME" "$U_UID"
  else id_set_measure "$IDSET" "$IDRANGES" "" ""; fi
  id_set_summary "$IDSET" "$IDRANGES" | while IFS= read -r l; do log "$l"; done
  if [ -n "$IDSET_GAPS" ]; then
    [ "$APPLY" = 1 ] && die "ids in use not measured: $IDSET_GAPS — --apply stops (fail-closed; no user is created or kept with an unmeasured uid)"
    warn "ids in use not measured: $IDSET_GAPS — the value below is not final; --apply will stop here unless it can be measured"
  fi
  log "measured set: $IDSET, $IDRANGES"
}
measure_ids
if [ "$USER_EXISTS" = 1 ]; then
  clash="$(id_users "$U_UID" "$IDSET" "$IDRANGES"; [ "$U_GID" = "$U_UID" ] || id_users "$U_GID" "$IDSET" "$IDRANGES")"
  if [ -n "$clash" ]; then
    die "uid collision: user $U_NAME exists with uid $U_UID / gid $U_GID, and that id is also used by:
$(sed -n '1,20p' <<<"$clash" | sed 's/^/    /')
  Nothing was changed. Way out (DEPLOY_RUNBOOK §K.11 'uid çakışması'): if $U_NAME carries nothing yet (rehearsal user, or before the move), stop ITS units (systemctl stop user@$U_UID.service user-$U_UID.slice — never a uid-wide kill), loginctl disable-linger $U_NAME, userdel -r $U_NAME, then run this script again (it picks a free uid). If it already carries the stack, a new uid is a separately approved change (usermod --uid/--gid + chown), not done here."
  fi
  log "OK uid $U_UID / gid $U_GID of $U_NAME are used by nothing else (outside its own slice, passwd and group entry)"
else
  NEW_ID="$(id_choose "$IDSET" "$IDRANGES")"
  [ -n "$NEW_ID" ] || die "no free id in $NEW_ID_BASE..$NEW_ID_MAX"
  log "uid/gid for the new user $USER_NAME: $NEW_ID (rule: the smallest id >= $NEW_ID_BASE that no process, root Docker container, passwd/group entry or subordinate range uses; uid = gid)"
fi

# ---- steps ---------------------------------------------------------------------------
record() { printf '%s\n' "$*" >> "$CHANGES"; }

step_packages() {
  DEBIAN_FRONTEND=noninteractive NEEDRESTART_MODE=l apt-get update -q
  DEBIAN_FRONTEND=noninteractive NEEDRESTART_MODE=l apt-get install -y -q --no-upgrade --no-install-recommends "${MISSING_PKGS[@]}"
  record "packages ${MISSING_PKGS[*]}"
}
if [ "${#MISSING_PKGS[@]}" -gt 0 ]; then
  act "install ${MISSING_PKGS[*]} (no upgrade of anything installed, needrestart list-only)" \
      "apt-get remove ${MISSING_PKGS[*]}" step_packages
fi

step_user() {
  local clash
  # measured again right before: a container may have started since
  measure_ids
  clash="$(id_users "$NEW_ID" "$IDSET" "$IDRANGES")"
  [ -z "$clash" ] || die "uid $NEW_ID is in use now (since the first measurement): $clash — nothing created; run again"
  groupadd --gid "$NEW_ID" "$USER_NAME"
  record "group $USER_NAME $NEW_ID"
  useradd --create-home --shell /usr/sbin/nologin --uid "$NEW_ID" --gid "$NEW_ID" "$USER_NAME"
  record "user $USER_NAME $NEW_ID"
  load_user "$USER_NAME"
  [ "$U_UID" = "$NEW_ID" ] && [ "$U_GID" = "$NEW_ID" ] || die "user $USER_NAME has uid $U_UID / gid $U_GID, not $NEW_ID"
}
if [ "$USER_EXISTS" = 0 ]; then
  act "create user $USER_NAME with uid/gid $NEW_ID (locked password, nologin, no sudo, no SSH key)" \
      "userdel -r $USER_NAME (after 'loginctl disable-linger' and stopping user@$NEW_ID.service; removes the group $USER_NAME too — if useradd failed: groupdel $USER_NAME)" step_user
fi

step_subids() {
  local f start
  for f in "$ROOTLESS_SUBUID_FILE" "$ROOTLESS_SUBGID_FILE"; do
    if grep -qE "^($U_NAME|$U_UID):" "$f"; then
      log "range in $f already present (useradd allocates one): $(grep -E "^($U_NAME|$U_UID):" "$f")"
      continue
    fi
    start="$(next_free_subid_start "$ROOTLESS_SUBUID_FILE" "$ROOTLESS_SUBGID_FILE")"
    if [ "$f" = "$ROOTLESS_SUBUID_FILE" ]; then
      usermod --add-subuids "$start-$((start + 65535))" "$U_NAME"
    else
      usermod --add-subgids "$start-$((start + 65535))" "$U_NAME"
    fi
    record "subid $f $start-$((start + 65535))"
  done
  subid_check_no_overlap "$U_NAME" "$U_UID" "$ROOTLESS_SUBUID_FILE"
  subid_check_no_overlap "$U_NAME" "$U_UID" "$ROOTLESS_SUBGID_FILE"
}
if [ "$USER_EXISTS" = 1 ] && grep -qE "^($U_NAME|$U_UID):" "$ROOTLESS_SUBUID_FILE" && grep -qE "^($U_NAME|$U_UID):" "$ROOTLESS_SUBGID_FILE"; then
  subid_check_no_overlap "$U_NAME" "$U_UID" "$ROOTLESS_SUBUID_FILE"
  subid_check_no_overlap "$U_NAME" "$U_UID" "$ROOTLESS_SUBGID_FILE"
  log "subuid: $(subid_range "$U_NAME" "$U_UID" "$ROOTLESS_SUBUID_FILE") subgid: $(subid_range "$U_NAME" "$U_UID" "$ROOTLESS_SUBGID_FILE") (no overlap)"
else
  NEXT="$(next_free_subid_start "$ROOTLESS_SUBUID_FILE" "$ROOTLESS_SUBGID_FILE")"
  act "subordinate ids for $USER_NAME (useradd's own allocation if present, otherwise $NEXT-$((NEXT + 65535)))" \
      "usermod --del-subuids/--del-subgids <range> $USER_NAME (userdel removes them too)" step_subids
fi

step_memory_max() {
  systemctl set-property --runtime "user-$U_UID.slice" "MemoryMax=$MEMORY_MAX"
  record "memorymax user-$U_UID.slice"
  log "user-$U_UID.slice MemoryMax now: $(systemctl show -p MemoryMax --value "user-$U_UID.slice")"
}
if [ -n "$MEMORY_MAX" ]; then
  act "MemoryMax=$MEMORY_MAX on user-<uid>.slice (runtime only; dockerd and every container of $USER_NAME live in it)" \
      "rm -r /run/systemd/system.control/user-<uid>.slice.d && systemctl daemon-reload" step_memory_max
fi

# Named zz-…: Ubuntu's own user@.service.d/timeout.conf (TimeoutStopSec=5) is read
# before it, the last file wins.
STOP_DROPIN='[Service]
TimeoutStopSec=90'
step_stop_time() {
  local d="$ROOTLESS_SYSTEMD_DIR/user@$U_UID.service.d" t
  install -d -m 755 "$d"
  printf '%s\n' "$STOP_DROPIN" > "$d/zz-skinora-stop.conf"
  chmod 644 "$d/zz-skinora-stop.conf"
  record "stop-time $d/zz-skinora-stop.conf"
  systemctl daemon-reload
  t="$(systemctl show -p TimeoutStopUSec --value "user@$U_UID.service")"
  [ "$t" = "1min 30s" ] || die "user@$U_UID.service has TimeoutStopUSec '$t', not '1min 30s' — another drop-in wins (systemctl cat user@$U_UID.service)"
  log "OK user@$U_UID.service TimeoutStopUSec=$t"
}
if [ "$USER_EXISTS" = 1 ] && [ "$(cat "$ROOTLESS_SYSTEMD_DIR/user@$U_UID.service.d/zz-skinora-stop.conf" 2>/dev/null)" = "$STOP_DROPIN" ]; then
  log "stop time of user@$U_UID.service already set (zz-skinora-stop.conf)"
else
  act "TimeoutStopSec=90 on user@<uid>.service (zz-skinora-stop.conf; restarts nothing)" \
      "rm $ROOTLESS_SYSTEMD_DIR/user@<uid>.service.d/zz-skinora-stop.conf && systemctl daemon-reload" step_stop_time
fi

step_linger() {
  local i
  loginctl enable-linger "$U_NAME"
  record "linger $U_NAME"
  for i in $(seq 1 30); do
    [ -S "$U_RUNTIME/bus" ] && break
    sleep 1
  done
  [ -S "$U_RUNTIME/bus" ] || die "the user manager of $U_NAME did not start ($U_RUNTIME/bus missing after 30 s)"
  log "user manager up: $U_RUNTIME (waited ${i}s)"
}
if [ ! -e "/var/lib/systemd/linger/$USER_NAME" ]; then
  act "loginctl enable-linger $USER_NAME (user@<uid>.service starts at boot)" \
      "loginctl disable-linger $USER_NAME && systemctl stop user@<uid>.service" step_linger
else
  log "linger already enabled for $USER_NAME"
fi

DAEMON_JSON='{
  "log-driver": "json-file",
  "log-opts": { "max-size": "10m", "max-file": "5" }
}'
DROPIN='[Service]
Environment=DOCKERD_ROOTLESS_ROOTLESSKIT_NET=slirp4netns
Environment=DOCKERD_ROOTLESS_ROOTLESSKIT_PORT_DRIVER=builtin
Environment=DOCKERD_ROOTLESS_ROOTLESSKIT_DISABLE_HOST_LOOPBACK=true'

step_daemon_config() {
  local tmp
  install -d -o "$U_UID" -g "$U_GID" -m 700 "$U_HOME/.config" "$U_HOME/.config/docker" \
    "$U_HOME/.config/systemd" "$U_HOME/.config/systemd/user" "$U_HOME/.config/systemd/user/docker.service.d"
  tmp="$(mktemp)"
  printf '%s\n' "$DAEMON_JSON" > "$tmp"
  install -o "$U_UID" -g "$U_GID" -m 644 "$tmp" "$U_HOME/.config/docker/daemon.json"
  printf '%s\n' "$DROPIN" > "$tmp"
  install -o "$U_UID" -g "$U_GID" -m 644 "$tmp" "$U_HOME/.config/systemd/user/docker.service.d/10-skinora.conf"
  rm -f "$tmp"
  record "daemon-config $U_HOME/.config/docker/daemon.json $U_HOME/.config/systemd/user/docker.service.d/10-skinora.conf"
}
log "root daemon log settings (for comparison): $(tr -d '\n ' < /etc/docker/daemon.json 2>/dev/null || echo 'no /etc/docker/daemon.json')"
act "write ~$USER_NAME/.config/docker/daemon.json (json-file 10m x 5, as DEPLOY_RUNBOOK §K.10) and the docker.service drop-in (slirp4netns, builtin ports, host loopback off)" \
    "rm ~$USER_NAME/.config/docker/daemon.json ~$USER_NAME/.config/systemd/user/docker.service.d/10-skinora.conf" step_daemon_config

step_setuptool() {
  as_user "$SETUPTOOL" install
  as_user systemctl --user daemon-reload
  as_user systemctl --user enable docker
  as_user systemctl --user restart docker
  record "setuptool $U_NAME"
}
daemon_ok=0
if [ "$USER_EXISTS" = 1 ] && [ -S "$U_RUNTIME/docker.sock" ] && is_rootless_daemon user; then daemon_ok=1; fi
if [ "$daemon_ok" = 0 ]; then
  act "dockerd-rootless-setuptool.sh install as $USER_NAME, enable + start its docker.service" \
      "as $USER_NAME: dockerd-rootless-setuptool.sh uninstall; then (rehearsal only) rootlesskit rm -rf ~/.local/share/docker" step_setuptool
else
  log "rootless daemon of $USER_NAME already running"
fi

# ---- criterion ------------------------------------------------------------------------
if [ "$APPLY" = 1 ] || [ "$daemon_ok" = 1 ]; then
  load_user "$USER_NAME"
  is_rootless_daemon user || die "docker info of $U_NAME does not report name=rootless"
  log "OK docker info security options: $(dk user info --format '{{json .SecurityOptions}}')"
  log "docker.service (user): $(as_user systemctl --user is-enabled docker) / $(as_user systemctl --user is-active docker)"
  rk_args="$(pgrep -a -u "$U_UID" -x rootlesskit | head -n 1 || true)"
  log "rootlesskit: $rk_args"
  for want in --net=slirp4netns --port-driver=builtin --disable-host-loopback; do
    [[ "$rk_args" == *"$want"* ]] || die "rootlesskit runs without $want"
  done
  log "OK network: slirp4netns, builtin port driver, host loopback disabled"
else
  log "PREVIEW: criterion (docker info → name=rootless) is measured after --apply"
fi
log "done"
