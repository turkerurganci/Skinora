#!/usr/bin/env bash
# =============================================================================
# T172o (2e, 3) — measurements before and after the move (DEPLOY_RUNBOOK §K.11).
# READ ONLY: changes nothing, so it has no --apply.
#
#   sudo scripts/rootless/50-verify.sh --side root --stage before --db-only --run-id <id>
#   sudo scripts/rootless/50-verify.sh --side user --user skinora --stage after --db-only --run-id <id>
#   sudo scripts/rootless/50-verify.sh --side user --user skinora --stage after --network \
#        [--tailscale-ip <100.x>] --run-id <id>
#   rehearsal: --database Skinora_restored --as-of <restore point, UTC> (see 70-prova.sh)
#   rollback (2f): --phase rollback — its own pair in verify-rollback/ (before =
#   the rootless stack: first up (alert list), then only the database; after =
#   back on the root daemon: only the database, then the stack)
#
# Database (always): DBCC CHECKDB clean; the money tables' row counts, newest
#   CreatedAt and newest UpdatedAt (lib.sh MONEY_TABLES). With --db-only (ONLY
#   the database running, nothing writes): verify/money-<stage>.tsv, and at
#   --stage after compared with money-before.tsv (db.money.equal). Without
#   --db-only the stack runs and the backend writes on start (restart recovery:
#   AuditLogs TIMEOUT_AUTO_EXTENDED, active transactions' deadlines), so that
#   snapshot is only written (money-<stage>-stack-<time>.tsv), never compared.
# Stack (without --db-only): every service of `compose config --services` (same
#   files and profiles as `up -d`) has a container, each up/healthy (one-shots
#   exited 0); an empty or failed list is never PASS;
#   /api/health 200 and /nginx-health "ok" on 127.0.0.1:8090, Grafana's firing
#   alert list (verify/alerts-<stage>.txt; after: no alert that was not firing
#   before), the cloudflared address nginx trusts (172.30.161.250) unchanged,
#   all three published ports (8090, 3011, 3012) on 127.0.0.1 and nowhere else.
# Lists and query results are read from stdout only; the stderr of each measured
# command (compose's warnings, e.g. a variable missing from .env.trial) goes to
# verify/<name>-<stage>-<side>.err and into the log.
#   --side user also: the daemon is rootless; the root daemon is inactive and
#   not enabled; NO process of any project container runs as host uid 0.
# --network: from inside a container an outside name resolves and answers;
#   the host's 127.0.0.1 ports (slirp4netns 10.0.2.2) and the bridge gateway do
#   not answer on 8090; --tailscale-ip: no connection at all to the VPS's
#   Tailscale address (curl 000; any HTTP answer fails). Stricter than the
#   control center's G3, which also accepts a refused request (DEPLOY_RUNBOOK §K.11).
# Exit 0 only when every check is PASS; the table is in verify/result-*.txt.
# =============================================================================
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=scripts/rootless/lib.sh
. "$HERE/lib.sh"

SIDE="" USER_NAME="" RUN_ID="" STAGE="" DB_ONLY=0 NETWORK=0 DB_NAME="Skinora" AS_OF="" TS_IP="" SKIP_CHECKDB=0 PHASE=forward
DEPLOY_DIR="$ROOTLESS_DEFAULT_DEPLOY_DIR" PROFILES="$ROOTLESS_DEFAULT_PROFILES"
while [ $# -gt 0 ]; do
  case "$1" in
    --side) SIDE="${2:-}"; shift 2 ;;
    --user) USER_NAME="${2:-}"; shift 2 ;;
    --run-id) RUN_ID="${2:-}"; shift 2 ;;
    --stage) STAGE="${2:-}"; shift 2 ;;
    --phase) PHASE="${2:-}"; shift 2 ;;
    --db-only) DB_ONLY=1; shift ;;
    --network) NETWORK=1; shift ;;
    --skip-checkdb) SKIP_CHECKDB=1; shift ;;
    --database) DB_NAME="${2:-}"; shift 2 ;;
    --as-of) AS_OF="${2:-}"; shift 2 ;;
    --tailscale-ip) TS_IP="${2:-}"; shift 2 ;;
    --deploy-dir) DEPLOY_DIR="${2:-}"; shift 2 ;;
    --profiles) PROFILES="${2:-}"; shift 2 ;;
    --apply) die "50-verify.sh is read only and takes no --apply" ;;
    -h|--help) sed -n '3,13p' "${BASH_SOURCE[0]}"; exit 2 ;;
    *) die "unknown argument: $1" ;;
  esac
done
validate_side "$SIDE"
validate_run_id "$RUN_ID"
case "$STAGE" in before|after) ;; *) die "--stage must be 'before' or 'after' (got '$STAGE')" ;; esac
case "$PHASE" in forward|rollback) ;; *) die "--phase must be 'forward' or 'rollback' (got '$PHASE')" ;; esac
[[ "$DB_NAME" =~ ^[A-Za-z][A-Za-z0-9_]{0,63}$ ]] || die "--database must be a plain name (got '$DB_NAME')"
[ -z "$TS_IP" ] || [[ "$TS_IP" =~ ^100\.([0-9]{1,3}\.){2}[0-9]{1,3}$ ]] || die "--tailscale-ip must be a 100.x.y.z address"
[ -z "$TS_IP" ] || [ "$NETWORK" = 1 ] || die "--tailscale-ip needs --network"
[[ "$PROFILES" =~ ^[a-z\ ]*$ ]] || die "--profiles takes lower-case profile names separated by spaces"
# Only the rehearsal's "before" count of the LIVE database skips CHECKDB (no
# extra load on the live server; the live database is not what is checked).
[ "$SKIP_CHECKDB" = 0 ] || { [ "$STAGE" = before ] && [ "$SIDE" = root ] && [ -n "$AS_OF" ]; } \
  || die "--skip-checkdb is only for the rehearsal's live count (--side root --stage before --as-of)"
if [ "$SIDE" = user ]; then
  validate_user "$USER_NAME"
  validate_deploy_dir "$USER_NAME" "$DEPLOY_DIR"
else
  [ -z "$USER_NAME" ] || [ "$USER_NAME" = skinora ] || die "--side root uses the live deployment; --user $USER_NAME makes no sense there"
  [ "${DEPLOY_DIR%/}" = "$ROOTLESS_DEFAULT_DEPLOY_DIR" ] || die "--side root works on $ROOTLESS_DEFAULT_DEPLOY_DIR only"
fi
RUN_DIR="$(run_dir_of "$RUN_ID")"
# The rollback (2f) has its own before/after pair: "before" = the rootless
# stack (its alert list while still up, rollback step 1), "after" = root daemon.
if [ "$PHASE" = rollback ]; then VDIR="$RUN_DIR/verify-rollback"; else VDIR="$RUN_DIR/verify"; fi
start_log "$RUN_DIR"
umask 077
mkdir -p "$VDIR"
chmod 700 "$VDIR"
# (a plain `$([ ... ] && echo)` would end the script under set -e when false)
SUFFIX=""
if [ "$DB_ONLY" = 1 ]; then SUFFIX="$SUFFIX-db"; fi
if [ "$NETWORK" = 1 ]; then SUFFIX="$SUFFIX-net"; fi
RESULT="$VDIR/result-$STAGE-$SIDE$SUFFIX.txt"
: > "$RESULT"
# stderr of a measured command: its own file next to the result, and the log
# (lib.sh log_stderr; validation round 3, S4-1)
err_file() { printf '%s/%s-%s-%s%s.err' "$VDIR" "$1" "$STAGE" "$SIDE" "$SUFFIX"; }
[ "$SIDE" = user ] && load_user "$USER_NAME"

FAILS=0
check() { # check <name> PASS|FAIL|UNMEASURED <detail>
  printf '%-34s %-10s %s\n' "$1" "$2" "$3" | tee -a "$RESULT"
  [ "$2" = PASS ] || FAILS=$((FAILS + 1))
}
C() { compose "$SIDE" "$DEPLOY_DIR" "$PROFILES" "$@"; }

# ---- database ----------------------------------------------------------------------------------
# (stdout only is the result: sqlcmd prints CHECKDB's messages there; compose's
# warnings on stderr go to their own file — S4-1)
if [ "$SKIP_CHECKDB" = 1 ]; then
  log "db.checkdb skipped (rehearsal: live database, count only)"
else
  ERR="$(err_file checkdb)" rc=0
  out="$(db_query "$SIDE" "$DEPLOY_DIR" "$PROFILES" "$DB_NAME" "DBCC CHECKDB ([$DB_NAME]) WITH NO_INFOMSGS, ALL_ERRORMSGS" 2>"$ERR")" || rc=$?
  log_stderr "$ERR" "DBCC CHECKDB"
  if [ "$rc" != 0 ]; then
    check "db.checkdb" FAIL "sqlcmd failed (exit $rc): $(printf '%s' "$out" | head -c 300 | tr '\n' ' ') — $(stderr_tail "$ERR")"
  elif [ -z "$(printf '%s' "$out" | tr -d '[:space:]')" ]; then check "db.checkdb" PASS "$DB_NAME clean"
  else check "db.checkdb" FAIL "$(printf '%s' "$out" | head -c 400)"; fi
fi

# Equality is the --db-only pair's job: only then is nothing writing. With the
# stack running the backend's restart recovery (RestartRecoveryService) writes an
# AuditLogs row (TIMEOUT_AUTO_EXTENDED) after any outage above its threshold and
# moves the deadlines of active transactions (UpdatedAt) — a difference there is
# expected, so that snapshot is only written down, never compared (validation
# round 1, S1-1). It never takes the money-before/after.tsv names.
if [ "$DB_ONLY" = 1 ]; then
  MONEY="$VDIR/money-$STAGE.tsv"
  if [ "$STAGE" = after ] && [ -e "$MONEY" ]; then MONEY="$VDIR/money-$STAGE-$(date -u +%H%M%S).tsv"; fi
else
  MONEY="$VDIR/money-$STAGE-stack-$(date -u +%H%M%S).tsv"
fi
ERR="$(err_file money)" rc=0
db_query "$SIDE" "$DEPLOY_DIR" "$PROFILES" "$DB_NAME" "$(money_snapshot_sql "$AS_OF")" > "$MONEY.part" 2>"$ERR" || rc=$?
log_stderr "$ERR" "the money query"
if [ "$rc" = 0 ]; then
  mv "$MONEY.part" "$MONEY"
  n="$(grep -c '|' "$MONEY" || true)"
  if [ "$n" = "${#MONEY_TABLES[@]}" ]; then
    if [ "$DB_ONLY" = 1 ]; then check "db.money.snapshot" PASS "$n tables → $MONEY${AS_OF:+ (as of $AS_OF)}"
    else check "db.money.snapshot" PASS "$n tables → $MONEY (snapshot only: stack running, equality is the --db-only pair)"; fi
  else check "db.money.snapshot" FAIL "$n lines for ${#MONEY_TABLES[@]} tables (see $MONEY)"; fi
  if [ "$DB_ONLY" = 0 ] && [ -f "$VDIR/money-before.tsv" ]; then
    # Information only (expected: AuditLogs, Transactions' UpdatedAt, new rows).
    d="$(diff "$VDIR/money-before.tsv" "$MONEY" || true)"
    d="$(grep -E '^[<>]' <<<"$d" || true)"
    if [ -n "$d" ]; then log "INFO (not a check) stack-running snapshot vs money-before.tsv:"; sed -n '1,12p' <<<"$d" | sed 's/^/    /'
    else log "INFO (not a check) stack-running snapshot equals money-before.tsv"; fi
  fi
  if [ "$STAGE" = after ] && [ "$DB_ONLY" = 1 ]; then
    if [ -f "$VDIR/money-before.tsv" ]; then
      if cmp -s "$VDIR/money-before.tsv" "$MONEY"; then check "db.money.equal" PASS "row counts and newest timestamps equal before/after"
      else
        check "db.money.equal" FAIL "differs: $(diff "$VDIR/money-before.tsv" "$MONEY" | grep -E '^[<>]' | head -n 6 | tr '\n' ' ')"
      fi
    else
      check "db.money.equal" UNMEASURED "no $VDIR/money-before.tsv (run --stage before first)"
    fi
  fi
else
  check "db.money.snapshot" FAIL "query failed (exit $rc): $(head -c 300 "$MONEY.part" | tr '\n' ' ') — $(stderr_tail "$ERR")"
fi

# ---- stack -----------------------------------------------------------------------------------------
if [ "$DB_ONLY" = 0 ]; then
  # Expected services: compose's own list for the same files and profiles that
  # `up -d` uses (`config --services`), not a copy kept here. An empty or failed
  # list, a failed `docker ps` or no container is never PASS (round 2, S4-4).
  # The lists are stdout only; stderr (compose's warnings) has its own file (S4-1).
  rc=0 crc=0 expected="" cids=""
  CERR="$(err_file compose-config)" PERR="$(err_file docker-ps)" IERR="$(err_file docker-inspect)"
  expected="$(C config --services 2>"$CERR")" || rc=$?
  log_stderr "$CERR" "compose config --services"
  cids="$(dk "$SIDE" ps -aq --filter "label=com.docker.compose.project=$ROOTLESS_PROJECT" 2>"$PERR")" || crc=$?
  log_stderr "$PERR" "docker ps"
  if [ "$rc" != 0 ]; then
    check "stack.containers" FAIL "compose config --services failed (exit $rc)${expected:+: ${expected:0:200}} — $(stderr_tail "$CERR")"
  elif [ -z "$(tr -d '[:space:]' <<<"$expected")" ]; then
    check "stack.containers" UNMEASURED "compose config --services listed no service"
  elif [ "$crc" != 0 ]; then
    check "stack.containers" FAIL "docker ps failed (exit $crc)${cids:+: ${cids:0:200}} — $(stderr_tail "$PERR")"
  elif [ -z "$(tr -d '[:space:]' <<<"$cids")" ]; then
    check "stack.containers" FAIL "no $ROOTLESS_PROJECT container (expected: $(tr '\n' ' ' <<<"$expected"))"
  else
    bad="" seen=" " missing="" extra="" nexp=0
    : > "$IERR"
    while IFS= read -r c; do
      [ -n "$c" ] || continue
      line="" irc=0
      line="$(dk "$SIDE" inspect -f '{{index .Config.Labels "com.docker.compose.service"}} {{.State.Status}} {{.State.ExitCode}} {{if .State.Health}}{{.State.Health.Status}}{{else}}-{{end}}' "$c" 2>>"$IERR")" || irc=$?
      if [ "$irc" != 0 ] || [ -z "$line" ]; then bad="$bad $c=inspect-failed"; continue; fi
      read -r svc st code health <<<"$line"
      seen="$seen$svc "
      case "$svc" in
        skinora-grafana-provisioning|skinora-tunnel-preflight)
          [ "$st" = exited ] && [ "$code" = 0 ] || bad="$bad $svc=$st/$code" ;;
        *)
          [ "$st" = running ] && { [ "$health" = healthy ] || [ "$health" = - ]; } || bad="$bad $svc=$st/$health" ;;
      esac
    done <<<"$cids"
    log_stderr "$IERR" "docker inspect (containers)"
    while IFS= read -r s; do
      [ -n "$s" ] || continue
      nexp=$((nexp + 1))
      case "$seen" in *" $s "*) ;; *) missing="$missing $s" ;; esac
    done <<<"$expected"
    for s in $seen; do
      grep -qxF -- "$s" <<<"$expected" || extra="$extra $s"
    done
    # A project container compose does not list (e.g. the §K.9 Steam overlay) is
    # still checked above; it is only named here.
    [ -z "$extra" ] || log "INFO (not a check) project container(s) of a service compose config does not list:$extra"
    if [ -n "$missing" ]; then check "stack.containers" FAIL "no container for:$missing${bad:+ — also:$bad}"
    elif [ -n "$bad" ]; then check "stack.containers" FAIL "$bad"
    else check "stack.containers" PASS "$nexp/$nexp services of compose config --services up/healthy, one-shots exited 0"; fi
  fi

  code="$(curl -sS -o /dev/null -w '%{http_code}' --max-time 15 http://127.0.0.1:8090/api/health 2>/dev/null || true)"
  if [ "$code" = 200 ]; then check "stack.health" PASS "/api/health 200"
  else check "stack.health" FAIL "/api/health '$code'"; fi
  body="$(curl -sS --max-time 15 http://127.0.0.1:8090/nginx-health 2>/dev/null || true)"
  if [ "$(printf '%s' "$body" | tr -d '[:space:]')" = ok ]; then check "stack.edge" PASS "/nginx-health ok"
  else check "stack.edge" FAIL "/nginx-health '$body'"; fi

  ALERTS="$VDIR/alerts-$STAGE.txt"
  # The Grafana password is read inside the Grafana container from its own
  # secret file and given to curl on stdin (-K -) — never on a command line.
  # shellcheck disable=SC2016 # expanded inside the container
  # An answer that is not the Prometheus-style alert list ({"status":"success",
  # "data":{"alerts":[…]}}) — empty, an HTML page — is not "no alerts" (S4-4).
  if raw="$(C exec -T skinora-grafana sh -c 'printf "user = \"%s:%s\"\n" "${GF_SECURITY_ADMIN_USER:-admin}" "$(cat /run/secrets/grafana_admin_password)" | curl -sS -f --max-time 20 -K - http://127.0.0.1:3000/api/prometheus/grafana/api/v1/alerts' 2>/dev/null)" \
     && [[ "$raw" =~ \"status\"[[:space:]]*:[[:space:]]*\"success\" ]] && [[ "$raw" =~ \"alerts\"[[:space:]]*: ]]; then
    printf '%s' "$raw" | tr -d '\n' | sed 's/{"labels":/\n&/g' \
      | sed -n 's/.*"alertname":"\([^"]*\)".*"state":"\([^"]*\)".*/\1 \2/p' | LC_ALL=C sort -u > "$ALERTS"
    check "stack.alerts.read" PASS "$(wc -l < "$ALERTS") active alert(s) → $ALERTS"
    if [ "$STAGE" = after ]; then
      # Rollback: "before" is taken in rollback step 1 with the rootless stack
      # still up (§K.11; round 2, S1-1) — its firing alerts are not "new" here.
      if [ -f "$VDIR/alerts-before.txt" ]; then
        new="$(LC_ALL=C comm -13 "$VDIR/alerts-before.txt" "$ALERTS" | tr '\n' ';')"
        if [ -z "$new" ]; then check "stack.alerts.no-new" PASS "no alert that was not active before"
        else check "stack.alerts.no-new" FAIL "new: $new (wait for the stack to settle and re-run; read each in Grafana Alerting)"; fi
      else
        check "stack.alerts.no-new" UNMEASURED "no $VDIR/alerts-before.txt — run --stage before with the stack up first (rollback: step 1, before the stop)"
      fi
    fi
  elif [ -n "${raw:-}" ]; then
    check "stack.alerts.read" UNMEASURED "Grafana's answer is not an alert list ('${raw:0:120}') — read Alerting → Firing by hand (§P.4)"
  else
    check "stack.alerts.read" UNMEASURED "could not read Grafana's alert list — read Alerting → Firing by hand (§P.4)"
  fi

  # (no `| head` in the assignment: a failing compose must write its result line)
  rc=0
  cf="$(C ps -q skinora-cloudflared 2>/dev/null)" || rc=$?
  if [ "$rc" != 0 ]; then
    check "stack.realip-chain" FAIL "compose ps skinora-cloudflared failed (exit $rc)"
    cf="-"
  fi
  cf="${cf%%$'\n'*}"
  if [ "$cf" = - ]; then
    :
  elif [ -n "$cf" ]; then
    # (a failing inspect writes its result line; it used to end the script under
    # set -e with no line at all — validation round 3, S4-5)
    ip="" irc=0 RERR="$(err_file realip-inspect)"
    ip="$(dk "$SIDE" inspect -f '{{range .NetworkSettings.Networks}}{{.IPAddress}}{{end}}' "$cf" 2>"$RERR")" || { irc=$?; ip=""; }
    log_stderr "$RERR" "docker inspect (cloudflared)"
    if [ "$irc" != 0 ]; then
      check "stack.realip-chain" FAIL "docker inspect of the cloudflared container failed (exit $irc) — $(stderr_tail "$RERR")"
    elif grep -q 'set_real_ip_from 172.30.161.250;' "$DEPLOY_DIR/nginx/nginx.conf" && [ "$ip" = 172.30.161.250 ]; then
      check "stack.realip-chain" PASS "cloudflared 172.30.161.250 = nginx set_real_ip_from"
    else
      check "stack.realip-chain" FAIL "cloudflared '$ip' / nginx.conf set_real_ip_from"
    fi
  else
    check "stack.realip-chain" UNMEASURED "no cloudflared container"
  fi

  # All three published ports on 127.0.0.1 and none of them anywhere else
  # (one of three was enough before — validation round 3, S4-4).
  listen="$(ss -ltnH 2>/dev/null | awk '{print $4}' | grep -E ':(8090|3011|3012)$' | sort -u | tr '\n' ' ' || true)"
  pmissing="" pother=""
  for p in 8090 3011 3012; do
    case " $listen " in *" 127.0.0.1:$p "*) ;; *) pmissing="$pmissing 127.0.0.1:$p" ;; esac
  done
  for a in $listen; do
    case "$a" in 127.0.0.1:*) ;; *) pother="$pother $a" ;; esac
  done
  if [ -z "$pmissing" ] && [ -z "$pother" ]; then
    check "stack.ports" PASS "$listen"
  else
    check "stack.ports" FAIL "${pmissing:+not listening:$pmissing; }${pother:+not on 127.0.0.1:$pother; }listening: '${listen:-none}' (want 127.0.0.1:8090/3011/3012 only)"
  fi

  if [ "$SIDE" = user ]; then
    if is_rootless_daemon user; then check "daemon.rootless" PASS "$(dk user info --format '{{json .SecurityOptions}}')"
    else check "daemon.rootless" FAIL "docker info of $U_NAME has no name=rootless"; fi
    active="$(systemctl is-active docker.service docker.socket 2>/dev/null | tr '\n' ' ' || true)"
    enabled="$(systemctl is-enabled docker.service docker.socket 2>/dev/null | tr '\n' ' ' || true)"
    # one word per unit from each, or it was not measured (S4-4: silence is not "off")
    if [ "$(wc -w <<<"$active")" != 2 ] || [ "$(wc -w <<<"$enabled")" != 2 ]; then
      check "daemon.root-off" UNMEASURED "systemctl did not answer for both units: active='$active' enabled='$enabled'"
    elif ! grep -qE '(^| )active' <<<"$active" && ! grep -qE '(^| )(enabled|static)' <<<"$enabled"; then
      check "daemon.root-off" PASS "root docker: active='$active' enabled='$enabled'"
    else
      check "daemon.root-off" FAIL "root docker: active='$active' enabled='$enabled'"
    fi
    pids="" nopid=""
    for c in $(dk user ps -q --filter "label=com.docker.compose.project=$ROOTLESS_PROJECT"); do
      pid="$(dk user inspect -f '{{.State.Pid}}' "$c" 2>/dev/null || true)"
      if is_uint "$pid" && [ "$pid" -gt 0 ]; then pids="$pids $pid"; else nopid="$nopid $c"; fi
      log "docker top $c (namespace view):"
      dk user top "$c" -eo user,pid,comm 2>/dev/null | sed 's/^/    /' || true
    done
    # (ps read whole first: a failing ps must write its result line, not end the
    # script silently under pipefail — S4-4)
    psout="" psrc=0
    psout="$(ps -e -o pid=,ppid=,ruid=,euid=,comm=)" || psrc=$?
    report="$(awk -v roots="$pids" '
      BEGIN { n = split(roots, r, " "); for (i = 1; i <= n; i++) keep[r[i]] = 1 }
      { pid[NR] = $1; par[$1] = $2; ru[$1] = $3; eu[$1] = $4; cm[$1] = $5 }
      END {
        do { changed = 0
             for (i = 1; i <= NR; i++) { p = pid[i]; if (!(p in keep) && (par[p] in keep)) { keep[p] = 1; changed = 1 } }
        } while (changed)
        for (p in keep) if (p in ru) { cnt++; if (ru[p] == 0 || eu[p] == 0) bad = bad " " p "/" cm[p] }
        printf "%d|%s\n", cnt, bad
      }' <<<"$psout")"
    cnt="${report%%|*}" rootp="${report#*|}"
    if [ "$psrc" != 0 ]; then check "proc.no-host-root" FAIL "ps failed (exit $psrc) — not measured"
    elif [ -n "$nopid" ]; then check "proc.no-host-root" FAIL "no pid for running container(s):$nopid — not measured"
    elif [ -z "$pids" ]; then check "proc.no-host-root" UNMEASURED "no running container pid"
    elif [ -n "$rootp" ]; then check "proc.no-host-root" FAIL "host uid 0:$rootp"
    else check "proc.no-host-root" PASS "$cnt processes in $(wc -w <<<"$pids") containers, none host uid 0"; fi
  fi
fi

# ---- network (3) --------------------------------------------------------------------------------------
if [ "$NETWORK" = 1 ]; then
  # skinora-heartbeat (curl image) is outbound-only and holds no money key.
  hb() { C exec -T skinora-heartbeat curl -sS -o /dev/null -w '%{http_code}' --max-time "$@" 2>/dev/null || true; }
  code="$(hb 15 https://api.telegram.org/)"
  case "$code" in 000|'') check "net.outside-name" FAIL "api.telegram.org from a container: '$code'" ;;
                  *) check "net.outside-name" PASS "api.telegram.org from a container: HTTP $code" ;; esac
  code="$(hb 5 http://10.0.2.2:8090/nginx-health)"
  if [ "$code" = 000 ]; then check "net.host-loopback-closed" PASS "10.0.2.2:8090 unreachable"
  else check "net.host-loopback-closed" FAIL "10.0.2.2:8090 answered '$code'"; fi
  gw="$(dk "$SIDE" network inspect -f '{{(index .IPAM.Config 0).Gateway}}' "${ROOTLESS_PROJECT}_skinora-network" 2>/dev/null || true)"
  if [ -n "$gw" ]; then
    code="$(hb 5 "http://$gw:8090/nginx-health")"
    if [ "$code" = 000 ]; then check "net.gateway-8090-closed" PASS "$gw:8090 unreachable"
    else check "net.gateway-8090-closed" FAIL "$gw:8090 answered '$code'"; fi
  else
    check "net.gateway-8090-closed" UNMEASURED "no gateway on ${ROOTLESS_PROJECT}_skinora-network"
  fi
  if [ -n "$TS_IP" ]; then
    code="$(C exec -T skinora-heartbeat curl -sS -k -o /dev/null -w '%{http_code}' --max-time 8 "https://$TS_IP/" 2>/dev/null || true)"
    # Only "no connection" (curl's 000) passes: any HTTP answer, 401/403/5xx
    # included, means the address is reachable from a container (S4-8). Kept
    # stricter than G3 on purpose (round 2, S4-2): the control center rejects
    # skinora's traffic to the Tailscale range on the host, so 000 is expected.
    if [ "$code" = 000 ]; then check "net.tailscale-panel" PASS "https://<tailscale-ip>/ → 000 (no connection)"
    else check "net.tailscale-panel" FAIL "https://<tailscale-ip>/ answered '$code' (only 000, no connection, passes)"; fi
  fi
fi

log "result: $RESULT"
[ "$FAILS" = 0 ] || die "$FAILS check(s) not PASS — see $RESULT"
log "ALL PASS"
