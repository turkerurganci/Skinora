#!/bin/bash
# =============================================================================
# Skinora — SQL Server entrypoint guard (T171b, DEFERRED_BACKLOG
# ThirdPartyCredentialsInPlainEnv, DEPLOY_RUNBOOK §L.9).
#
# The sa password is the Docker secret mssql_sa_password, mounted at
# /run/secrets/mssql_sa_password. SQL Server reads it ITSELF through
# MSSQL_SA_PASSWORD_FILE (measured on mcr.microsoft.com/mssql/server:2022-latest,
# digest sha256:2dca9ee5…, 2026-10-24: the file's password logs in, a trailing
# newline is dropped). The password therefore never sits in the container's
# environment — `docker inspect` shows only the path.
#
# Why a guard in front of it: SQL Server does NOT stop when that file is
# missing or unreadable — measured: a directory at the path (what Docker
# creates for a missing source file) and no password at all both start a
# server. On an EMPTY data volume that is worse than a crash: the server
# initialises master with a password nobody knows, and a fixed file later
# changes nothing (the sa password is only applied on first initialisation)
# — the volume has to be wiped. So the file is checked first, fail-closed:
#
#   CREDENTIAL_IN_ENV      MSSQL_SA_PASSWORD / SA_PASSWORD set as a variable
#   CREDENTIAL_MISSING     no MSSQL_SA_PASSWORD_FILE, no file, or a blank one
#   CREDENTIAL_UNREADABLE  the path exists but is not a readable file
#   CREDENTIAL_INVALID     more than one line, a CR anywhere but in the one
#                          trailing line ending, or surrounding blanks — the
#                          backend trims blanks, SQL Server may not (measured:
#                          SQL Server drops a trailing LF or CRLF — Git Bash's
#                          openssl writes CRLF on Windows — and that is all
#                          this script allows too)
#   CREDENTIAL_WEAK        the password breaks SQL Server's sa password policy
#                          (8-128 characters, three of: upper case, lower case,
#                          digit, symbol). Measured: on an EMPTY volume SQL
#                          Server exits 255 with "not complex enough" — a
#                          `openssl rand -hex` value (lower case + digits only)
#                          never passes. Refused here first, with a code word.
#
# The value is never printed. Then sqlservr replaces this shell (exec) and is
# PID 1 of the container, so it gets the stop signal itself. The image's own
# launch_sqlservr.sh is NOT used: it runs sqlservr as a child of a bash that is
# PID 1 and forwards no signal, so `docker stop` / a compose recreate always
# ended in SIGKILL (measured 2026-12-29, image digest sha256:aa8b3d8c…: exit 137
# after the full 60 s, then a crash recovery). `init: true` would not help: tini
# signals that same bash. What the skipped script does besides: it prints which
# user it runs as (permissions_check.sh) and creates a database / runs setup
# scripts on an empty volume when MSSQL_DB or /mssql-server-setup-scripts.d is
# there — this stack uses neither (the backend migrates its own database).
# Test on the real image: mssql-graceful-stop.test.mjs.
#
#   mssql-entrypoint.sh /opt/mssql/bin/sqlservr   the container's start
#   mssql-entrypoint.sh --healthcheck             compose healthcheck: SELECT 1
#                                                 as sa, the password handed to
#                                                 sqlcmd through SQLCMDPASSWORD
#                                                 (environment), never argv
#   mssql-entrypoint.sh --check                   the file checks only (tests)
# =============================================================================
set -euo pipefail

SQLCMD="${SQLCMD:-/opt/mssql-tools18/bin/sqlcmd}"
# The one-shot read probe below (a seam for the test, which needs a file that
# passes -f / -r and still cannot be read).
READ_PROBE="${MSSQL_READ_PROBE:-cat}"

fail() {
  printf '%s: %s\n' "$1" "$2" >&2
  exit 1
}

# Prints the password (stdout, for the caller to capture) after the checks.
read_password() {
  if [ -n "${MSSQL_SA_PASSWORD:-}" ] || [ -n "${SA_PASSWORD:-}" ]; then
    fail CREDENTIAL_IN_ENV "MSSQL_SA_PASSWORD / SA_PASSWORD is set as an environment variable - the sa password is read only from its Docker secret file (MSSQL_SA_PASSWORD_FILE); remove the variable (DEPLOY_RUNBOOK L.9)"
  fi
  local file="${MSSQL_SA_PASSWORD_FILE:-}"
  [ -n "$file" ] || fail CREDENTIAL_MISSING "MSSQL_SA_PASSWORD_FILE is not set - mount the mssql_sa_password secret (secrets/README.md)"
  if [ -e "$file" ] && { [ ! -f "$file" ] || [ ! -r "$file" ]; }; then
    fail CREDENTIAL_UNREADABLE "$file exists but is not a readable file - create the mssql_sa_password secret file (secrets/README.md) and remove the directory Docker made in its place"
  fi
  [ -f "$file" ] || fail CREDENTIAL_MISSING "$file does not exist - create the mssql_sa_password secret file (secrets/README.md)"
  # Docker Desktop, missing source file, `compose run`: the mount point passes
  # -f yet every read fails with an I/O error (measured, T171b) — so read once.
  "$READ_PROBE" "$file" >/dev/null 2>&1 || fail CREDENTIAL_UNREADABLE "$file cannot be read - create the mssql_sa_password secret file (secrets/README.md) and remove what Docker made in its place"
  local value crs last
  # CRs are counted on the raw bytes (some shells — MSYS — drop them from
  # $(...)). One CR is allowed: the one of a trailing CRLF (SQL Server drops
  # it as well — measured). Any other is refused.
  crs="$(tr -cd '\r' <"$file" | wc -c | tr -d ' ')"
  if [ "$crs" -gt 0 ]; then
    last="$(tail -c 2 "$file" | od -An -tx1 | tr -d ' \n')"
    case "$last" in
      *0d0a | *0d) [ "$crs" -eq 1 ] || fail CREDENTIAL_INVALID "$file has a CR inside the password - one line, LF or CRLF only" ;;
      *) fail CREDENTIAL_INVALID "$file has a CR inside the password - one line, LF or CRLF only" ;;
    esac
  fi
  # Without the CR; $(...) drops trailing newlines; anything else is judged below.
  value="$(tr -d '\r' <"$file")"
  [ -n "${value//[[:space:]]/}" ] || fail CREDENTIAL_MISSING "$file is empty - the database does not start without its sa password"
  if [ "$value" != "${value#[[:space:]]}" ] || [ "$value" != "${value%[[:space:]]}" ] || [[ "$value" == *$'\n'* ]]; then
    fail CREDENTIAL_INVALID "$file must hold the password alone on one line, without surrounding blanks"
  fi
  # SQL Server's sa password policy (character classes in the C locale).
  local classes=0
  local LC_ALL=C
  [[ "$value" == *[[:upper:]]* ]] && classes=$((classes + 1))
  [[ "$value" == *[[:lower:]]* ]] && classes=$((classes + 1))
  [[ "$value" == *[[:digit:]]* ]] && classes=$((classes + 1))
  [[ "$value" == *[^[:alnum:]]* ]] && classes=$((classes + 1))
  if [ "${#value}" -lt 8 ] || [ "${#value}" -gt 128 ] || [ "$classes" -lt 3 ]; then
    fail CREDENTIAL_WEAK "$file breaks SQL Server's sa password policy (8-128 characters, three of: upper case, lower case, digit, symbol) - SQL Server would not initialise; generate it as secrets/README.md shows (openssl rand -hex alone never passes)"
  fi
  printf '%s' "$value"
}

case "${1:-}" in
  --check)
    read_password >/dev/null
    echo "mssql sa password file: ok"
    ;;
  --healthcheck)
    SQLCMDPASSWORD="$(read_password)"
    export SQLCMDPASSWORD
    exec "$SQLCMD" -S localhost -U sa -C -Q 'SELECT 1' -b -h -1 >/dev/null
    ;;
  *)
    read_password >/dev/null
    exec "$@"
    ;;
esac
