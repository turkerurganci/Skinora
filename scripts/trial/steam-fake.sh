#!/usr/bin/env bash
# =============================================================================
# T172d — host wrapper of the TRIAL Steam simulation (DEPLOY_RUNBOOK §K.9).
# Git Bash, from anywhere (it moves to the repo root). Never on mainnet.
#
#   scripts/trial/steam-fake.sh on            switch the trial to the simulation
#   scripts/trial/steam-fake.sh off           back to the real Steam service
#   scripts/trial/steam-fake.sh status        open transactions, containers, journal tail
#   scripts/trial/steam-fake.sh residue       accounts of [TAKLİT] transactions: open flags,
#                                             30-day non-delivery count, suspension
#   scripts/trial/steam-fake.sh <command> …   passed to the simulation's CLI, e.g.
#       seed 7656119… AK47_REDLINE_FT --note S5.1
#       deliver --tx <transactionId> --note S5.5
#       reverse --tx <transactionId> [--rotate] --note S5.7
#
# on / off refuse while ANY transaction is open (CREATED, FLAGGED, ACCEPTED,
# SELLER_CONFIRMED, PAYMENT_RECEIVED, ITEM_DELIVERED — owner decision S8,
# 2026-12-01): a transaction opened against simulated inventories and then read
# against real Steam (or the other way round) would make its evidence
# meaningless. Cancel it from the admin panel first.
#
# --tx <id>: the seller / buyer SteamID, ItemAssetId, ItemClassId and
# DeliveredBuyerAssetId are read with ONE read-only SELECT (sa password from
# the database container's own secret file, never on a command line) and
# passed to the CLI. Only [TAKLİT] transactions are accepted. The simulation
# itself never connects to the database.
#
# Ethereum / tunnel profiles: STEAM_FAKE_PROFILES="--profile ethereum --profile tunnel".
# =============================================================================
set -euo pipefail

ROOT="${STEAM_FAKE_ROOT:-$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)}"
cd "$ROOT"
export MSYS_NO_PATHCONV=1

die() { printf 'steam-fake: %s\n' "$*" >&2; exit 1; }

[ -f .env.trial ] || die ".env.trial not found in $ROOT — this script drives the trial only (DEPLOY_RUNBOOK §K.4)."

read -r -a PROFILES <<< "${STEAM_FAKE_PROFILES:-}"
TRIAL=(docker compose -p skinora-trial --env-file .env.trial -f docker-compose.yml -f docker-compose.trial.yml "${PROFILES[@]}")
FAKE=("${TRIAL[@]}" -f docker-compose.trial.steam-fake.yml)

OPEN_STATUSES="'CREATED','FLAGGED','ACCEPTED','SELLER_CONFIRMED','PAYMENT_RECEIVED','ITEM_DELIVERED'"

# Read-only query against the trial database. -b: a SQL error is a non-zero exit.
sa_select() {
  "${TRIAL[@]}" exec -T skinora-db bash -c \
    'SQLCMDPASSWORD="$(cat /run/secrets/mssql_sa_password)" exec /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -b -h -1 -W -s "|" -d Skinora -Q "$1"' \
    sa_select "$1"
}

open_transactions() {
  local out
  out="$(sa_select "SET NOCOUNT ON; SELECT COUNT(*) FROM Transactions WHERE IsDeleted = 0 AND Status IN ($OPEN_STATUSES)")" \
    || die "could not count open transactions (database unreachable?) — refusing to switch."
  out="$(printf '%s' "$out" | tr -d '[:space:]')"
  [[ "$out" =~ ^[0-9]+$ ]] || die "unexpected answer while counting open transactions: '$out' — refusing to switch."
  printf '%s' "$out"
}

require_no_open_transactions() {
  local n
  n="$(open_transactions)"
  if [ "$n" != "0" ]; then
    die "$n open transaction(s) (status: ${OPEN_STATUSES//\'/}). Switching now would mix simulated and real Steam evidence — cancel them from the admin panel, then retry (owner decision S8)."
  fi
  echo "open transactions: 0"
}

require_marker() {
  grep -q '^SKINORA_STEAM_FAKE=1[[:space:]]*$' .env.trial \
    || die "add the line SKINORA_STEAM_FAKE=1 to .env.trial first (the overlay does not render without it; never put it in .env.example)."
}

residue() {
  echo "Accounts that took part in [TAKLİT] transactions (clean up from the admin panel — never by hand in the database):"
  # S4-3 (T172d bağımsız kontrol): the third column is a ROUGH count for the
  # operator's eye, NOT the suspension rule's count (NonDeliveryAbuseEvaluator
  # uses CancelledAt + TransactionHistory.PreviousStatus and skips admin-decided
  # / counterparty timeouts). The authoritative view is the admin screen.
  echo "SteamId|OpenFlags|NonDeliveryApprox30d|IsSuspended"
  echo "(NonDeliveryApprox30d is approximate — not the count the backend's suspension rule uses; decide from the admin screen)"
  sa_select "SET NOCOUNT ON;
SELECT u.SteamId,
  (SELECT COUNT(*) FROM FraudFlags f WHERE f.UserId = u.Id AND f.IsDeleted = 0 AND f.Status = 'PENDING'),
  (SELECT COUNT(*) FROM Transactions t WHERE t.SellerId = u.Id AND t.IsDeleted = 0
     AND t.CreatedAt >= DATEADD(day, -30, SYSUTCDATETIME())
     AND (t.DeliveryReversedAt IS NOT NULL
          OR (t.Status IN ('CANCELLED_TIMEOUT','CANCELLED_SELLER') AND t.PaymentReceivedAt IS NOT NULL))),
  CASE WHEN u.IsSuspended = 1 THEN 'yes' ELSE 'no' END
FROM Users u
WHERE u.Id IN (SELECT SellerId FROM Transactions WHERE LEFT(ItemName, 4) = N'[TAK'
               UNION SELECT BuyerId FROM Transactions WHERE LEFT(ItemName, 4) = N'[TAK' AND BuyerId IS NOT NULL)
ORDER BY u.SteamId"
}

switch_on() {
  require_marker
  require_no_open_transactions
  echo "starting the simulation …"
  "${FAKE[@]}" up -d --build --wait skinora-steam-fake
  echo "recreating the backend with SteamSidecar__AllowSimulated=true …"
  "${FAKE[@]}" up -d --no-deps --wait skinora-backend
  if "${FAKE[@]}" logs --since 10m skinora-backend 2>&1 | grep -q 'STEAM_SIMULATION_ACTIVE'; then
    echo "OK: backend logged STEAM_SIMULATION_ACTIVE — Steam reads now come from the simulation."
  else
    die "the backend did not log STEAM_SIMULATION_ACTIVE — check: ${FAKE[*]} logs skinora-backend (STEAM_SIMULATION_ON_MAINNET?)"
  fi
}

switch_off() {
  require_no_open_transactions
  echo "recreating the backend WITHOUT the simulation overlay …"
  "${TRIAL[@]}" up -d --no-deps --wait skinora-backend
  if grep -q '^SKINORA_STEAM_FAKE=1' .env.trial; then
    echo "stopping the simulation (state volume and journal are kept) …"
    "${FAKE[@]}" stop skinora-steam-fake
  fi
  if "${TRIAL[@]}" logs --since 2m skinora-backend 2>&1 | grep -q 'STEAM_SIMULATION_ACTIVE'; then
    die "the backend still logs STEAM_SIMULATION_ACTIVE — it was not recreated without the overlay."
  fi
  echo "OK: backend reads the real Steam service again (check gauge skinora_backend_steam_simulated = 0, /health Steam healthy)."
  residue
}

status() {
  echo "open transactions: $(open_transactions)"
  "${TRIAL[@]}" ps skinora-backend skinora-steam-sidecar || true
  if grep -q '^SKINORA_STEAM_FAKE=1' .env.trial; then
    "${FAKE[@]}" ps skinora-steam-fake || true
    "${FAKE[@]}" exec -T skinora-steam-fake node dist/steamFakeCli.js journal --tail 5 || true
  fi
}

# --tx <id> → the transaction's ids, as CLI flags for the given command.
tx_flags() {
  local cmd="$1" tx="$2" row seller buyer asset class delivered prefix
  [[ "$tx" =~ ^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$ ]] \
    || die "--tx '$tx' is not a transaction id (GUID)."
  row="$(sa_select "SET NOCOUNT ON; SELECT s.SteamId, ISNULL(b.SteamId, ''), t.ItemAssetId, t.ItemClassId, ISNULL(t.DeliveredBuyerAssetId, ''), CASE WHEN LEFT(t.ItemName, 4) = N'[TAK' THEN 'SIM' ELSE 'REAL' END FROM Transactions t JOIN Users s ON s.Id = t.SellerId LEFT JOIN Users b ON b.Id = t.BuyerId WHERE t.Id = '$tx'")" \
    || die "could not read transaction $tx."
  row="$(printf '%s' "$row" | tr -d '\r' | grep '|' | head -n 1 || true)"
  [ -n "$row" ] || die "transaction $tx not found."
  IFS='|' read -r seller buyer asset class delivered prefix <<< "$row"
  [ "$prefix" = "SIM" ] || die "transaction $tx is not a [TAKLİT] transaction — the simulation drives only its own items."
  echo "tx $tx: seller=$seller buyer=${buyer:-none} asset=$asset class=$class delivered=${delivered:-none}" >&2
  local buyer_asset=()
  if [ -n "$delivered" ]; then buyer_asset=(--delivered "$delivered"); else buyer_asset=(--class "$class"); fi
  case "$cmd" in
    deliver)        TX_FLAGS=(--seller "$seller" --buyer "$buyer" --asset "$asset") ;;
    send-elsewhere) TX_FLAGS=(--seller "$seller" --asset "$asset") ;;
    reverse)        TX_FLAGS=(--seller "$seller" --buyer "$buyer" --asset "$asset" "${buyer_asset[@]}") ;;
    sell-on)        TX_FLAGS=(--buyer "$buyer" "${buyer_asset[@]}") ;;
    wrong-item)     TX_FLAGS=(--seller "$seller" --buyer "$buyer" --asset "$asset") ;;
    *) die "--tx is not supported for '$cmd' (deliver, send-elsewhere, reverse, sell-on, wrong-item)." ;;
  esac
  case "$cmd" in
    deliver|reverse|wrong-item) [ -n "$buyer" ] || die "transaction $tx has no buyer yet." ;;
    sell-on) [ -n "$buyer" ] || die "transaction $tx has no buyer yet." ;;
  esac
}

cli() {
  require_marker
  local cmd="$1"; shift
  local args=() tx=""
  while [ $# -gt 0 ]; do
    if [ "$1" = "--tx" ]; then
      [ $# -ge 2 ] || die "--tx needs a transaction id"
      tx="$2"; shift 2
    else
      args+=("$1"); shift
    fi
  done
  TX_FLAGS=()
  if [ -n "$tx" ]; then tx_flags "$cmd" "$tx"; fi
  "${FAKE[@]}" exec -T skinora-steam-fake node dist/steamFakeCli.js "$cmd" "${TX_FLAGS[@]}" "${args[@]}"
}

[ $# -ge 1 ] || die "usage: scripts/trial/steam-fake.sh on|off|status|residue|<cli command> … (DEPLOY_RUNBOOK §K.9)"
case "$1" in
  on) switch_on ;;
  off) switch_off ;;
  status) status ;;
  residue) residue ;;
  *) cli "$@" ;;
esac
