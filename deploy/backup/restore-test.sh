#!/usr/bin/env bash
# Proves a backup can be restored: restores it into a scratch database, checks the copy against the backup's manifest and the ledger's
# own rules, records the result and the time taken (the measured recovery time), and drops the scratch database.
#
#   restore-test.sh [backup.dump]      default: the newest dump in BACKUP_DIR
#
# Schedule it weekly, after a backup, on a server other than production. It exits non-zero when any check fails: alert on that.
# KEEP_RESTORE=1 keeps the scratch database for inspection. Results are appended to $BACKUP_DIR/restore-tests.log.
set -euo pipefail

BACKUP_DIR="${BACKUP_DIR:-/var/backups/ecosys-finance}"
here="$(cd "$(dirname "$0")" && pwd)"
dump="${1:-$(ls -1t "$BACKUP_DIR"/*.dump "$BACKUP_DIR"/*.dump.gpg 2>/dev/null | head -n1 || true)}"
[[ -n "$dump" && -f "$dump" ]] || { echo "No backup found in $BACKUP_DIR" >&2; exit 1; }
manifest="${dump%.gpg}"; manifest="${manifest%.dump}.manifest.json"
[[ -f "$manifest" ]] || { echo "No manifest next to $dump" >&2; exit 1; }

scratch="ecosys_restore_test_$(date -u +%Y%m%d%H%M%S)"
started=$(date +%s)
failures=()
cleanup() {
  if [[ "${KEEP_RESTORE:-0}" != "1" ]]; then
    psql -X -q --no-psqlrc -d "${PGMAINTDB:-postgres}" -c "DROP DATABASE IF EXISTS \"$scratch\" WITH (FORCE)" >/dev/null 2>&1 || true
  fi
}
trap cleanup EXIT

"$here/restore.sh" "$dump" "$scratch"
restored=$(date +%s)

q() { PGOPTIONS="-c row_security=off" psql -X -At -v ON_ERROR_STOP=1 --no-psqlrc -d "$scratch" -c "$1"; }
actual="$(PGOPTIONS="-c row_security=off" psql -X -At -v ON_ERROR_STOP=1 --no-psqlrc -d "$scratch" -f "$here/manifest.sql")"
expected="$(cat "$manifest")"

# Everything in the manifest except when and where it was taken must match.
compare() {
  python3 - "$expected" "$actual" <<'PY'
import json, sys
expected, actual = (json.loads(a) for a in sys.argv[1:3])
for key in expected:
    if key in ("database", "taken_at", "server_version"):
        continue
    if str(expected[key]) != str(actual.get(key)):
        print(f"{key}: backup had {expected[key]}, restored copy has {actual.get(key)}")
PY
}
while IFS= read -r line; do [[ -n "$line" ]] && failures+=("$line"); done < <(compare)

unbalanced="$(q "SELECT count(*) FROM (SELECT j.id FROM journal_entries j JOIN journal_lines l ON l.journal_entry_id = j.id
                WHERE j.status = 'Posted' GROUP BY j.id HAVING sum(l.base_debit) <> sum(l.base_credit)) x")"
[[ "$unbalanced" == "0" ]] || failures+=("$unbalanced posted journals do not balance")

orphans="$(q "SELECT count(*) FROM journal_lines l LEFT JOIN journal_entries j ON j.id = l.journal_entry_id WHERE j.id IS NULL")"
[[ "$orphans" == "0" ]] || failures+=("$orphans journal lines have no journal")

# Two tables are global by design: M-Pesa callbacks are routed by mpesa_endpoints before the tenant is known, and job_tenants is the
# background scheduler's list of tenants with work waiting. Any other table with a tenant_id must force row-level security.
no_rls="$(q "SELECT string_agg(c.relname, ', ') FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
             JOIN pg_attribute a ON a.attrelid = c.oid AND a.attname = 'tenant_id'
             WHERE n.nspname = 'public' AND c.relkind = 'r' AND NOT c.relforcerowsecurity
               AND c.relname NOT IN ('mpesa_endpoints', 'job_tenants')")"
[[ -z "$no_rls" ]] || failures+=("tenant tables without forced row-level security: $no_rls")

append_only="$(q "SELECT count(*) FROM pg_trigger WHERE tgname IN ('trg_audit_entries_append_only', 'trg_journal_entries_immutable', 'trg_journal_lines_immutable')")"
[[ "$append_only" == "3" ]] || failures+=("ledger immutability triggers missing ($append_only of 3)")

finished=$(date +%s)
summary="restore of $(basename "$dump"): $(( restored - started ))s to restore, $(( finished - started ))s with checks"
mkdir -p "$BACKUP_DIR"
if [[ ${#failures[@]} -eq 0 ]]; then
  echo "$(date -u +%Y-%m-%dT%H:%M:%SZ) PASS $summary" | tee -a "$BACKUP_DIR/restore-tests.log"
else
  echo "$(date -u +%Y-%m-%dT%H:%M:%SZ) FAIL $summary" | tee -a "$BACKUP_DIR/restore-tests.log"
  printf '  - %s\n' "${failures[@]}" | tee -a "$BACKUP_DIR/restore-tests.log"
  exit 1
fi
