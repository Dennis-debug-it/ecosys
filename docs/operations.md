# Operations: backups, restore and disaster recovery

This document covers how the Finance database is protected and how service is restored. The targets these meet are in [nfr.md](nfr.md#availability-and-recovery):

- **RPO:** 15 minutes.
- **RTO:** 1 hour in the same region, 4 hours in another region.

## What must be protected

| Item | Where | How it is protected |
|---|---|---|
| The database: ledger, documents, audit trail, attachments, privacy register | PostgreSQL 16 | Point-in-time recovery (below), plus nightly logical backups. Attachments are stored in the database (`stored_files`), so they are in every backup. |
| Signing key, database passwords, SMTP, eTIMS and assistant credentials | Secret store or environment | Kept in the secret store, with its own versioning. They are not in the backups. Recovery needs read access to the secret store from the recovery region. |
| Application | Container images built from this repository | Rebuilt from a tagged commit; the registry keeps the images. |
| Configuration | `docker-compose.yml` or the deployment manifests, `deploy/` | Kept in this repository. |

## Two layers of backup

1. **Point-in-time recovery (RPO 15 minutes).** Use the managed database's PITR, or pgBackRest or WAL-G on self-hosted PostgreSQL:
   - Continuous WAL archiving to object storage in another region, with `archive_timeout = 300`.
   - A weekly base backup.
   - 35 days of WAL.
   - The object storage is write-once (object lock), so ransomware or a mistaken command on the server cannot delete backups.

   This is the first choice for any recovery, because it loses the least.

   **Self-hosted setup with pgBackRest** (files in `deploy/postgres/pitr/`):
   1. Install pgBackRest on the database server (`apt-get install pgbackrest`; version 2.50 was tested).
   2. Copy `pgbackrest.conf.example` to `/etc/pgbackrest/pgbackrest.conf` and fill in the bucket. The repository key, secret and cipher passphrase come from the secret store as `PGBACKREST_REPO1_S3_KEY`, `PGBACKREST_REPO1_S3_KEY_SECRET` and `PGBACKREST_REPO1_CIPHER_PASS`. The example explains the bucket's versioning and object lock.
   3. Include `postgresql.pitr.conf` in postgresql.conf and restart PostgreSQL.
   4. As postgres: `pgbackrest --stanza=ecosys stanza-create`, then `pgbackrest --stanza=ecosys check`, then the first full backup with `pgbackrest --stanza=ecosys --type=full backup`.
   5. Install `crontab.example` for the postgres user: a weekly full backup, nightly differentials and a daily check.
   6. Prove it: `deploy/postgres/pitr/pitr-drill.sh` takes a copy of the books into a scratch cluster, backs it up, makes a destructive mistake, recovers to the moment before it and checks the result. Then run the same recovery against the production stanza on a spare server (runbook step 3), and record both in the drill log.

   On a managed database (for example Amazon RDS, Azure Database for PostgreSQL or Google Cloud SQL), turn on automated backups with 35 days of retention and point-in-time restore, and copy snapshots to a second region. The drill is then a restore to a new instance at a chosen time.
2. **Nightly logical backups** (`deploy/backup/backup.sh`). These are independent of the WAL chain:
   - They restore on any PostgreSQL 16 or later server.
   - Run `backup.sh`, `restore.sh` and `restore-test.sh` with PostgreSQL client tools of the same major version as the server. A newer `pg_restore` sends settings, such as `transaction_timeout`, that an older server rejects, and the restore stops.
   - Each carries a manifest that the restore test checks the copy against.
   - They are the long-term copies: 12 month-end and 7 year-end backups, kept as long as the retention period in [compliance.md](compliance.md#retention).

### The backup role

Every finance table forces row-level security, so the backup must run as a role that bypasses it. Any other role would see no rows, and `pg_dump` stops rather than write an empty backup. Create one role for backups and nothing else:

```sql
CREATE ROLE ecosys_backup LOGIN BYPASSRLS PASSWORD '<from the secret store>';
GRANT pg_read_all_data TO ecosys_backup;
```

The restore test needs a role that can create databases (`CREATEDB`) and also bypasses row-level security. Run it on a separate restore server, not on production.

### Schedule

| When | What |
|---|---|
| Daily 01:30 EAT | `backup.sh`, then copy off-site (`BACKUP_UPLOAD_CMD`). |
| Sunday 03:00 EAT | `restore-test.sh` on the restore server, against the newest off-site copy. |
| Last day of each month, after the nightly run | Tag that backup as the month-end copy (storage lifecycle rule: keep 12). |
| After each year-end close | Tag the next backup as the year-end copy (keep 7). |
| Each quarter | Full disaster recovery drill (below). |

Example cron on the backup host:

```cron
30 1 * * *  PGHOST=db.internal PGUSER=ecosys_backup BACKUP_GPG_RECIPIENT=ops@example.co.ke BACKUP_UPLOAD_CMD='rclone copy --immutable "$@" offsite:ecosys-finance/' /opt/ecosys/deploy/backup/backup.sh >> /var/log/ecosys-backup.log 2>&1 || /opt/ecosys/alert "Finance backup failed"
0 3 * * 0   PGHOST=restore.internal PGUSER=ecosys_restore /opt/ecosys/deploy/backup/restore-test.sh >> /var/log/ecosys-restore-test.log 2>&1 || /opt/ecosys/alert "Finance restore test failed"
```

**What `restore-test.sh` checks, against the backup's manifest:**

- Migration level, row counts and posted debit and credit totals match the manifest.
- Every posted journal balances.
- No journal line is orphaned.
- Every tenant table still forces row-level security.
- The immutability triggers are present.

It appends PASS or FAIL, with the time to restore (the measured RTO for the database), to `restore-tests.log`. It exits non-zero on any failure: alert on that. An unchecked backup is not a backup.

### Monitoring and alerts

| Signal | Alert when |
|---|---|
| `backup.sh` exit code | Not 0, or no new backup in 26 hours. |
| `restore-test.sh` exit code | Not 0, or no PASS in 8 days. |
| WAL archiving (`pg_stat_archiver.failed_count`, age of the last archived WAL) | Any failure, or nothing archived for 15 minutes. |
| `/health` | Not 200 for 2 minutes. |
| eTIMS outbox | Any submission needing attention (shown on the eTIMS screen). Also an alert when a sale cannot be signed within 24 hours: KRA expects invoices to be fiscalised when issued. |
| Integration inbox | Failed events older than 1 hour. |
| Email outbox | Failed messages. |

## Disaster recovery runbook

Use this when the database or its server is lost or corrupted, or when data was destroyed by mistake. The incident lead runs it. Note the time at each step: the times are the measured RTO.

### 1. Decide what to recover to

- **Server or disk lost:** the latest point (PITR to now).
- **Data destroyed by a mistake, a faulty release or an attack:** the last good moment before the damage. Use the audit trail (`GET /api/v1/audit`) on a restored copy to find it.
- **Do not restore over the damaged database.** Restore alongside it, so evidence and any newer good data survive.

### 2. Stop writes

- Put the web app into maintenance: Nginx returns 503 for `/api`.
- Stop the API instances, including background jobs.
- Integrations will retry; their events are idempotent, so nothing is lost or doubled.
- Tell the M-Pesa and integration owners that callbacks will queue on their side or be re-sent.

### 3. Restore the database

- **With PITR (preferred):** restore to a new instance at the chosen time, with the provider's console or `pgbackrest --stanza=ecosys --type=time --target='<time>' restore`.
- **From a logical backup:**

  ```bash
  # On the new server. The app role must exist first; roles are not in the dump.
  psql -c "CREATE ROLE ecosys_finance_app LOGIN PASSWORD '<from the secret store>'"
  ```

  ```bash
  PGHOST=new-db PGUSER=ecosys_restore deploy/backup/restore.sh ecosys_finance-20261205T223000Z.dump.gpg ecosys_finance
  ```

  `restore.sh` checks the checksum, decrypts, and refuses to overwrite an existing database unless given `--replace`.

### 4. Check the restored copy before letting anyone in

Run the same checks as the weekly test, against the restored database:

```bash
PGDATABASE=ecosys_finance PGOPTIONS="-c row_security=off" psql -At -f deploy/backup/manifest.sql
```

Compare the result with the backup's manifest. Then confirm:

- Every posted journal balances.
- The trial balance of the largest company balances.
- The last posting is at the time expected.

### 5. Bring the API up

1. Point `ConnectionStrings__Finance` (the app role) and `ConnectionStrings__FinanceMigrations` (the owner) at the restored database.
2. Deploy the image of the release that was running at the recovery point. Do not deploy a newer release in the same step.
3. Start one instance with background jobs off (`BackgroundJobs__Enabled=false`).
4. Smoke test:
   - `/health` returns 200.
   - Sign in.
   - Open the trial balance.
   - Post and reverse a test journal in a test company.
5. Turn background jobs on, scale out, and lift maintenance.

### 6. Reconcile what happened after the recovery point

- **Integrations:**
  - Ask each source system to re-send events since the recovery point.
  - Duplicates are ignored by idempotency key. Gaps show up as missing source references.
- **M-Pesa:**
  - Pull the M-Pesa statement for the gap.
  - Use "Missed callbacks" (`/mpesa/missed`) to find receipts that never arrived, and record them.
- **eTIMS:**
  - Invoices signed by KRA after the recovery point exist at KRA but not here.
  - Compare the eTIMS invoice numbers on KRA's portal with the outbox, and re-enter any missing invoices with their KRA numbers before issuing new ones.
- **Bank:** re-import bank statements from the recovery point and match them.
- **People:** tell users the time recovered to. Ask them to re-enter work done after it, from source documents.

### 7. Close

- Write the incident report: timeline, data lost (RPO achieved), time to service (RTO achieved), cause, actions.
- If personal data was exposed or lost, follow the breach procedure in [compliance.md](compliance.md#personal-data-breaches). The ODPC must be told within 72 hours.

## Drill log

| Date | Type | Backup | Restore | Result |
|---|---|---|---|---|
| 2026-12-05 | Logical restore and API start (development) | Smoke-test database, 352 kB | 1 s, checks 2 s | PASS. Restored to a new database and the API started against it. The trial balance matched the source, and another tenant's token saw nothing (404). The restore test also caught a deliberately wrong manifest count and refused a tampered dump. |

| 2026-12-07 | Point-in-time recovery (development, pgBackRest 2.50) | Full physical backup of a copy of the smoke-test books, 13 MB, 4 s | Recovery to a chosen second, 3 s including WAL replay | PASS. A row written after the backup but before the chosen time was kept, and one written after it was gone. A `TRUNCATE` of the journals after the chosen time was undone. The ledger matched its state before the mistake and balanced, and row-level security was still forced. `deploy/postgres/pitr/pitr-drill.sh`. |
| 2026-12-07 | Point-in-time recovery at production volume (development, pgBackRest 2.50) | Copy of the volume-test database: 4.8 GB, 6.7 million journal lines across 15 tenants. Full backup 46 s | Recovery to a chosen second, 26 s including WAL replay | PASS. Same checks as the row above. All 6,723,544 lines came back after the journals were truncated, and debits equalled credits. Development hardware with a local repository; production adds the transfer from object storage. |

Add a row for every quarterly drill, with production-sized timings.

## Releases and migrations

- **When migrations run:** at start-up when `Database__MigrateOnStartup` is `true`, as the owner role. In production, prefer a separate migration step in the release pipeline (`dotnet ef database update` or the migration bundle), run before the new API version starts.
- **No down migrations in production.** Roll back by deploying the previous image. Every migration is additive in the release that introduces it. Columns are removed only in a later release, once no running version reads them.
- **Take a backup first.** Run `backup.sh` before every release that includes a migration, and keep that dump with the release record.
