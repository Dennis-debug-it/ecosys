# Ecosys Finance Module: Feature Plan

## Purpose

Ecosys Finance is a full financial management module. It runs standalone or as the financial engine of the Ecosys platform. Initial target: Kenyan SMEs and large organisations, with an architecture that supports other markets.

## Platform foundations

- Multiple companies, branches and tenants, with data isolation between them
- Fiscal years and accounting periods, with period close and controlled reopening
  - Close order: sub-ledgers (AP, AR, cash and banking, fixed assets) close before the general ledger
  - At close, each sub-ledger total is reconciled to its general ledger control account
  - Only named roles can reopen a period. Each reopening records who, when and why.
- Users, roles and permissions, with maker-checker approvals and segregation of duties
- Approval limits by transaction type and value, and delegated approvals with an audit record
- Full audit trail, and attachments on any transaction
- Multi-currency with stored exchange rates and revaluation
- Import and export of data (CSV and Excel), and PDF output for statements and invoices
- Notifications and email for reminders, approvals and statements

## Core modules

### Posting engine
- One service through which every module posts to the general ledger: AP, AR, cash and banking, fixed assets, tax and integrations
- Validates that every journal balances and writes it in a single database transaction
- Posts sub-ledger transactions to their control accounts. Control accounts accept no manual journals.
- Idempotent: each posting carries a unique source key, so a repeated request never creates a second journal
- Assigns the document number at posting, not at drafting

### General Ledger
- Chart of accounts with configurable hierarchy and account types
- Manual and system-generated journals, with double-entry validation
- Recurring and reversing journals, opening balances, year-end closing
- Accruals and prepayments, with automatic reversal or release in later periods
- Trial balance, and drill-down from the general ledger to source documents

### Accounts Payable
- Supplier master, supplier bills and credit notes
- Payment runs, full and partial payments, allocations
- Approval workflow for bills, supplier statements, ageing

### Accounts Receivable
- Customer master, invoices (manual and recurring), credit and debit notes
- Receipts, partial payments, allocations
- Customer statements, ageing, credit limits, automated payment reminders

### Cash and Banking
- Multiple bank and cash accounts, petty cash, cashbooks
- Bank statement import and matching, reconciliation
- Bank charges and transfers, cash position report
- Mobile money reconciliation (M-Pesa Paybill and Till)
  - Receipts arrive through Daraja C2B confirmation callbacks, processed idempotently by M-Pesa transaction ID
  - Receipts are matched to customers and invoices by account reference
  - Unmatched receipts go to a suspense account and a review queue for manual allocation
  - Daily reconciliation of received callbacks against the M-Pesa statement, so missed callbacks are found

### Tax
- Configurable tax codes and rates
- VAT input and output, exempt and zero-rated treatment
- Withholding VAT and withholding income tax, handled as separate regimes with separate rates, accounts and certificates
  - On payables: deduct at payment and track certificates issued
  - On receivables: record amounts withheld by customers and track certificates received, so the credit can be claimed
- Tax periods, tax reconciliation, return preparation and export
- KRA eTIMS integration as its own validated feature set
  - Invoices are signed by eTIMS when issued. An invoice is final only once eTIMS returns its signature.
  - A defined path for when eTIMS is unavailable: queue, retry and alert, with no duplicate submission
  - Credit notes reference the original signed invoice

### Budgeting and Planning
- Annual and periodic budgets by department, branch, project and contract
- Budget submission, approval and revision
- Rolling forecasts and budget-versus-actual reports with variance analysis

### Cost and Project Accounting
- Cost centres, departments and allocations, including overheads
- Project and contract budgets, with cost capture for labour, materials, transport and subcontractors
- Work-in-progress and project revenue tracking
- Profitability by customer, contract, project, work order, department and site

### Fixed Assets
- Asset register with categories, tags, location and custodian
- Capitalisation, depreciation (book and tax wear-and-tear), transfers and revaluation
- Impairment, disposal and depreciation reports

### Financial Reporting
- Profit and loss, balance sheet, cash flow and trial balance
- AR and AP ageing, VAT and tax reports, bank reconciliation
- Budget versus actual, project profitability, cost centre performance
- Filters by date range, company and branch, with drill-down and controlled access

### Financial Intelligence (later)
- Cash flow forecasting and expense anomaly detection
- Transaction categorisation suggestions and budget variance explanations
- AI-assisted queries and summaries, with human review before any posting. AI does not post or alter transactions.

## Ecosys integrations

- **HRMIS:** payroll journals, employer costs, statutory deductions
- **ServiceOps:** work-order revenue, contract billing, operational expenses
- **CMMS:** maintenance expenditure and asset-related costs
- **CRM:** customers, approved quotations, sales invoicing
- **Procurement:** purchase orders, goods received, supplier invoices and payments
- **Projects:** project budgets, costs, revenue and profitability

Every integrated transaction keeps its source system, source reference and processing status. Failed events can be retried without duplicate postings.

## Editions

| Edition | Features |
|---|---|
| Essentials | General Ledger, AP, AR, cash and banking, multi-currency, VAT, withholding tax, basic reports, core controls, data migration |
| Professional | Essentials plus budgets, fixed assets, cost centres, project accounting, expense claims, full tax reports |
| Enterprise | Professional plus consolidation, intercompany, advanced controls, integrations, financial intelligence |

All editions share one codebase. Features are switched on by subscription or licence entitlement.

## Non-negotiable design principles

- Double-entry accounting; total debits equal total credits for every posted journal
- Posted transactions are immutable. Corrections happen only by reversal.
- Tenant and company data isolation
- Transactional integrity when posting, with idempotent integration and posting
- Complete audit history
- Controlled period close and reopening
- Backups, restore testing and disaster recovery procedures: see [docs/operations.md](docs/operations.md)

## Testing accounting correctness

Automated tests run on every change and prove that:

- The trial balance balances after any sequence of postings
- A reversal nets the original journal to zero
- Replaying an integration event or posting request changes nothing
- Each sub-ledger total equals its control account balance
- Posted transactions cannot be updated or deleted

## Non-functional requirements

Each item needs a stated target before build starts. The targets, with a measured baseline, are in [docs/nfr.md](docs/nfr.md).

- Performance: response times for posting, the trial balance and the main reports
- Data volumes: transactions per month, companies per tenant and users per tenant, both expected and peak
- Availability: uptime target, maintenance windows, recovery point objective and recovery time objective
- API: a documented, versioned API for integrations and third parties, with authentication and rate limits

## First release

Editions define what is sold. This defines what is built first: the Essentials edition, in this order.

1. Platform foundations: tenants, companies, users, roles, permissions and audit trail
2. Posting engine and General Ledger, with the multi-currency data model in place
3. Accounts Receivable, Accounts Payable, VAT and withholding tax
4. Cash and Banking, including M-Pesa reconciliation
5. Migration of master data, opening balances and open items (subject to the data migration decision below)
6. KRA eTIMS integration, validated separately

## Decisions

The former open decisions are decided in [docs/decisions.md](docs/decisions.md). In summary:

- **Data migration:** first release. Staged CSV import of masters, opening balances and open items; history as monthly balances for two prior years.
- **Consolidation and intercompany:** Enterprise, later release. Intercompany counterparty on journal lines now; IAS 21 translation and eliminations later.
- **Inventory valuation:** moving weighted average by default, FIFO per item category, no LIFO. Stock ledger in Inventory; valuation postings and GRNI accrual into Finance.
- **Employee expense claims:** Professional, built on Accounts Payable.
- **Multi-currency:** Essentials, including realised and unrealised exchange differences.
- **Reporting framework:** framework-neutral ledger; IFRS for SMEs templates by default, full IFRS for Enterprise.
- **Tenant isolation:** shared database with PostgreSQL row-level security, plus application filters.
- **Money handling:** `numeric(19,4)` decimals, rounded half away from zero per currency.
- **Journal numbering:** gap-free per company, series and fiscal year, assigned at posting under a row lock.
- **Master data ownership:** CRM owns customers, Procurement suppliers, HRMIS employees, Inventory items; Finance owns the financial attributes and its own reference data.
- **eTIMS:** outbox with backoff, one eTIMS number per invoice across retries, credit notes wait for their signed original.
- **Web app sign-in:** OpenID Connect Authorization Code with PKCE against Ecosys authentication.

## Compliance

The compliance pack, [docs/compliance.md](docs/compliance.md), covers data protection, the retention schedule and the tax adviser review checklist, with a sign-off table.

- Kenyan tax compliance, including VAT, withholding tax and eTIMS. Tax rules are configurable and maintained against current legislation.
- Review by qualified accounting and tax professionals before production use. Name the reviewer and the milestone.
- Data Protection Act 2019 for personal and payroll data
  - Registration with the Office of the Data Protection Commissioner (ODPC), likely as both data controller and data processor. Confirm which registrations apply.
- Record-retention periods under Kenyan tax law: commonly five years under the Tax Procedures Act. Confirm with a tax adviser.
