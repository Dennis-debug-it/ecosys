#!/usr/bin/env bash
# Point-in-time recovery drill on a scratch PostgreSQL 16 cluster (Debian or Ubuntu, run as root), with a local pgBackRest
# repository standing in for object storage. It proves the whole chain: base backup, continuous WAL archiving, a
# destructive mistake, recovery to the moment before it, and that the recovered books are whole and balanced.
#
#   deploy/postgres/pitr/pitr-drill.sh "host=localhost dbname=ecosys_smoke user=postgres"
#
# The argument is a database to copy into the scratch cluster (a restored nightly backup, or a test copy). Without it the
# drill uses a small table of its own. The scratch cluster and repository are removed at the end. Production uses the same
# commands against the real stanza; see docs/operations.md.
set -euo pipefail

SOURCE=${1:-}
VERSION=16
CLUSTER=pitrdrill
PORT=${DRILL_PORT:-5444}
STANZA=drill
WORK=$(mktemp -d /tmp/pitr-drill.XXXXXX)
REPO=$WORK/repo
CONF=$WORK/pgbackrest.conf
DATA=/var/lib/postgresql/$VERSION/$CLUSTER
SCRATCH=(-p "$PORT" -h /var/run/postgresql)

as_postgres() { runuser -u postgres -- "$@"; }
sql() { as_postgres psql "${SCRATCH[@]}" -X -v ON_ERROR_STOP=1 -At -d "${DB:-postgres}" -c "$1"; }
elapsed() { echo $(( $(date +%s) - $1 )); }
cleanup() { pg_dropcluster --stop "$VERSION" "$CLUSTER" 2>/dev/null || true; rm -rf "$WORK"; }
trap cleanup EXIT

pg_dropcluster --stop "$VERSION" "$CLUSTER" 2>/dev/null || true
mkdir -p "$REPO" "$WORK/log" "$WORK/lock" "$WORK/spool"
cat > "$CONF" <<EOF
[global]
repo1-path=$REPO
repo1-retention-full=2
compress-type=zst
start-fast=y
log-path=$WORK/log
lock-path=$WORK/lock
spool-path=$WORK/spool
log-level-console=warn

[$STANZA]
pg1-path=$DATA
pg1-port=$PORT
pg1-socket-path=/var/run/postgresql
EOF
chown -R postgres:postgres "$WORK"

echo "1. Scratch cluster on port $PORT with WAL archiving"
pg_createcluster "$VERSION" "$CLUSTER" -p "$PORT" -- --data-checksums >/dev/null
sed "s#pgbackrest --stanza=ecosys#pgbackrest --config=$CONF --stanza=$STANZA#" "$(dirname "$0")/postgresql.pitr.conf" \
  > "/etc/postgresql/$VERSION/$CLUSTER/conf.d/pitr.conf"
pg_ctlcluster "$VERSION" "$CLUSTER" start

echo "2. Books to protect"
sql "CREATE DATABASE ecosys"
DB=ecosys
if [[ -n $SOURCE ]]; then
  # Cluster roles the dump's grants and policies name.
  for role in $(psql "$SOURCE" -XAt -c "SELECT rolname FROM pg_roles WHERE rolname LIKE 'ecosys%'"); do
    sql "DO \$\$ BEGIN CREATE ROLE $role NOLOGIN; EXCEPTION WHEN duplicate_object THEN NULL; END \$\$" >/dev/null
  done
  pg_dump "$SOURCE" --no-owner | as_postgres psql "${SCRATCH[@]}" -X -q -d ecosys -v ON_ERROR_STOP=1 >/dev/null
fi
DB=ecosys sql "CREATE TABLE drill_marker (note text PRIMARY KEY, at timestamptz NOT NULL DEFAULT clock_timestamp())"
DB=ecosys sql "INSERT INTO drill_marker (note) VALUES ('before the backup')"
HAS_LEDGER=$(DB=ecosys sql "SELECT to_regclass('public.journal_lines') IS NOT NULL")
ledger() { DB=ecosys sql "SELECT count(*) || ' lines, debits less credits ' || coalesce(sum(base_debit) - sum(base_credit), 0) FROM journal_lines"; }

echo "3. Full backup"
as_postgres pgbackrest --config="$CONF" --stanza="$STANZA" stanza-create
as_postgres pgbackrest --config="$CONF" --stanza="$STANZA" check
started=$(date +%s)
as_postgres pgbackrest --config="$CONF" --stanza="$STANZA" --type=full backup
BACKUP_SECONDS=$(elapsed "$started")
SIZE=$(DB=ecosys sql "SELECT pg_size_pretty(pg_database_size('ecosys'))")

echo "4. Work after the backup, then a mistake"
DB=ecosys sql "INSERT INTO drill_marker (note) VALUES ('after the backup, before the mistake')"
[[ $HAS_LEDGER == t ]] && BEFORE=$(ledger) || BEFORE=n/a
sleep 1
TARGET=$(sql "SELECT clock_timestamp()")
sleep 1
DB=ecosys sql "INSERT INTO drill_marker (note) VALUES ('after the mistake')"
# The mistake: an owner-level command that bypasses the application's immutability rules.
if [[ $HAS_LEDGER == t ]]; then
  DB=ecosys sql "SET client_min_messages = warning; TRUNCATE journal_lines, journal_entries CASCADE" >/dev/null
  echo "   ledger after the mistake: $(ledger)"
fi
# Make sure the WAL holding the mistake has reached the archive, as it would within archive_timeout in production.
as_postgres pgbackrest --config="$CONF" --stanza="$STANZA" check

echo "5. Recover to $TARGET"
pg_ctlcluster "$VERSION" "$CLUSTER" stop
started=$(date +%s)
as_postgres pgbackrest --config="$CONF" --stanza="$STANZA" --delta --type=time "--target=$TARGET" --target-action=promote restore
pg_ctlcluster "$VERSION" "$CLUSTER" start
until [[ $(sql "SELECT pg_is_in_recovery()") == f ]]; do sleep 1; done
RESTORE_SECONDS=$(elapsed "$started")

echo "6. Check the recovered copy"
MARKERS=$(DB=ecosys sql "SELECT string_agg(note, ' | ' ORDER BY at) FROM drill_marker")
[[ $HAS_LEDGER == t ]] && AFTER=$(ledger) || AFTER=n/a
echo "   markers: $MARKERS"
echo "   ledger before the mistake: $BEFORE"
echo "   ledger after recovery:     $AFTER"
FAIL=
[[ $MARKERS == "before the backup | after the backup, before the mistake" ]] || FAIL="markers wrong"
[[ $AFTER == "$BEFORE" ]] || FAIL="ledger differs"
[[ $HAS_LEDGER != t || $AFTER == *"credits 0.0000" || $AFTER == *"credits 0" ]] || FAIL="ledger does not balance"
if [[ -n $HAS_LEDGER && $HAS_LEDGER == t ]]; then
  RLS=$(DB=ecosys sql "SELECT bool_and(relrowsecurity AND relforcerowsecurity) FROM pg_class WHERE relname IN ('journal_entries', 'journal_lines', 'trade_documents')")
  [[ $RLS == t ]] || FAIL="row-level security lost"
fi

if [[ -n $FAIL ]]; then
  echo "FAIL: $FAIL"
  exit 1
fi
echo "PASS: database $SIZE; full backup ${BACKUP_SECONDS} s; recovery to the chosen time ${RESTORE_SECONDS} s, including WAL replay."
