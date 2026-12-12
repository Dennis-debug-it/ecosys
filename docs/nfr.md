# Non-functional requirements

The plan asks for a stated target for each item before build. These are the targets. Each one has a way to measure it, and where possible a measured baseline.

**Baseline conditions:**

- The API ran as a Release build on 4 vCPU against PostgreSQL 16 on the same machine. Rate limits were off for the run.
- There were 8 concurrent clients.
- The company used the Kenyan SME chart and had 6,200 journal lines.
- Measured on 5 December 2026 with [`deploy/perf/baseline.py`](../deploy/perf/baseline.py).

Numbers from short runs straight after the API starts include JIT warm-up and are noisier. Use at least 3,000 postings when comparing against targets.

The baseline proves the code paths are cheap. The **peak-volume** column is the same script against an installation loaded to production volume, run on 7 December 2026. The [volume test](#volume-test-7-december-2026) section has the details.

## Performance

These are server-side response times at the 95th percentile, at the peak volumes below.

| Operation | Target (p95) | Baseline (small company) | Peak volume | Notes |
|---|---|---|---|---|
| Post a journal through `POST /postings` | 300 ms | 151 ms (p50 68 ms, p99 229 ms) | **29 ms** (p50 23 ms, p99 50 ms) at a steady 50 a second | Includes the gap-free number lock, the balance check and the audit trail. |
| Create and post a sales invoice | 500 ms | 62 ms (p50 52 ms) | **66 ms** (p50 53 ms) | Without eTIMS: signing happens in the outbox, not in the request. |
| Trial balance, profit and loss, balance sheet | 2 s | 12 ms median, 115 ms worst | **0.58 / 0.69 / 0.62 s** median, 0.75 s worst | One company, one year. |
| Cash flow statement | 2 s | | **1.56 s** median, 1.79 s worst | Three balance passes: opening, movement, closing. |
| Receivables or payables ageing | 2 s | 11 ms median, 71 ms worst | **0.88 / 0.57 s** median, 1.04 s worst | |
| Receivables to ledger reconciliation | 2 s | | **1.73 s** median, 1.96 s worst | Closest to its target. See below. |
| VAT return, one month | 2 s | | **0.73 s** median, 1.02 s worst | |
| Project profitability | 2 s | | **0.78 s** median, 1.07 s worst | 100 projects. |
| Account ledger, one month | 1 s | 14 ms median, 64 ms worst | **0.58 s** median, 0.61 s worst | A page of 1,000 lines; the busiest account has about 80,000 lines a month. |
| PDF or Excel export of a report or document | 10 s | not yet measured | not measured | Limited to 30 a minute per user (heavy rate limit). An account ledger export stops at 200,000 lines. |
| Consolidation of a group, one period | 30 s | not yet measured | not measured | Enterprise. |
| Assistant answer | 60 s | depends on the Claude API | | Up to 8 lookups; the HTTP client times out at 5 minutes. |

**Throughput:**

- Target: at least 50 postings a second for one installation, sustained over 10 minutes. This covers month-end integration bursts.
- Measured at peak volume: 30,000 postings at a steady 50 a second for 10 minutes, p95 29 ms. At 100 a second, p95 was 34 ms.
- Capacity on this machine is about 105 to 120 postings a second. Past that, requests queue. With 8 clients sending as fast as they can, p95 is 143 ms; with 16, it is 340 to 420 ms. That is waiting in line, not the cost of a posting, so the target is measured at a steady rate (`baseline.py --rate 50`).

**Web app:**

- The initial JavaScript must be 200 kB gzip or less. It is 158 kB today; the other screens load on first visit.
- Largest Contentful Paint within 2.5 s on a 4G connection for the dashboard.

## Data volumes

| | Expected | Peak (design and test target) |
|---|---|---|
| Companies per tenant | 1 to 10 | 50 |
| Users per tenant | up to 50 | 300 |
| Journal lines per company per month | 20,000 | 200,000 |
| Journal lines per company per year | 240,000 | 2.4 million |
| Sales and purchase documents per company per month | 2,000 | 20,000 |
| M-Pesa callbacks per installation per day | 5,000 | 50,000 |
| Attachments per company per year | 10,000 (10 MB each at most) | 100,000 |
| Tenants per installation (shared database) | 100 | 500 |

Reports read from indexed journal lines and do not keep summary tables. Each line carries its journal's company, date, posted state and closing mark. A report therefore totals one company's posted lines for a date range from a single partial covering index (`ix_journal_lines_posted_by_company_date`). It reads neither the table nor the journals, and the other companies and tenants in the database do not slow it. A deferred trigger checks at commit that every line's posted mark matches its journal.

If reports pass their targets as volumes grow, the next step is monthly balance snapshots per account and dimension, refreshed when a period closes. The ledger design allows this without changing posted data.

### Volume test, 7 December 2026

**What was loaded** (`deploy/perf/volume.py`, then `deploy/perf/baseline.py` against the peak company):

- 15 tenants and 19 companies. One company is at peak volume: 2.37 million journal lines in the year, 140,000 sales invoices, 100,000 supplier bills, 2,000 customers and 100 projects. Eighteen are at expected volume.
- 6.6 million journal lines in all, 2.1 million journals, 672,000 documents and 547,000 receipts and payments. The database was 4.7 GB.
- The generated books were checked before timing. The trial balance balanced (36.4 billion KES each side), and receivables and payables agreed with their control accounts to the cent.

**What the first run found, and what changed:**

| Problem found | Before | Fix | After |
|---|---|---|---|
| Every report scanned all tenants' journal lines and joined them to journals, so times grew with the whole installation | P&L 2.9 s, cash flow 4.1 s, reconciliation 3.4 s | Lines carry company, date, posted state and closing mark, read from one partial covering index; extended statistics on tenant and company fix the planner's row estimates | P&L 0.69 s, cash flow 1.56 s |
| The account ledger refused more than 5,000 lines, and a busy bank account passes that in two days | error | Keyset paging, 1,000 lines a page, with balances for the whole range; "Load more" on the page; exports read every page | 0.58 s a page |
| Reconciliation found FX revaluation lines by scanning every line on the control accounts | 2.5 s for that step | Starts from the few revaluation journals instead | 1.73 s in all |
| Postings at p95 309 ms looked borderline | 16 clients flat out | Measured at a steady rate instead; the 309 ms was queueing | 29 ms at 50 a second |

**Limits of this test:**

- One company at peak volume, not the 50 that the table allows per tenant. Reports read only their own company's index range, so more peak companies should not slow a report. They do grow the database and the memory it needs to stay cached: about 1.8 GB a year for each peak company. Size the database server's memory against the companies you expect, and repeat the test on production hardware.
- The API and PostgreSQL shared one 4 vCPU machine with 15 GB of memory. Production with a separate database server should do better. Repeat the run on production hardware before go-live to confirm.
- 300 concurrent users were not simulated. The figures are for one report at a time alongside the posting load.
- Migrations that rewrite every journal line take about 8 minutes per 6.6 million lines and lock the table. At go-live the database is empty, so this release's migrations are quick. Later migrations like them need the maintenance window.

Reproduce:

```bash
python3 deploy/perf/volume.py --url http://localhost:5090 --pg "host=localhost dbname=ecosys_volume user=postgres" --out vol-tenants.json
python3 deploy/perf/baseline.py --url http://localhost:5090 --tenant <peak tenant> --company <peak company> --postings 30000 --rate 50 --runs 5
```

## Availability and recovery

| | Target |
|---|---|
| Uptime | 99.5% a month, excluding announced maintenance. Business hours (07:00 to 20:00 EAT, Monday to Saturday) aim for 99.9%. |
| Maintenance window | Sunday 22:00 to 02:00 EAT. Announced 72 hours ahead. Urgent security fixes may be applied at any time, with notice. |
| Recovery point objective (RPO) | 15 minutes: continuous WAL archiving with point-in-time recovery. Nightly logical backups are the second line, with an RPO of 24 hours on their own. |
| Recovery time objective (RTO) | 1 hour to restore the database in the same region. 4 hours to restore service in another region after losing the primary. |
| Backup retention | 35 days of nightly backups, 12 month-end backups, and 7 year-end backups (as long as records are kept, see compliance.md). |
| Restore testing | Weekly, automatically (`deploy/backup/restore-test.sh`). A full disaster recovery drill once a quarter. |

**Why these figures:**

- The RPO is set by what the business can re-key. Fifteen minutes of postings is recoverable from source documents and integration retries: the inbox and the posting API are idempotent, so replayed events do not double-post.
- The RTO is set by month-end and VAT deadlines. A day's outage near the 20th (the VAT due date) is a filing risk; a few hours is not.

**Measured:**

- The restore test of the smoke-test database took 2 s to restore and check.
- The quarterly drill on 5 December 2026 restored a backup to a new database and started the API against it. Reports balanced, and tenant isolation held. See [operations.md](operations.md#drill-log).
- Point-in-time recovery at production volume on 7 December 2026: 4.8 GB (6.7 million journal lines) took 46 s for a full backup and 26 s to recover to a chosen second, on development hardware with a local repository. See [operations.md](operations.md#drill-log).
- Production restore times are recorded by the weekly restore test and include the download from object storage. Size the RTO against those, not against this.

## API

- **Versioned:** every endpoint is under `/api/v1`.
  - Additive changes (new endpoints, new optional fields, new enum values) happen within v1. Clients must ignore fields they do not know.
  - Breaking changes go to `/api/v2`. v1 keeps running for at least 12 months after v2 is released.
- **Documented:** an OpenAPI 3 description at `/openapi/v1.json` (Development), and the endpoint tables in [backend/README.md](../backend/README.md#api).
- **Authenticated:** OAuth 2.0 bearer tokens from Ecosys authentication.
  - The web app uses Authorization Code with PKCE.
  - Integrations use client credentials with the `finance.postings.system` permission.
- **Rate limited:** limits are per minute, and refusals are `429` with `Retry-After`. All are configurable under `RateLimiting`.

  | Who | Limit |
  |---|---|
  | One user of one tenant | 600 requests |
  | One whole tenant | 3,000 requests |
  | Exports, imports, consolidation and assistant questions | 30 requests a user |
  | Anonymous callers, per address | 300 requests |

- **Idempotent:**
  - Postings and integration events carry an idempotency key. A replay returns the original result.
  - A replay with a different body is refused with `409`.

## Security

- **Encryption in transit:** TLS 1.2 or later everywhere (`deploy/nginx/tls.conf.example`), with HSTS.
- **Encryption at rest:** the database volume and backups are encrypted, either by the platform's volume encryption or by `BACKUP_GPG_RECIPIENT` for off-site copies.
- **Second factor for privileged users:** posting, approving, reversing, closing periods and years, changing setup, the chart, tax codes and approvals, migrating data and data protection requests all need a token from a multi-factor sign-in (`amr` contains `mfa`). Without it the API answers 403 `mfa_required`. See [backend/README.md](../backend/README.md#second-factor).
- **Tenant isolation:** PostgreSQL row-level security is forced on every tenant table, and the API connects as a role that cannot bypass it. The weekly restore test checks that this is still true.
- **Immutable records:** posted journals and the audit trail are immutable in the database itself, not only in the application. The only exception is erasing personal data for a data subject request (see [compliance.md](compliance.md#data-subject-rights)).
- **Secrets:** signing keys, database passwords, SMTP credentials, the eTIMS key and the assistant API key come from the environment or a secret store. None are in configuration files or the repository.

## Before go-live

1. **Volume test on production hardware:** the test above passed on a shared 4 vCPU machine, and it found and fixed three problems. Repeat it on the production database server, with as many peak companies as the first customers need, and record the results here.
2. **Recovery in production:** switch on WAL archiving and point-in-time recovery, and prove a recovery to a chosen time.
3. **Backup schedule:** run the nightly backup and the weekly restore test on the production schedule for two weeks, with alerts on failure.
4. **Recovery drill:** run the quarterly drill once on production infrastructure and record the measured RTO.
