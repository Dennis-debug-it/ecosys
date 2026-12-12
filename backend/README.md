# Ecosys Finance: back end

ASP.NET Core 10 REST API with EF Core 10 and PostgreSQL 16. It covers all three editions. Essentials:

- Platform core: tenants (isolated by PostgreSQL row-level security), companies, branches, currencies and rates, approval limits and the audit trail
- General ledger: chart of accounts from a Kenyan template, fiscal years and periods with close in order (sub-ledgers first, after their reconciliation checks), reopen and year-end close, journals with maker-checker approval, the posting engine, reversals, the trial balance, profit and loss, balance sheet and account ledgers
- Accounts receivable and payable: customers and suppliers, invoices, bills, credit notes, receipts, payments and payment runs, allocations with realised exchange differences, statements, ageing and control-account reconciliation, credit limits, supplier bank detail changes under maker-checker
- Tax: effective-dated tax codes, VAT, withholding VAT and withholding income tax
- Cash and banking: bank and cash accounts, transfers, cashbook entries, statement import, matching and reconciliation, the cash position, and M-Pesa C2B receipts
- KRA eTIMS: invoices and credit notes signed through an outbox, with retries and no duplicate submission
- Data migration: staged CSV or Excel (.xlsx) import of masters, open items and the opening trial balance. Every upload (imports, bank statements, budgets) takes either format; a workbook's first visible sheet is read, and errors name the Excel row.

Professional adds dimensions (cost centres, departments, projects), budgets and forecasts, fixed assets with capital allowances, expense claims and project profitability. Enterprise adds intercompany transactions, group consolidation, the integration inbox and financial intelligence (anomaly checks, a 13-week cash forecast and key indicators).

Design decisions are recorded in [docs/decisions.md](../docs/decisions.md).

## Projects

| Project | Role |
|---|---|
| `src/Ecosys.Finance.Domain` | Entities and accounting rules. No database or web dependencies. |
| `src/Ecosys.Finance.Infrastructure` | EF Core context, migrations, services, posting engine, reports. |
| `src/Ecosys.Finance.Api` | Controllers, authentication, permissions, error mapping. |
| `tests/Ecosys.Finance.Domain.Tests` | Unit tests of the accounting rules. |
| `tests/Ecosys.Finance.IntegrationTests` | The API in memory against a real PostgreSQL database. |

## Run locally

You need the .NET 10 SDK and PostgreSQL 16, or Docker.

With Docker, from the repository root:

```bash
docker compose up -d --build
```

Without Docker, with PostgreSQL on localhost:5432 (user `postgres`, password `postgres`):

```bash
dotnet run --project src/Ecosys.Finance.Api
```

In Development the API applies migrations on startup and serves the OpenAPI document at `/openapi/v1.json`.

The web app is in [`frontend/`](../frontend/README.md). With the API running on port 8080, start it with `npm run dev` there.

### Background jobs

Three hosted services run in the API process unless `BackgroundJobs:Enabled` is `false`:

- **eTIMS outbox**: sends queued invoices and credit notes to KRA, retrying with backoff. Until KRA sandbox credentials are available, `StubEtimsClient` signs locally; replace the `IEtimsClient` registration to go live.
- **M-Pesa retry**: posts C2B payments that were stored but could not be posted when they arrived (a closed period, a missing setting, a database error).
- **Scheduler**: every minute, for each tenant, runs recurring journals and invoices, payment reminders, the email outbox, the integration inbox, and attachment retention (deletes the files of removed attachments past the retention period and a 90-day grace period, keeping their records).

Run several API instances with the jobs enabled on one of them, or on all: each job locks an item's row before working on it, so nothing is processed twice.

## Test

The integration tests create a temporary database per test class and drop it afterwards. They connect to localhost as `postgres` unless `ECOSYS_TEST_DB` says otherwise.

```bash
dotnet test
```

## Try it

The Development environment has a token endpoint. Use it in place of Ecosys authentication. Through Docker the base URL is http://localhost:8080; with `dotnet run` it is http://localhost:5219.

```bash
curl -s -X POST http://localhost:8080/dev/token -H 'content-type: application/json' -d '{"tenantId":"7d0c6a52-9a59-4a8e-9a43-5c1d3f2b8e11","userId":"dev@example.test"}'
```

Send the returned `access_token` as `Authorization: Bearer <token>`. By default the token carries every permission. Pass `"permissions": [...]` to try narrower roles.

## Authentication and permissions

In production, set `Auth:Authority` to the Ecosys authentication server (OpenID Connect). Tokens must carry:

- `sub`: the user
- `tenant_id`: the tenant, as a UUID. Every query and write is scoped to it.
- `permission`: one claim per permission. `finance.*` grants them all.
- `amr`: how the user signed in (RFC 8176). Privileged permissions need `mfa` in it; see below.

| Permission | Allows |
|---|---|
| `finance.ledger.view` | Read companies, accounts, journals, documents, banking and reports |
| `finance.setup.manage` | Companies, branches, exchange rates, fiscal years, approval limits, M-Pesa endpoints |
| `finance.accounts.manage` | Chart of accounts |
| `finance.tax.manage` | Tax codes and rates, eTIMS settings and retries, VAT settlements |
| `finance.journals.create` | Create, edit, submit and delete draft journals |
| `finance.journals.approve` | Post or return submitted journals |
| `finance.journals.reverse` | Reverse posted journals |
| `finance.periods.close` | Close periods |
| `finance.periods.reopen` | Reopen periods |
| `finance.yearend.close` | Close and reopen fiscal years |
| `finance.receivables.manage` | Customers, sales invoices and credit notes, receipts and allocations |
| `finance.receivables.credit-override` | Post a sales invoice over the customer's credit limit |
| `finance.payables.manage` | Suppliers; prepare bills, credit notes, payments and payment runs |
| `finance.payables.approve` | Approve and post supplier documents and payments; approve supplier bank detail changes |
| `finance.cash.manage` | Bank accounts, transfers, cashbook entries, statement import and matching, M-Pesa review |
| `finance.cash.reconcile` | Complete a bank reconciliation; set a bank account's opening position |
| `finance.migration.manage` | Data migration imports |
| `finance.postings.system` | Use the posting API (for integrations) |
| `finance.audit.view` | Read the audit trail |
| `finance.attachments.manage` | Attach and remove supporting documents |
| `finance.dimensions.manage` | Cost centres, departments, projects and the dimensions accounts require |
| `finance.budgets.manage` | Prepare, import, submit, revise and roll forward budgets and forecasts |
| `finance.budgets.approve` | Approve or return budgets and forecasts (not one the user prepared or submitted) |
| `finance.assets.manage` | Asset categories and the register: capitalise, depreciate, revalue, impair, transfer, dispose |
| `finance.claims.submit` | Make and submit one's own expense claims and attach receipts |
| `finance.claims.approve` | Manager approval of expense claims; return or reject |
| `finance.claims.finance` | Finance approval and posting of expense claims, reimbursement, claim settings |
| `finance.integration.manage` | Review, retry and ignore integration inbox events; map source account keys |
| `finance.intercompany.manage` | Intercompany accounts and transactions |
| `finance.consolidation.manage` | Consolidation groups and group adjustments |
| `finance.allocations.manage` | Overhead allocation rules, and running them |
| `finance.privacy.manage` | Data subject requests: copies, contact erasure, anonymisation after the retention period, the register |

### Editions

The `ecosys_edition` claim (`Essentials`, `Professional` or `Enterprise`) decides which features a token can use. A token without it gets `Entitlements:DefaultEdition` (Essentials unless configured). A route above the edition answers `403` with code `edition_required`, whatever the permissions. `GET /api/v1/entitlements` returns the edition and its feature keys, so a client can hide what is not included. Reading dimensions stays open in every edition, so lines tagged earlier still show their codes.

| Edition | Features |
|---|---|
| Essentials | Ledger, receivables, payables, cash and banking, tax, eTIMS, period end, reports, exports, imports, `suggestions` |
| Professional | `dimensions`, `budgets`, `fixed-assets`, `expense-claims`, `project-accounting`, `variance-analysis`, `assistant` |
| Enterprise | `intercompany`, `consolidation`, `integration-inbox`, `intelligence` |

### Second factor

Privileged permissions need a sign-in with a second factor: the token's `amr` claim must include `mfa` (RFC 8176). A token from a password-only sign-in can still read, enter and submit, but is refused with 403 and code `mfa_required` when it posts, approves or changes controls. The web app shows the message, and the user signs in again with their authenticator.

Privileged by default: `finance.setup.manage`, `finance.accounts.manage`, `finance.tax.manage`, `finance.journals.approve`, `finance.journals.reverse`, `finance.periods.close`, `finance.periods.reopen`, `finance.yearend.close`, `finance.receivables.credit-override`, `finance.payables.approve`, `finance.cash.reconcile`, `finance.migration.manage`, `finance.revaluation.run`, `finance.budgets.approve`, `finance.claims.finance`, the integration inbox, `finance.intercompany.manage`, `finance.consolidation.manage`, `finance.allocations.manage` and `finance.privacy.manage`. System postings (`finance.postings.system`) are not, because integrations sign in as services.

Settings: `Auth:RequireMfa` (default `true`), `Auth:MfaPermissions` to replace the list, and `Auth:MfaAmrValues` (default `["mfa"]`) if the identity provider reports a second factor another way. The development token carries `mfa` unless the request sends `"mfa": false`.

## API

All routes are under `/api/v1`. Company routes are under `/api/v1/companies/{companyId}`.

| Method and route | Purpose |
|---|---|
| `GET /currencies` | Currencies and their decimal places |
| `GET, POST /companies`; `GET, PUT /companies/{id}`; `PUT …/settings` | Companies, created from a chart template (`GET /companies/templates`). Settings name the control, retained earnings, exchange difference, suspense and rounding accounts, and withholding VAT agent status. |
| `GET, POST …/branches`; `PUT …/branches/{id}` | Branches |
| `GET, POST …/exchange-rates` | Stored rates into the base currency |
| `GET, PUT …/approval-limits`; `DELETE …/approval-limits/{id}` | Approval limits per user or role and document type (send `userId` or `role`; a user's own limit beats a role limit) |
| `GET, POST …/approval-delegations`; `POST …/approval-delegations/{id}/revoke`; `GET …/approval-delegations/approvals` | Absence cover: delegate approval limits for up to 90 days; approvals made under a delegation |
| `GET, POST …/tax-codes`; `PUT …/tax-codes/{id}`; `POST …/rates` | Tax codes with effective-dated rates |
| `GET, POST …/accounts`; `GET, PUT …/accounts/{id}`; `GET …/ledger?from=&to=&after=&limit=` | Chart of accounts and account postings. The ledger comes a page at a time (1,000 lines by default, 5,000 at most); pass `nextCursor` as `after` for the next page. |
| `GET, POST …/fiscal-years`; `POST …/fiscal-years/{id}/close`, `/reopen` | Fiscal years with monthly periods; year-end close |
| `POST …/periods/{id}/close`, `/reopen`; `GET …/history`, `…/close-checks`; `POST …/periods/{id}/subledgers/{Receivables\|Payables\|Cash\|FixedAssets}/close`, `/reopen` | Period control. Sub-ledgers close first, each after its checks; closing the period closes the rest. See decision 13. |
| `GET, POST …/journals`; `GET, PUT, DELETE …/journals/{id}`; `POST …/submit`, `/return`, `/post`, `/reverse` | Manual journals, approval and reversal |
| `POST …/postings` | Posting API for sub-ledgers and Ecosys products. Idempotent by `idempotencyKey`. |
| `…/customers`, `…/suppliers`: `GET, POST`; `GET, PUT /{id}`; `GET /{id}/statement` | Parties and statements |
| `…/suppliers/{id}/bank-detail-changes`: `GET, POST`; `POST /{changeId}/approve`; `DELETE /{changeId}` | Supplier bank details under maker-checker |
| `…/sales-invoices`, `…/sales-credit-notes`, `…/bills`, `…/supplier-credit-notes` | `GET, POST`; `GET, PUT, DELETE /{id}`; `POST /{id}/submit`, `/return`, `/post`, `/void`; `GET, POST /{id}/allocations` |
| `…/receipts`, `…/payments` | `GET, POST`; `GET /{id}`; `POST /{id}/void`; `GET, POST /{id}/allocations`. Payments also `DELETE`, `/submit`, `/return`, `/post`. |
| `POST …/payment-runs` | Draft payments for the bills due by a date |
| `…/receivables`, `…/payables`: `GET /ageing`, `GET /reconciliation`, `POST /allocations/{id}/reverse` | Ageing, sub-ledger to control account reconciliation |
| `…/bank-accounts`: `GET, POST`; `GET, PUT /{id}`; `GET /position` | Bank and cash accounts, cash position |
| `…/bank-accounts/{id}/statements`, `/statement-lines`, `/auto-match`, `/{lineId}/match`, `/{lineId}/book` | Statement import (CSV or Excel) and matching |
| `…/bank-accounts/{id}/reconciliation`; `GET, POST …/reconciliations` | Reconciliation preview and completion |
| `GET, PUT …/bank-accounts/{id}/opening-position` | A migrated account's position at cut-over: the bank's balance and items not yet through the bank; match a statement line to an item with `openingItemId` |
| `GET, POST …/transfers`; `POST …/transfers/{id}/void` | Transfers between bank and cash accounts |
| `GET, POST …/cashbook-entries`; `GET …/{id}`; `POST …/{id}/void` | Bank charges, petty cash and other direct entries |
| `…/mpesa`: `GET, POST /endpoints`; `DELETE /endpoints/{id}`; `GET /transactions`; `POST /transactions/{id}/assign` | M-Pesa Paybill and Till, review queue |
| `POST /mpesa/c2b/{secret}/validation`, `/confirmation` | Daraja C2B callbacks (no token; the secret is in the URL) |
| `…/etims`: `GET, PUT /settings`; `GET /status`; `GET /submissions`; `POST /submissions/{id}/retry` | KRA eTIMS |
| `…/imports`: `GET /templates/{kind}?format=csv\|xlsx`; `POST ?kind=&openingDate=`; `GET`; `GET /{id}`; `POST /{id}/commit`, `/discard` | Data migration. Kinds: `Accounts`, `Customers`, `Suppliers`, `MonthlyHistory`, `OpenReceivables`, `OpenPayables`, `OpeningBalances`, in that order. |
| `GET …/reports/trial-balance?asOf=&from=`, `…/profit-and-loss?from=&to=`, `…/balance-sheet?asOf=` | Financial statements |
| `GET …/reports/cash-flow?from=&to=` | Statement of cash flows (indirect method) |
| `…/recurring-journals`: `GET, POST`; `GET, PUT, DELETE /{id}`; `GET /{id}/journals`; `POST /{id}/approve`, `/pause`, `/resume`, `/end`; `POST /run-due` | Recurring journals; manual journals also take `autoReverseOn` for accruals |
| `…/revaluations`: `GET`; `GET /preview?asOf=`; `POST /{asOf}` | Unrealised exchange revaluation, reversed the next day |
| `…/tax`: `GET /vat-return?from=&to=`; `GET /vat-return/{ledger}?format=csv`; `GET /withholdings`; `PUT /withholdings/{id}/certificate` | VAT return, iTax VAT3 schedules, withholding certificate register |
| `…/tax/vat-settlements`: `GET ?from=&to=`; `GET /{id}`; `POST`; `POST /{id}/reverse` | Settle a VAT period onto the VAT payable account, and reverse it to settle again |
| `…/recurring-invoices`: `GET, POST`; `GET, PUT, DELETE /{id}`; `GET /{id}/invoices`; `POST /{id}/pause`, `/resume`, `/end` | Recurring invoices, optionally emailed |
| `GET, PUT …/reminders/settings`; `GET …/reminders` | Payment reminder stages and the reminder log |
| `POST …/sales-invoices/{id}/send`, `…/sales-credit-notes/{id}/send`, `…/customers/{id}/send-statement` | Email a document or statement (PDF attached) |
| `GET …/emails`; `POST …/emails/{id}/retry`, `/cancel` | Email outbox |
| `GET /notifications`; `POST /notifications/read`, `/read-all` | In-app notifications for the signed-in user |
| `GET …/exports/{report}.{pdf\|xlsx}` | Reports as PDF or Excel: `trial-balance`, `profit-and-loss`, `balance-sheet`, `cash-flow`, `ageing`, `vat-return`, `withholdings`, `account-ledger` |
| `GET …/{documents}/{id}/pdf`; `GET …/customers/{id}/statement.pdf` | Tax invoice, credit note or bill as PDF; party statement PDF |
| `GET, POST …/attachments`; `GET …/attachments/{id}/content`; `POST …/attachments/{id}/remove` | Supporting documents (PDF, images, Office, CSV; 10 MB). Removal keeps the file for the retention period. |
| `…/dimensions`: `GET ?type=`, `POST`; `GET, PUT /{id}`; `PUT /{id}/project`; `GET, PUT /rules` | Cost centres, departments and projects; accounts that require them. Lines take `costCentreId`, `departmentId`, `projectId`. |
| `…/budgets`: `GET ?fiscalYearId=&kind=`, `POST`; `GET, PUT, DELETE /{id}`; `GET /template.csv`, `/template.xlsx`; `POST /{id}/import`, `/submit`, `/return`, `/approve`, `/revise`, `/roll-forward` | Budgets and forecasts by account, period and dimension |
| `GET …/reports/budget-vs-actual?budgetId=&throughPeriod=`, `…/rolling-forecast?forecastId=&asOf=`, `…/project-profitability?from=&to=` | Planning reports. Budget vs actual and the profit and loss take `branchId`, `costCentreId`, `departmentId`, `projectId`. |
| `…/asset-categories`: `GET, POST`; `PUT /{id}` | Asset categories: accounts, depreciation defaults, wear and tear rate |
| `…/fixed-assets`: `GET ?status=&categoryId=`, `POST`; `GET, PUT, DELETE /{id}`; `GET /{id}/history`; `POST /{id}/capitalise`, `/revalue`, `/impair`, `/transfer`, `/dispose` | Fixed asset register |
| `GET …/fixed-assets/depreciation/preview?monthEnd=`; `POST …/fixed-assets/depreciation`; `GET …/fixed-assets/depreciation` | Monthly depreciation runs |
| `GET …/reports/fixed-assets/register?asOf=`, `/movements?from=&to=`, `/reconciliation?asOf=`, `/capital-allowances?fiscalYearId=&taxRatePercent=` | Asset register, IAS 16 movement schedule, register to ledger check, wear and tear and deferred tax |
| `…/expense-claims`: `GET ?status=&mine=`, `POST`; `GET, PUT, DELETE /{id}`; `POST /{id}/submit`, `/approve`, `/finance-approve`, `/return`, `/reject`, `/pay`; `GET, POST /{id}/receipts`; `GET /{id}/receipts/{attachmentId}`; `GET, PUT /settings` | Staff expense claims |
| `POST …/integration/events` (`finance.postings.system`) | Receive an event: `202` when new, `200` with `duplicate: true` when the same source and event id arrive again, `409 event_conflict` when they arrive with different content |
| `GET …/commitments?kind=&asOf=&openOnly=`; `GET /{id}` | Accepted quotations and purchase orders with Total, Used and Open, and each use (Enterprise) |
| `GET …/reports/fixed-assets/maintenance?from=&to=` | Maintenance from CMMS, depreciation and cost of ownership per asset |
| `GET …/integration/events?status=&source=`; `GET /{id}`; `POST /{id}/retry`, `/ignore`; `GET …/integration/summary`; `GET, PUT …/integration/account-maps`; `DELETE /{id}` | Integration inbox |
| `GET, PUT …/intercompany/accounts`; `GET, POST …/intercompany/transactions`; `GET /{id}` | Intercompany accounts and transactions, posted to both companies at once |
| `GET /intercompany/reconciliation?asOf=` | Intercompany balances of every pair of companies, with differences |
| `/consolidation-groups`: `GET, POST`; `GET, PUT /{id}`; `GET, POST /{id}/adjustments`; `DELETE /{id}/adjustments/{adjustmentId}`; `GET /{id}/consolidation?from=&to=` | Consolidation groups, group-only adjustments, the consolidated trial balance and summary |
| `GET …/intelligence/anomalies?from=&to=`, `/cash-forecast?asOf=&weeks=`, `/indicators?asOf=` | Anomaly findings with the first-digit test, cash forecast, key indicators |
| `GET /entitlements` | The caller's edition and features |
| `GET /audit?entityType=&entityId=` | Audit trail |
| `GET …/privacy/parties/{id}/export`; `GET …/privacy/users/export?userId=` | Data subject access: everything held about a customer, supplier or user, as JSON (`finance.privacy.manage`). |
| `GET …/privacy/parties/{id}/retention`; `POST …/privacy/parties/{id}/erase` | Retention status; erase contact details (`ContactDetails`, any time) or anonymise (`Full`, after the retention period, nothing outstanding). |
| `GET …/privacy/erasure-candidates`; `GET …/privacy/requests` | Parties ready to anonymise; the register of requests. |

Errors are RFC 9457 problem responses with a stable `code`, such as `unbalanced`, `period_closed`, `subledger_closed`, `close_blocked`, `segregation_of_duties`, `control_account` or `idempotency_key_reused`.

### Posting from another Ecosys product

```json
POST /api/v1/companies/{companyId}/postings
{
  "idempotencyKey": "hrmis-payroll-2026-11",
  "sourceSystem": "HRMIS",
  "sourceReference": "PAYRUN-2026-11",
  "entryDate": "2026-11-30",
  "description": "November payroll",
  "lines": [
    { "accountId": "…", "debit": 1250000, "credit": 0 },
    { "accountId": "…", "debit": 0, "credit": 1250000 }
  ]
}
```

The first call returns `201 Created`. A retry with the same key and content returns `200 OK` with the same journal. The same key with different content returns `409 idempotency_key_reused`. A line without `currencyCode` is in the base currency. A foreign-currency line without `exchangeRate` uses the stored rate for the entry date.

### Sending events to the integration inbox (Enterprise)

A system that does not know the chart of accounts sends its own account keys; finance maps each key once. An event that cannot post waits in the inbox, is retried on a backoff, and can be retried by hand after the fix.

```json
POST /api/v1/companies/{companyId}/integration/events
{
  "source": "pos",
  "eventId": "Z-2026-03-02-TILL1",
  "eventType": "pos.day-end",
  "payload": {
    "date": "2026-03-02",
    "description": "Till 1 day sales",
    "lines": [
      { "accountCode": "1130", "debit": 11600, "credit": 0 },
      { "account": "SALES-GOODS", "debit": 0, "credit": 10000, "costCentreCode": "SHOP1" },
      { "accountCode": "2200", "debit": 0, "credit": 1600 }
    ]
  }
}
```

### Typed events from the Ecosys suite

`GET /integration/event-types` lists the typed events. They are:

- **CRM:** `customer.upserted`, `invoice.created`, `quotation.approved`, `quotation.cancelled`.
- **Procurement:** `supplier.upserted`, `po.approved`, `po.closed`, `po.cancelled`, `grn.received`, `bill.received`, `payment.made`.
- **Projects:** `project.upserted`, `budget.approved`, `milestone.billed`, `costs.incurred`.
- **ServiceOps:** `workorder.upserted`, `workorder.billed`, `contract.billed`, `costs.incurred`.
- **CMMS:** `workorder.upserted`, `costs.incurred`, `maintenance.completed`.
- **HRMIS:** `payroll.posted`.

Customers, suppliers and projects are keyed by the sender's own id or code. Invoices, bills and supplier payments arrive as drafts. Goods received notes, job costs, maintenance and payroll post at once. Accepted quotations and purchase orders post nothing; they are commitments that documents naming them use up. See docs/decisions.md section 24 for each payload's effect and default accounts.

```json
{ "source": "procurement", "eventId": "po-5521-r1", "eventType": "po.approved",
  "payload": { "number": "PO-5521", "partyId": "SUP-42", "date": "2026-03-02",
    "lines": [{ "description": "Cable drums", "quantity": 10, "unitPrice": 12000, "accountCode": "5100", "projectCode": "BERTH-7" }] } }

{ "source": "cmms", "eventId": "mwo-88", "eventType": "maintenance.completed",
  "payload": { "reference": "MWO-88", "date": "2026-03-25", "assetTag": "GEN-01",
    "lines": [{ "type": "Maintenance", "amount": 7000, "description": "500-hour service" },
              { "type": "Materials", "amount": 3000, "description": "Filters" }] } }
```

```json
POST /api/v1/companies/{companyId}/integration/events
{
  "source": "hrmis",
  "eventId": "payroll-2026-03",
  "eventType": "payroll.posted",
  "payload": {
    "payrollId": "PR-2026-03", "date": "2026-03-31",
    "costs": [{ "gross": 100000, "employerContributions": 3660, "costCentreCode": "OPS" }],
    "paye": 20000, "nssf": 4320, "shif": 2750, "housingLevy": 3000, "nita": 50, "netPay": 73540
  }
}
```

### Finance assistant (optional)

The read-only assistant is off until an Anthropic API key is configured. Put it in the secret store or an environment variable, never in a committed appsettings file:

```bash
export Assistant__ApiKey=...            # turns the assistant on
export Assistant__Model=claude-opus-5-5 # the default
```

The server must reach `api.anthropic.com`. Questions go to `POST /assistant/ask`, and `GET /assistant/status` says whether it is on.

### Backups and restore

`deploy/backup/backup.sh` writes a compressed dump, a checksum and a manifest; `restore.sh` restores one into a new database; `restore-test.sh` restores the newest into a scratch database and checks it. They run as a role with `BYPASSRLS`. Schedules, point-in-time recovery and the disaster recovery runbook are in [docs/operations.md](../docs/operations.md).

```bash
PGHOST=localhost PGUSER=postgres PGDATABASE=ecosys_finance BACKUP_DIR=./backups ../deploy/backup/backup.sh
```

```bash
PGHOST=localhost PGUSER=postgres BACKUP_DIR=./backups ../deploy/backup/restore-test.sh
```

## Migrations

```bash
dotnet tool restore
dotnet ef migrations add <Name> --project src/Ecosys.Finance.Infrastructure --startup-project src/Ecosys.Finance.Api --output-dir Persistence/Migrations
```

CI fails if the model has changes without a migration.
