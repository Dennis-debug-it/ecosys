#!/usr/bin/env bash
# Restores a backup made by backup.sh into a new database.
#
#   restore.sh <file.dump | file.dump.gpg> <target database> [--replace]
#
# It checks the SHA-256 checksum first, decrypts if needed, and refuses to touch a database that already exists unless --replace is
# given (then it is dropped first: make sure nothing is connected). Run as a role that may create databases and bypasses row-level
# security, with the usual libpq variables (PGHOST, PGPORT, PGUSER, PGPASSWORD). The app role (ecosys_finance_app) must already exist
# on the server, with its password, so the restored grants apply: roles live outside any one database and are not in the dump.
set -euo pipefail

usage() { echo "usage: $0 <backup.dump|backup.dump.gpg> <target database> [--replace]" >&2; exit 2; }
[[ $# -ge 2 ]] || usage
file="$1"; target="$2"; replace="${3:-}"
[[ -f "$file" ]] || { echo "No such file: $file" >&2; exit 1; }
[[ "$target" =~ ^[a-z_][a-z0-9_]{0,62}$ ]] || { echo "Target database name must be lower case letters, digits and underscores." >&2; exit 1; }

log() { printf '%s %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$*" >&2; }
admin() { psql -X -At -v ON_ERROR_STOP=1 --no-psqlrc -d "${PGMAINTDB:-postgres}" "$@"; }

if [[ -f "$file.sha256" ]]; then
  (cd "$(dirname "$file")" && sha256sum --quiet -c "$(basename "$file").sha256") || { log "Checksum does not match: $file"; exit 1; }
  log "Checksum verified"
else
  log "Warning: no checksum file next to $file"
fi

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
dump="$file"
if [[ "$file" == *.gpg ]]; then
  dump="$work/$(basename "${file%.gpg}")"
  gpg --batch --quiet --output "$dump" --decrypt "$file"
  if [[ -f "${file%.gpg}.sha256" ]]; then
    (cd "$work" && sed "s#  .*#  $(basename "$dump")#" "${file%.gpg}.sha256" | sha256sum --quiet -c -) || { log "Decrypted dump does not match its checksum"; exit 1; }
  fi
fi

exists="$(admin -c "SELECT 1 FROM pg_database WHERE datname = '$target'")"
if [[ -n "$exists" ]]; then
  [[ "$replace" == "--replace" ]] || { log "Database $target exists. Use --replace to drop and restore it."; exit 1; }
  log "Dropping $target"
  admin -c "DROP DATABASE \"$target\" WITH (FORCE)"
fi

app_role="$(admin -c "SELECT 1 FROM pg_roles WHERE rolname = 'ecosys_finance_app'")"
[[ -n "$app_role" ]] || log "Warning: role ecosys_finance_app does not exist; create it before starting the API or its grants are lost"

log "Restoring into $target"
started=$(date +%s)
admin -c "CREATE DATABASE \"$target\""
pg_restore --exit-on-error --no-owner --role="${PGUSER:-$(whoami)}" --jobs="${RESTORE_JOBS:-4}" -d "$target" "$dump"
psql -X -q -v ON_ERROR_STOP=1 --no-psqlrc -d "$target" -c "ANALYZE" >/dev/null
log "Restored in $(( $(date +%s) - started ))s"
