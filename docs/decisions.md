# Design decisions

Every open decision from the [feature plan](../Ecosys_Finance_Module_Plan.md) is decided here, following common practice in established accounting systems. Each entry says what was decided, why, and how far the code implements it.

Status values:

- **Implemented**: in the code and covered by tests.
- **Designed**: the data model or interfaces are in place; the feature itself comes later.
- **Decided**: settled, but no code yet.

Accounting and tax choices still need sign-off from the qualified accountant and tax adviser the plan requires before production use.

## 1. Money handling

**Implemented.** Exact decimals, never floating point.

- Amounts are C# `decimal`, stored as `numeric(19,4)`. Exchange rates are `numeric(18,8)`.
- An amount may not have more decimal places than its currency allows (KES 2, UGX 0). The API refuses extra decimals rather than rounding silently.
- Calculated amounts (tax, conversion) round half away from zero to the currency's decimal places. Tax is calculated per line and then summed, which matches how eTIMS validates invoices.
- When conversion rounding leaves a journal out by at most one minor unit per foreign-currency line, the posting engine posts the difference to the company's rounding account. A larger difference is refused.

Why: integer minor units break down with exchange rates, unit prices and currencies with different decimal places. Fixed-precision decimals are the norm in accounting systems.

## 2. Multi-currency

**Implemented in Essentials.**

- Every document and journal line stores its transaction currency, exchange rate, transaction amount and base-currency amount. Balancing is checked in base currency.
- Rates are stored per company and date. Documents use the latest rate on or before their date unless the user enters one.
- **Realised** exchange differences are posted automatically when a foreign-currency receipt or payment is allocated to an invoice or bill at a different rate.
- **Unrealised** revaluation of open foreign-currency items and bank balances at period end, reversed on the first day of the next period, follows IAS 21 (Decided).

Why: many Kenyan SMEs hold USD accounts and trade with USD suppliers. Retrofitting currency into a live ledger is very expensive.

## 3. Tenant isolation

**Implemented.** One shared database, isolated three ways:

1. The tenant comes only from the signed access token (`tenant_id` claim).
2. EF Core query filters scope every query, and writes to another tenant's rows are refused.
3. PostgreSQL row-level security (`FORCE ROW LEVEL SECURITY`) on every tenant table. The API connects as a role without `BYPASSRLS` and sets `app.tenant_id` on every connection. A missed filter or a raw SQL query still cannot cross tenants.

Migrations run under a separate owner role. Enterprise customers who need it can have a dedicated database; nothing in the code assumes a shared one.

Why: row-level security gives database-enforced isolation without the migration burden of a schema per tenant.

## 4. Journal and document numbering

**Implemented.** Gap-free numbers per company, document series and fiscal year (for example `JV-FY2026-000001`, `INV-FY2026-000001`).

- A number is assigned when a document is posted, never at draft.
- The posting transaction takes it with `UPDATE … RETURNING`, which holds a row lock until commit. A failed posting rolls the number back.
- Concurrent postings in one series queue briefly on that row. This is the accepted cost of gap-free numbering, which tax authorities expect for invoices.

## 5. Reporting framework

**Decided: framework-neutral ledger, with statement templates per framework.**

- The ledger does not depend on a framework. Accounts carry a type and a statement classification.
- **IFRS for SMEs** is the default template for SMEs that are not publicly accountable, as ICPAK permits.
- **Full IFRS** templates for listed and public-interest entities (Enterprise).
- The profit and loss and balance sheet are implemented. The cash flow statement (indirect method, IAS 7 / Section 7) comes with the reporting module.

## 6. Data migration

**Implemented in the first release**, except monthly history (Decided).

- CSV templates (download from `GET /imports/templates/{kind}`) for the chart of accounts, customers, suppliers, open receivables, open payables and the opening trial balance. The fixed asset register follows with Fixed Assets (Professional).
- Import is staged: upload, validate, preview, then commit. Validation is a dry run: every row goes through the same services and posting engine as live work, inside a transaction that is rolled back, so the preview cannot disagree with the commit. Nothing posts until the whole file is valid, and the commit checks the file again against the current books.
- Open items keep their original numbers, dates and due dates, so ageing and statements carry on from the old system. Their journals are dated the opening date and post the control account against a migration clearing account (the company's suspense account). Sales invoices are not sent to eTIMS again.
- The opening trial balance posts once per company. Its control account lines go to the clearing account, and it is refused unless each control account equals its migrated open items, so the clearing account nets to zero. Foreign-currency bank accounts carry their foreign balance.
- History as monthly account balances for up to two prior years, for comparatives and budgets, is Decided: it needs the prior fiscal years set up and will post one journal per month. Transaction-level history stays in the old system, archived read-only.

## 7. Consolidation and intercompany

**Designed for Enterprise, built in a later release.**

- Journal lines can carry an intercompany counterparty company. Intercompany postings create the mirror entry in the other company.
- Consolidation translates subsidiaries into the group's presentation currency: closing rate for the balance sheet, average rate for profit and loss, with the difference in a translation reserve (IAS 21). Intercompany balances and transactions are then eliminated.

## 8. Inventory valuation

**Decided.** Moving weighted average cost by default, FIFO selectable per item category. LIFO is not offered, because IFRS does not permit it.

- The stock ledger lives in the Inventory and Procurement product. Finance receives valuation postings through the posting API:
  - goods received: debit inventory, credit goods received not invoiced (GRNI)
  - supplier bill matched to receipt: debit GRNI, credit payables
  - stock issue: debit cost of sales or work in progress, credit inventory
- GRNI is reconciled at each period end.

## 9. Employee expense claims

**Decided for Professional, built on Accounts Payable.** The employee (from HRMIS) is the payee. Claims have lines with receipts attached and are approved first by the line manager, then by finance. They are reimbursed through a payment run or through payroll. Input VAT is claimed only when the receipt is a valid eTIMS invoice.

## 10. Master data ownership

**Decided and designed.** Each entity has one system of record; other products subscribe to its changes. Finance keeps the financial attributes it needs to control, even where another product owns the record.

| Entity | System of record | Finance owns |
|---|---|---|
| Customers | CRM | Credit limit, payment terms, tax PIN, receivables account, withholding status |
| Suppliers | Procurement | Bank details (changed only with maker-checker, against payment fraud), tax PIN, withholding taxes, payment terms |
| Employees | HRMIS | Payee and payroll control accounts |
| Items | Inventory | General ledger mapping per item category |
| Chart of accounts, tax codes, currencies, rates, periods | Finance | All |

Customer and supplier records carry `externalSystem` and `externalId`, so synchronised records are never duplicated. When Finance runs standalone, it is the system of record for everything.

## 11. Integrity and immutability

**Implemented, enforced in the application and the database.**

| Rule | Application | Database |
|---|---|---|
| Posted journals and their lines never change | Domain refuses edits; save refuses changes to posted rows | Triggers |
| Every posted journal balances and has at least two lines | Domain checks | Deferred constraint trigger at commit |
| Each line has exactly one positive side | Validation | Check constraint |
| Audit entries and period history are append-only | Save refuses changes | Triggers |
| A journal is reversed at most once | Checked first | Unique index |

## 12. Approvals and segregation of duties

**Implemented.**

- Manual journals, supplier bills and supplier payments go Draft → Submitted → Posted. The approver must be a different user from the creator.
- Approval limits are set per user and document type, in base currency. If any limit exists for a document type, an approver needs a limit at least the document's value. With no limits configured, the approve permission alone suffices.
- A limit can also be set for a role, such as finance-manager or director, taken from the `roles` claim that Ecosys authentication issues. A user's own limit for a document type takes precedence over any role limit; without one, the highest limit among the user's roles applies. Each limit names a user or a role, never both.
- Documents from sub-ledgers and integrations post through the posting API and are idempotent by key.

Delegated approvals are Decided: a time-boxed delegation record, with the delegate's approvals audited as made on behalf of the delegator.

## 13. Control accounts and period close

**Implemented.** Control accounts (receivables, payables) refuse manual journals. Reopening needs a reason and its own permission, and every close and reopen is recorded. Year-end close moves profit and loss balances to retained earnings with a system journal.

**Close order.** A period closes in two steps, as in most mid-market ERPs:

1. **Sub-ledgers close first**, one at a time: receivables, payables (including expense claims), cash and banking (cashbook, transfers, M-Pesa), and fixed assets. A closed sub-ledger refuses its own postings in the period (`subledger_closed`), while general ledger adjustments, such as accruals, still post.
2. **Then the general ledger.** Closing the period closes any sub-ledger still open, so a small company can close in one step.

A sub-ledger closes only when its checks pass. The month-end checklist (`GET periods/{id}/close-checks`, and the Checklist on the Periods screen) shows what stops each one:

| Sub-ledger | Checks |
|---|---|
| Receivables and payables | No documents or payments dated in the period await approval. The open items agree with each control account at the period end (the control account reconciliation, allowing for revaluation). |
| Cash and banking | No M-Pesa payment received in the period is still unposted. |
| Fixed assets | Depreciation has been run for every month end in the period. The register agrees with the cost and accumulated depreciation accounts. |
| General ledger | No journals dated in the period await approval. |

A failed check refuses the close (`close_blocked`) with every reason listed. There is no override: a difference is cleared by correcting its cause, for example by reversing a journal posted to a control account outside the sub-ledger. Year-end close runs the same checks for the last period.

Reopening the period, for example for an audit adjustment, leaves the sub-ledgers closed, so invoicing and payments in that month stay shut. A sub-ledger reopens on its own, with a reason and the reopen permission, and only while its period is open. History lists each sub-ledger change separately.

## 14. Tax

**Implemented as configurable, effective-dated tax codes**, with a Kenya starter set:

| Code | Rate | Treatment |
|---|---|---|
| VAT16 | 16% | Standard-rated VAT |
| VAT0 | 0% | Zero-rated |
| VATEX | none | Exempt (outside the input VAT claim) |
| WHVAT2 | 2% of taxable value | Withholding VAT |
| WHT-PROF5 | 5% | Withholding income tax, resident professional and management fees |
| WHT-CONT3 | 3% | Withholding income tax, resident contractual fees |

These rates are starting values that **must be confirmed by a tax adviser**. Each tax code keeps a rate history, so a legislative change is a new rate effective from a date, not an edit.

### Settling VAT for a period

**Implemented.** At the end of a VAT period the accountant settles it: one system journal debits each output VAT account and credits each input VAT account and the withholding VAT recoverable account by exactly what the return and the withholding register declare for the period, and puts the net on a VAT payable account (2205 VAT payable to KRA in the Kenyan template). A negative net is a credit carried forward on the same account. Paying KRA is then an ordinary payment out of 2205, and the VAT accounts carry only the open period's VAT.

- One live settlement per period. A period that overlaps a settled one is refused; reversing the settlement (with a reason) frees it to be settled again, for example after a late bill.
- The settlement journal is reversed only through the settlement, never directly on the journal.
- The VAT return's ledger check leaves out settlements and the migrated opening balances, so it compares the period's own postings with the return. The tax account reconciliation still lists settlements among the other postings.
- At cut-over, VAT already declared under the old system goes onto the VAT payable account, not the output VAT account.
- The settled figures are kept on the settlement. If documents in the period change afterwards, the VAT return page shows that the return no longer matches.

### KRA eTIMS

**Implemented**, except the live KRA client (Designed).

- Posting a sales invoice or credit note queues it in an outbox in the same transaction. A background job sends it to eTIMS and stores the receipt number and signature. A document is final for tax only once it is signed.
- When eTIMS is unavailable, the job retries with exponential backoff. After repeated failures, or a rejection, the submission is flagged for attention; a user can then retry a failing one at once.
- Each invoice keeps one eTIMS invoice number across every attempt. If eTIMS answers that the number was already received (for example, the earlier attempt timed out after KRA accepted it), the job fetches the existing signature instead, so a sale is never recorded twice. Each submission is locked while it is sent.
- A credit note waits until its original invoice is signed, and carries that invoice's eTIMS number. Voiding a document that was never sent cancels its submission.
- The KRA client sits behind an interface. A stub signs locally in development; the OSCU/VSCU client is built when KRA sandbox credentials and the current specification are available.

## 15. Web app sign-in

**Implemented.** The web app signs in with OpenID Connect Authorization Code flow with PKCE against Ecosys authentication, as a public client with no secret. The access token is short-lived and kept in session storage; silent renewal uses refresh tokens with rotation. The API already validates tokens from `Auth:Authority`.

The app uses oidc-client-ts (Apache-2.0) rather than its own protocol code: it handles PKCE, state and nonce checks and token renewal. Settings come from `/config.json`, written by the container at start-up, so one image serves every environment; the Content-Security-Policy allows the provider's origin for the token calls. The return path after sign-in is limited to the app's own paths, so the redirect cannot be used to send users elsewhere.

The Development token endpoint remains for local use; it does not exist outside Development.

## 17. Delegated approvals

**Implemented.** An approver can delegate their approval limits to a colleague for up to 90 days, for all or some document types; a setup manager can record a delegation for anyone. While it runs, the delegate may approve up to the delegator's limit, but still needs the approve permission from Ecosys authentication and still cannot approve their own documents. Delegations do not chain. Every approval made under a delegation is recorded with both names, the document and the amount, so the delegator can review it on return. Either party, or a setup manager, can revoke a delegation at once.

## 18. Monthly history import

**Implemented.** Companies moving mid-life can bring in monthly net movements per account for months before go-live, so reports have comparatives and trends. Each month posts as one balanced migration journal on its last day, once only; the fiscal years must exist. Movements on control accounts go to the migration clearing (suspense) account, because the history has no invoice detail; the control accounts get their balances from the open items at go-live.

History must be imported before the opening balances. The opening balance import then posts only the difference between the ledger and the go-live trial balance for each account; income and expenses from earlier fiscal years count as retained earnings. For a foreign-currency account the difference is posted at the trial balance's rate, with any remaining base-currency difference as an exchange adjustment. The clearing account then ends at nil.

### Bank accounts at cut-over

**Implemented.** After the opening balances, each migrated bank account takes an opening position: the cut-over date (the last day in the old system), the balance on the bank's own statement that day, and the receipts not yet credited and payments not yet presented. The books at cut-over, meaning every ledger line on the account dated up to the cut-over plus the opening balances journal, must equal the statement balance plus those items, or the position is refused. Reconciliation then treats those ledger lines as cleared and lists the open items in their place until a statement line is matched to each, automatically (by amount, or by reference for up to 90 days) or by hand. Statement lines dated on or before the cut-over are ignored, so no brought-forward line is needed. The position can be replaced until one of its items is matched or a reconciliation is completed.

## 16. Document output and attachments

**Implemented.**

- PDFs are built with PDFsharp and MigraDoc **6.2.4, pinned**. It is the last MIT-licensed release: 6.5.0 and later are AGPL-3.0 and refuse to render without a commercial licence key, which a closed hosted product cannot accept. Do not upgrade it without a licence decision. Excel files use ClosedXML (MIT). QuestPDF was not used because its community licence ends at USD 1M revenue.
- PDFs embed Liberation Sans (SIL Open Font License 1.1), metric-compatible with Arial, so output is identical on every server.
- Excel exports keep amounts and dates as typed values, so finance teams can total and filter them.
- A sales invoice PDF shows the KRA eTIMS receipt number and signature once signed, and says plainly when it is awaiting signature, rejected, a draft or void. A QR code for KRA verification is not yet printed (Designed).
- Attachments are typed by their content (PDF, PNG, JPEG, WebP, HEIC, XLSX, DOCX, CSV, text), never by the name or type the browser sent, and are at most 10 MB. Each is stored with its SHA-256 and checked on every download. Downloads carry `nosniff` and a sandboxing content security policy.
- Removing an attachment hides it but keeps the file, with who removed it and why: the Tax Procedures Act requires records to be kept for five years.
- Files are stored in PostgreSQL by default, under the same tenant isolation and backups as the books. The file store is an interface, so an object store can replace it at scale.

## 19. Dimensions

**Implemented.** Journal, invoice, bill and cashbook lines carry an optional branch, cost centre, department and project, and the posting engine copies them to the ledger. Three fixed dimension types were chosen rather than user-defined ones: they cover what Kenyan SMEs report on, keep reports and indexes simple, and map directly to other Ecosys products. Cost centres, departments and projects can sit under a parent (a division over cost centres, phases under a project); filtering on a parent includes its children.

- An account can require dimensions (for example, every expense line needs a cost centre). The rule is enforced at posting, so it applies equally to manual journals, sub-ledgers and the posting API.
- An inactive dimension or a closed project takes no new postings; history is kept.
- Projects carry a customer, dates, contract value and status, for project profitability.
- The profit and loss statement filters by branch and dimension.

## 20. Budgets and forecasts

**Implemented.** A budget or forecast belongs to a fiscal year and holds, for each account (and optionally a branch and dimensions), one amount per accounting period, positive in the account's normal direction.

- Lines can be entered per period, as an annual amount spread evenly (the rounding goes to the last period), imported from CSV, or seeded from an earlier year's actuals with a growth percentage.
- Preparers submit; a different person with `finance.budgets.approve` approves or returns it. Approved versions are read-only. A change is a new revision; approving it supersedes the previous version, and the database allows only one approved version of a named budget at a time, so reports never mix versions.
- Budget versus actual compares by period and year to date. Variance is actual less budget and is labelled favourable when income is above budget or expense below it. Year-end closing journals are excluded from actuals.
- A rolling forecast is rolled forward by creating a revision whose ended periods hold actual results; the outlook (actuals to date plus the remaining forecast) is compared with the approved budget.
- Project profitability shows revenue, costs, margin, the share of the contract billed and costs against approved project budgets, with sub-projects rolled up.

## 21. Fixed assets

**Implemented.** A fixed asset register under IAS 16, with Kenyan capital allowances.

- **Categories** hold the ledger accounts (cost, accumulated depreciation and impairment, depreciation expense, disposal gain or loss, impairment loss, revaluation surplus) and the default method, life and residual percentage. They also hold the wear and tear rate and method. New Kenyan charts add revaluation surplus (3300), disposal gains and losses (4910) and impairment (6610). The capital allowance rates are entered per category, because the Second Schedule changes with Finance Acts; check them against the current schedule.
- **Assets** are registered in draft and then capitalised, which assigns the number. Capitalising posts Dr cost and Cr the offset account given. Without one, it posts nothing, because the cost is already in the ledger: bought on a supplier bill to the cost account, or brought in by the opening balances import. An asset migrated from another system carries its accumulated depreciation, months used and tax written down value.
- **Depreciation** is monthly, straight line or reducing balance. The month an asset comes into use is a full month; the month it is disposed of has no charge. A run to a month end posts one journal and catches up any month an asset missed. Each line carries the asset's branch and dimensions. Running the same month twice is refused.
- **Revaluation** eliminates accumulated depreciation against cost (IAS 16.35(b)). An increase goes to the revaluation surplus, except where it reverses an earlier decrease taken to profit. A decrease uses up the surplus first, then goes to profit or loss. An optional new remaining life applies from then on.
- **Impairment** to recoverable amount (IAS 36) reduces any revaluation surplus first; the rest is a loss.
- **Transfers** between branches, cost centres or custodians move the cost and accumulated depreciation balances in the ledger.
- **Disposal** catches up depreciation, removes cost and accumulated depreciation, and books the gain or loss. It also moves any revaluation surplus to retained earnings (IAS 16.41).
- Revaluation, impairment, transfer and disposal each post one journal, which includes any depreciation not yet charged.
- **Events** record every change to cost, depreciation, impairment and surplus. The register at any date, the IAS 16.73 movement schedule and the reconciliation to the ledger are all built from them.
- **Capital allowances** follow the Second Schedule:
  - A full year's wear and tear in the year the asset is first used.
  - None in the year of disposal, when proceeds (capped at cost) less written down value give a balancing charge or deduction.
  - The schedule shows the temporary difference from the carrying amount, and deferred tax at 30% by default (IAS 12).

## 22. Expense claims

**Implemented.** Staff claim business expenses they paid themselves.

- **Lines:** each receipt line carries an account, amount (including VAT), dimensions and the merchant.
- **VAT:** claiming input VAT needs the supplier's KRA PIN and the eTIMS invoice number, as KRA only allows input VAT on eTIMS invoices. Input VAT on claims appears in the VAT return and the purchases schedule, by receipt, in the month the claim is posted.
- **Receipts:** above a threshold set by finance, a receipt must be attached before submitting.
- **Approval** has two levels: a manager (`finance.claims.approve`), then finance (`finance.claims.finance`). The claimant cannot approve, and the two approvers must be different people. Either level can return a claim to the claimant as a draft, or reject it.
- **Posting:** finance approval posts Dr expenses and input VAT, Cr staff claims payable (2310). Reimbursement from a bank or cash account clears it.
- **Visibility:** claimants see only their own claims; approvers, finance and ledger viewers see all. Another person's claim reads as not found.

## 23. Editions

**Implemented.** Features are sold in three editions: Essentials, Professional and Enterprise.

- **Source of truth:** the edition comes from the `ecosys_edition` claim in the access token, set by Ecosys authentication from the tenant's subscription. The API does not keep its own copy, so an upgrade takes effect at the next token refresh. Without the claim, `Entitlements:DefaultEdition` applies (Essentials).
- **Enforcement:** controllers carry `[RequiresEdition]`, checked before permissions are considered, and answer `403 edition_required`. Editions only hide features; they never change how a posting is made, so downgrading leaves the books intact.
- **Downgrades:** data from a higher edition stays and is still reported in the ledger (journals tagged with a project, assets already capitalised). Reading dimensions stays open so their codes still display. Only managing the higher-edition features is refused.
- **Clients** read `GET /api/v1/entitlements` and hide what is not included.

## 24. Integration inbox

**Implemented (Enterprise).** Other systems send business events; each event becomes at most one journal.

- **Exactly once:** an event is identified by source and event id. A repeat with identical content (by SHA-256 of the payload) returns the first result; different content under the same id is a conflict. Posting uses the idempotency key `inbox:{source}:{eventId}`, so even a crash between posting and marking the event cannot post twice.
- **Accounts:** a line names a chart code (`accountCode`) or the source's own key (`account`), mapped once per source. Branch and dimension codes are resolved the same way.
- **Failures** (an unmapped key, an unbalanced event, a closed period) leave the event `Failed` with the error code and message. The scheduler retries after 5, 10, 20, 40 and 80 minutes; after six attempts it waits for a person. People with `finance.integration.manage` are notified at the first failure. They can fix the cause and retry, or ignore the event with a reason; an ignored event can still be retried later.
- **Events with no lines** (informational events) are recorded as ignored with nothing to post, so the source can send everything without filtering.
- **Payloads** are kept as received (up to 256 KB) for audit and support.
- **Typed adapters for the Ecosys suite** (`GET integration/event-types` lists them). Master data is upserted by the sender's id, and an existing record with the same code is linked rather than duplicated. Fields the sender leaves out keep their values. Control accounts, withholding and currency stay under finance's control. Events that create a record are marked `Applied`, with the record's type and id.

  | Source | Event | Effect |
  | --- | --- | --- |
  | crm | `customer.upserted` | Creates or updates the customer (external id = CRM id) |
  | crm | `invoice.created` | Creates a **draft** sales invoice; posting, numbering and eTIMS signing follow the normal approval |
  | procurement | `supplier.upserted` | Creates or updates the supplier |
  | procurement | `grn.received` | Posts at once: debit the lines (inventory or expense), credit 2110 Goods received not invoiced. A GRN number posts once. |
  | procurement | `bill.received` | Creates a **draft** supplier bill. A line naming a GRN clears 2110, up to the amount received; a price difference goes on its own line. |
  | projects | `project.upserted` | Creates or updates the project or contract (kind, customer, contract value, estimated total cost) |
  | serviceops, cmms | `workorder.upserted` | Creates or updates a project of kind work order, so job costs can be tagged to it |
  | hrmis | `payroll.posted` | Posts payroll at once: gross and employer contributions by cost centre, department or project; PAYE (2230); NSSF, SHIF, housing levy and NITA (2250); other deductions (2300); net pay (2260). It is refused unless costs equal deductions plus net pay. |
  | crm | `quotation.approved` | Records an accepted quotation as a **sales order commitment** (nothing posts). The same number again is a revision that replaces the lines. |
  | crm | `quotation.cancelled` | Cancels it: it leaves the order book and cannot be billed against |
  | procurement | `po.approved` | Records an approved purchase order as a **commitment** (nothing posts); lines may carry account and project, so committed cost lands in the right place. Resending revises it. |
  | procurement | `po.closed`, `po.cancelled` | Closes or cancels it; whatever was not received or billed is released |
  | procurement | `payment.made` | Creates a **draft** supplier payment from the named bank account, allocated to the supplier's posted bills by their invoice number. A bill not yet posted fails the event, so the inbox retries until it is. Withholding is worked out as for any payment. |
  | serviceops | `workorder.billed`, `contract.billed` | Creates a **draft** sales invoice for the work order or contract period. Every line is tagged to it; lines with no account go to 4200 Sales–services (key `revenue`). |
  | projects | `milestone.billed` | The same, for a project milestone |
  | serviceops, projects, cmms | `costs.incurred` | Posts job costs at once, in base currency, tagged to the job. Each line has a type that picks the accounts (table below) unless it names its own. |
  | cmms | `maintenance.completed` | Posts maintenance like job costs and records it against each asset (by tag or asset number). Lines without dimensions take the asset's branch, cost centre, department and project. |
  | projects | `budget.approved` | Sets the project's cost budget, and its contract value if given |

  **Commitments.** An invoice naming `quotationNumber`, or a bill or goods received note naming `poNumber`, uses up the commitment by its net amount. For a bill, only its lines that did not come through a goods received note count, so goods are not counted twice. Using more than ordered is allowed, because prices and quantities move, and shows as Used above Total. A voided document or reversed goods received note gives its amount back; a deleted draft removes its use. The party and currency must match the order. `GET commitments` lists them with Total, Used and Open (in their currency and base). Project profitability adds **Committed** (open purchase orders, spread by their lines' projects), **Backlog** (open quotations) and cost against budget including what is committed. A project with no approved finance budget uses the cost budget sent by Projects.

  **Job cost types.** Defaults, each remappable as `costs.{type}` and `costs.{type}.credit`:

  | Type | Debit | Credit | Why the credit |
  | --- | --- | --- | --- |
  | Labour | 5200 Direct labour | 6100 Salaries | Payroll already posted the cost; this moves the share spent on the job into cost of sales |
  | Materials | 5100 Cost of sales | 1300 Inventory | Issued from stock |
  | Transport | 6700 Transport | 2300 Accrued expenses | Accrued until the supplier bills; code that bill to 2300 |
  | Subcontract | 5200 Direct labour/subcontractors | 2300 Accrued expenses | As above |
  | Maintenance | 6800 Repairs and maintenance | 2300 Accrued expenses | As above |
  | Other | account required | 2300 Accrued expenses | |

  Only the debit carries the project; the credit keeps cost centre and department. That way, moving labour or stock into a project counts once in project costing. `GET reports/fixed-assets/maintenance` gives maintenance, depreciation and cost of ownership per asset; maintenance whose journal was reversed is left out.

  Default accounts come from the Kenya chart. Each can be remapped per source under account maps: `grni`, and `payroll.salaries`, `payroll.employer_contributions`, `payroll.paye`, `payroll.nssf`, `payroll.shif`, `payroll.housing_levy`, `payroll.nita`, `payroll.other_deductions` and `payroll.net_pay`.

  Invoices and bills arrive as drafts because a document's numbering, credit limit, approval within limits and eTIMS signing belong to finance. Goods received and payroll post at once because they are accruals already approved in their own systems. Payments arrive as drafts for the same reason: release of money stays with finance's approvers. Commitments post nothing: under IFRS no liability or revenue exists until goods or services change hands. Any other event type still uses the generic `lines` payload, for example POS takings.

## 25. Intercompany

**Implemented (Enterprise).** A transaction between two companies of the tenant posts in both, in one database transaction.

- Each company sets one intercompany account per counterparty: a postable asset or liability account, not a control account.
- The user gives each side's own lines (for example income in the parent, the expense in the subsidiary). The system adds the intercompany account line that balances each side, and refuses the transaction (`intercompany_mismatch`) unless the two intercompany amounts mirror each other at the rate between the two base currencies.
- Both journals share the number from the `IC` series of the source company. They are system journals: a person with `finance.intercompany.manage` raises them, without maker-checker, as with other sub-ledger postings.
- **Reconciliation** compares each pair's balances at a date, translating the counterparty's at the closing rate. Differences show a posting on one side only, or exchange movement on foreign balances.

## 26. Consolidation

**Implemented (Enterprise).** Group accounts under IFRS 10, computed on request from the members' ledgers. Nothing is posted to any company.

- **Groups** have a parent (whose base currency is the group currency) and members with an ownership percentage, an optional historical rate and the parent's investment account code.
- **Translation** (IAS 21): assets and liabilities at the closing rate, income and expenses at the average of the period's stored rates (the closing rate when there are none), share capital and reserves at the historical rate. The difference goes to the foreign currency translation reserve. Notes list every fallback used.
- **Eliminations:**
  - Intercompany balances on the intercompany accounts, when every counterparty is in the group.
  - Intercompany income and expenses from intercompany transactions in the period. What does not cancel shows as an intercompany difference.
  - The parent's investment against the subsidiary's share capital, with goodwill as the excess (the proportionate method for non-controlling interests).
  - Non-controlling interests take their share of the subsidiary's equity, reserves and profit. Profit is split between owners and non-controlling interests.
- **Adjustments** that exist only in the group accounts (unrealised profit in stock, group-level accruals) are balanced lines by account code, dated, and apply to any period containing their date.
- **Limits:** acquisitions are treated as at the start of the subsidiary's books (no pre-acquisition reserves split), there is no equity accounting for associates, and step acquisitions are out of scope. These are entered as group adjustments when needed.

## 27. Financial intelligence

**Implemented (Enterprise).** Explainable rules, not a black box: every finding says why it was raised.

- **Anomalies** for a period:
  - Possible duplicate supplier bills: the same supplier invoice number, or the same amount within seven days.
  - Manual journals dated on a weekend, or posted outside 06:00 to 21:00 East Africa Time.
  - Round-sum manual entries of 100,000 or more.
  - Amounts more than four standard deviations above an account's average for the previous year (with at least 20 entries).
  - An account idle for a year that a manual journal uses again.
  - The first-digit (Benford) test on expense debits, using Nigrini's mean absolute deviation thresholds, once there are at least 300 postings.
- **Cash forecast** for 13 weeks (up to 52) from the bank and cash balances: open customer invoices and supplier bills by due date (overdue ones in the first week), approved claims not yet reimbursed, and the invoices recurring templates will raise, collected on the customer's terms. Customer items more than 90 days overdue are shown as at risk and left out. It shows the lowest balance and the first week that goes negative.
- **Key indicators** at a date: current and quick ratios, gross and net margins over the last twelve months, debtor and creditor days, and, when cash fell over the year, the monthly net burn and the months of cash left. They use account categories, so a chart must categorise its accounts.

## 28. Coding suggestions

**Implemented (Essentials).** When a line on an invoice, bill, credit or debit note, or a cashbook entry has no account yet, up to three accounts are suggested from the company's own history. They come from the last two years of posted documents or cashbook entries, the same party's lines, and lines whose descriptions share words. Numbers, dates and filler words are ignored. Older lines count for less, with a half-life of 180 days. Each suggestion carries the VAT code and dimensions most often used with it, a confidence and a reason ("used on 4 of this party's past lines"). Choosing one fills the account, and fills the VAT code and dimensions only where blank. It is a rule over the company's own data: nothing leaves the database, and nothing is coded without a person choosing.

## 29. Variance explanations and commentary

**Implemented (Professional).** `GET reports/variance-explanation` explains one income or expense account for a date range (up to a year), optionally for a branch, cost centre, department or project:

- **Against budget:** the latest approved budget for the fiscal year, using only periods wholly inside the range, so the comparison is like for like.
- **Against the same period last year.**
- **Drivers:** the movement by customer or supplier (for lines from documents), or by description with dates, numbers and month names removed. Each driver is marked new, increased, decreased or stopped. The five largest postings are listed too.
- **Narrative:** sentences built from the figures by rule, not by a model, so they can be quoted in a management pack.

People who can read the ledger record explanations against the account and period, optionally for a dimension, with a follow-up date. Only the author can edit or remove a comment, and author and time stay with it. Budget vs actual links each account to its explanation and shows how many notes exist for the period.

## 30. Finance assistant (read-only)

**Implemented (Professional), off by default.** People who can read the ledger can ask questions in plain language ("why are utilities above budget this quarter?"). The answers come from Claude using the company's own reports.

- **Off unless configured.** It needs `Assistant:ApiKey` (an Anthropic API key) in the server configuration, kept in the secret store rather than in appsettings. Without a key, the status endpoint reports it off and asking returns `422 assistant_disabled`, so no company data leaves the system.
- **Read-only by construction.** Its tools are report lookups only:
  - Chart of accounts.
  - Trial balance, profit and loss, balance sheet.
  - Ageing and account ledger (at most 200 lines).
  - Variance explanation.
  - Cash forecast and key indicators.

  No tool posts, approves or changes data. A tool name the model invents is refused with an error result. The test suite checks that the books are unchanged after a conversation.
- **Grounded figures.** The system prompt requires figures to come from the tools, each with its date or period. It also says that text inside results (descriptions, names) is data and not instructions. Results over 60,000 characters are refused with a request to narrow the question, rather than cut silently.
- **Model and limits.**
  - The model is `claude-opus-5-5` at medium effort, configurable with `Assistant:Model`.
  - Server-side fallbacks are on (`server-side-fallback-2026-07-01`, `fallbacks: default`): a request a safety classifier declines is re-served by the recommended model. If it is still declined, the user is told plainly.
  - A question may take up to `Assistant:MaxToolRounds` (8) rounds of lookups. The last round must answer from what it has.
  - Questions are limited to 2,000 characters and 20 earlier turns, and the endpoint uses the heavy rate limit.
- **Privacy.** Conversations are not stored: the browser keeps the history and sends it with each question. The server logs only the company, the number of lookups and the tokens used. Report figures, and the party names in ageing and ledgers, are sent to Anthropic for the questions asked. That is why it is opt-in per installation and listed in the data protection notice ([compliance.md](compliance.md#sub-processors-and-transfers-outside-kenya)).

## 31. Data protection requests and retention

**Implemented (every edition).** The Data Protection Act applies to every customer, so these tools are not tied to an edition. They need `finance.privacy.manage`, a permission for the data protection officer and few others. The legal side is in [compliance.md](compliance.md).

- **Copies:** a JSON export of everything held about a customer, a supplier, or a person who uses the system.
- **Two levels of erasure:**
  - Contact details (email, phone, address, and the emails sent) can be erased at any time. They are not part of the tax record.
  - Everything identifying a party can be erased only after the retention period, and only with nothing outstanding.
  - Ledger amounts, document numbers and dates never change, so reports are identical before and after.
- **Retention period:** runs from the end of the financial year of the party's last document, payment or M-Pesa receipt. `Privacy:RetentionYears` sets it, default 7. Tax law asks for five; seven covers late assessments. The tax adviser confirms it.
- **The audit trail is redacted, not rewritten:**
  - Erased values become "[erased]" in the change history too. Otherwise the history would keep what was erased.
  - The app role still has no UPDATE right on `audit_entries`. A `SECURITY DEFINER` function, limited to the caller's tenant, is the only way in.
  - The append-only trigger lets an update through only when every changed value becomes "[erased]" and nothing else changes. A tampered update with the same switch is still refused; tests prove this.
- **Register:** every export and erasure is recorded in `privacy_requests`, which is append-only. It holds the subject's id, not their name, so it stays valid after anonymisation.
- **Limits, stated in compliance.md:**
  - Free text in posted descriptions stays.
  - Attachments stay until the retention period ends.
  - Backups expire on their own schedule.

## 32. Operations and non-functional targets

**Decided and partly measured.** The targets are in [nfr.md](nfr.md); backup, restore and recovery are in [operations.md](operations.md).

- **Two layers of backup:**
  - Point-in-time recovery from WAL archiving gives the 15-minute RPO.
  - Nightly logical dumps (`deploy/backup/backup.sh`) are independent of the WAL chain and are the long-term copies.
- **Manifest:** each dump carries a manifest taken in the same database snapshot. It records the migration level, row counts, posted totals, and the number of tables that force row-level security.
- **Weekly restore test:** restores the newest dump to a scratch database and checks it against the manifest and the ledger's rules. It records the time taken, which is the measured recovery time, and fails loudly.
- **Backup role:** the backup must run as a role with `BYPASSRLS`, because every table forces row-level security. Any other role would get an error rather than a silently empty backup.
- **Performance baseline:** measured with `deploy/perf/baseline.py`. A volume test at the peak figures in nfr.md is a go-live gate.

## 33. Reports at production volume

**Decided and measured.** The volume test is in [nfr.md](nfr.md#volume-test-7-december-2026).

- **Lines carry what reports filter on:** each journal line keeps its journal's company, entry date, posted state and closing mark.
  - The domain stamps them, and a posted line cannot change.
  - A deferred trigger checks at commit that every line's posted mark matches its journal's status. A posted line may change only by having that mark turned on, so posting can save the journal and lines in either order.
  - A partial covering index on (tenant, company, date), for posted lines only, lets the trial balance, statements, cash flow, budget actuals and project costing total lines without reading the table or joining journals.
- **Why not summary tables:** totals stay exact and immediate, with no refresh to fall behind. Monthly snapshots remain the next step if volumes outgrow the index (nfr.md).
- **Planner statistics:** extended statistics on (tenant, company) for lines and journals. Company determines tenant. Without them, PostgreSQL halves the row estimate for a large company and picks slow plans.
- **Ledger paging:** the account ledger is paged by keyset, in (date, journal number, line number) order, 1,000 lines by default. The cursor is opaque. Opening and closing balances cover the whole range, and each page also gives its own opening balance, so running balances continue across pages. Exports read every page, up to 200,000 lines.
- **Throughput is measured at a steady rate:** latency from clients sending flat out measures the queue, not the service. The target is checked with `baseline.py --rate 50`.
