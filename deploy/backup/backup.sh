#!/usr/bin/env bash
# Backs up the Ecosys Finance database: a compressed pg_dump, its SHA-256 checksum and a manifest of what it holds
# (migration level, row counts, ledger totals) that restore-test.sh checks the restored copy against.
#
# Run it as a role that bypasses row-level security (a superuser, or a role WITH BYPASSRLS granted pg_read_all_data):
# every finance table forces row-level security, so any other role would see no rows and pg_dump stops with an error.
#
# Connection: the usual libpq variables (PGHOST, PGPORT, PGUSER, PGPASSWORD or ~/.pgpass, PGDATABASE).
# Settings:
#   BACKUP_DIR            where dumps are kept (default /var/backups/ecosys-finance)
#   BACKUP_RETENTION_DAYS local copies older than this are deleted (default 35; off-site copies follow your storage's own rules)
#   BACKUP_GPG_RECIPIENT  if set, the dump is encrypted to this GPG key and the plain file removed
#   BACKUP_UPLOAD_CMD     if set, run with the dump, checksum and manifest paths as arguments to copy them off-site,
#                         for example: rclone copy --immutable "$@" remote:ecosys-backups/   (it must exit 0)
set -euo pipefail

export PGDATABASE="${PGDATABASE:-ecosys_finance}"
BACKUP_DIR="${BACKUP_DIR:-/var/backups/ecosys-finance}"
RETENTION_DAYS="${BACKUP_RETENTION_DAYS:-35}"
here="$(cd "$(dirname "$0")" && pwd)"

log() { printf '%s %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$*" >&2; }

mkdir -p "$BACKUP_DIR"
chmod 700 "$BACKUP_DIR"
umask 077

stamp="$(date -u +%Y%m%dT%H%M%SZ)"
base="$BACKUP_DIR/${PGDATABASE}-${stamp}"
dump="$base.dump"
manifest="$base.manifest.json"

log "Backing up $PGDATABASE to $dump"
started=$(date +%s)

# One session opens a repeatable-read snapshot and exports it; pg_dump reads that same snapshot, and the manifest is computed in it too,
# so its counts describe exactly what is in the dump.
coproc HOLDER { PGOPTIONS="-c row_security=off" psql -X -At -q -v ON_ERROR_STOP=1 --no-psqlrc; }
printf 'BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;\nSELECT pg_export_snapshot();\n' >&"${HOLDER[1]}"
read -r -t 30 snapshot <&"${HOLDER[0]}" || { log "Could not open a snapshot"; exit 1; }

pg_dump --format=custom --compress=6 --snapshot="$snapshot" --file="$dump"

printf '\\i %s\n' "$here/manifest.sql" >&"${HOLDER[1]}"
read -r -t 600 summary <&"${HOLDER[0]}" || { log "Could not compute the manifest"; exit 1; }
printf '%s\n' "$summary" > "$manifest"
printf 'COMMIT;\n\\q\n' >&"${HOLDER[1]}"
wait "$HOLDER_PID"

(cd "$BACKUP_DIR" && sha256sum "$(basename "$dump")" > "$(basename "$dump").sha256")
files=("$dump" "$dump.sha256" "$manifest")

if [[ -n "${BACKUP_GPG_RECIPIENT:-}" ]]; then
  gpg --batch --yes --trust-model always --recipient "$BACKUP_GPG_RECIPIENT" --output "$dump.gpg" --encrypt "$dump"
  rm -f "$dump"
  (cd "$BACKUP_DIR" && sha256sum "$(basename "$dump").gpg" > "$(basename "$dump").gpg.sha256")
  files=("$dump.gpg" "$dump.gpg.sha256" "$dump.sha256" "$manifest")
fi

if [[ -n "${BACKUP_UPLOAD_CMD:-}" ]]; then
  log "Copying off-site"
  # shellcheck disable=SC2086
  bash -c "$BACKUP_UPLOAD_CMD" upload "${files[@]}"
fi

find "$BACKUP_DIR" -maxdepth 1 -type f -name "${PGDATABASE}-*" -mtime +"$RETENTION_DAYS" -print -delete | sed 's/^/pruned /' >&2 || true

log "Done in $(( $(date +%s) - started ))s: $(du -h "${files[0]}" | cut -f1) $(basename "${files[0]}")"
echo "${files[0]}"
