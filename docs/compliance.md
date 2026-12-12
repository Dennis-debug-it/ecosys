# Compliance pack

This pack is for the people who sign off Ecosys Finance for production use:

- The data protection officer.
- A qualified tax adviser.
- The external auditor.

It says what the system does, where in the code it does it, and what each reviewer must confirm. The plan requires review by qualified accounting and tax professionals before production use. The sign-off table at the end records who reviewed what, and when.

> This pack describes our reading of the law; it is not legal advice. Where a figure or deadline is marked *confirm*, the reviewer named against it must check it against the current Act, regulations and KRA guidance before go-live.

## Data protection (Data Protection Act 2019)

### Roles and registration

**Our roles:**

- **Data processor:** Ecosys, as the SaaS provider, for each customer business's ledger. Each customer business is the data controller of its own customers', suppliers' and staff data.
- **Data controller:** Ecosys, for its own users' account data and its own billing.

**Registration with the Office of the Data Protection Commissioner (ODPC):**

- Register Ecosys as both controller and processor under the Data Protection (Registration of Data Controllers and Data Processors) Regulations 2021.
- Each customer business may need its own registration as a controller. The thresholds depend on turnover, staff numbers and sector. *Confirm current thresholds with counsel.*
- Renew the registration before it expires.

**Before go-live:**

- Designate a data protection officer and publish their contact details in the privacy notice.
- Have a data processing agreement with every customer (section 42) and with every sub-processor (below).

### Personal data held

| Data | Whose | Where in the system | Why (lawful basis) | Kept for |
|---|---|---|---|---|
| Name, KRA PIN, address, email, phone | Customers and suppliers that are individuals or sole traders | `parties` | Contract; legal obligation (tax invoices must name the buyer and, for eTIMS, carry the buyer's PIN) | Retention period |
| Supplier bank details | Suppliers | `parties`, `bank_detail_changes` | Contract (paying them) | Retention period |
| M-Pesa payer name and phone number | People paying by M-Pesa | `mpesa_transactions` | Contract; legitimate interest (matching payments) | Retention period |
| Email messages: address, subject, body | Customers | `email_messages` | Contract | Retention period, or until contact details are erased |
| Expense claims: claimant name, merchant, receipts | Staff | `expense_claims`, attachments | Contract of employment; legal obligation | Retention period |
| Payroll totals by cost category | Staff, as totals only | Journals from HRMIS | Legal obligation | Retention period |
| User ids (sign-in email) on records they made or approved | Staff using the system | Every record, `audit_entries` | Legal obligation (audit trail); legitimate interest (fraud prevention) | Retention period |
| Variance comments | Staff | `variance_comments` | Legitimate interest | Retention period |
| Integration payloads | Customers, suppliers | `integration_events` | Contract | Retention period |

**What is not held here:**

- Individual payslips and employee records stay in HRMIS. Finance receives payroll totals only (`hrmis`/`payroll.posted`).
- Card data: none. Payments come by bank and M-Pesa.

**Sensitive personal data** (section 2): none is collected by design. Free-text fields such as descriptions, references and comments could hold some if users type it in. User guidance should say not to.

### Sub-processors and transfers outside Kenya

| Sub-processor | Purpose | Data | Location | Safeguard |
|---|---|---|---|---|
| Hosting and database provider (*name at go-live*) | Running the service and backups | All | *Choose a Kenyan or approved region* | Data processing agreement. Encryption at rest and in transit. |
| Email delivery provider (*name at go-live*) | Sending invoices, statements and reminders | Recipient address, message, PDF | *Confirm* | Data processing agreement |
| Anthropic (Claude API), **only if the assistant is switched on** | Answering finance questions | Report figures, account names, and party names in ageing and ledgers, for the questions asked. No conversation is stored by Ecosys. | United States | Off by default. Each installation opts in. Data processing agreement and Anthropic's commercial terms. Cross-border transfer under sections 48 and 49: document the safeguards, and tell controllers in the privacy notice. See [decisions.md section 30](decisions.md#30-finance-assistant-read-only). |

KRA (eTIMS, iTax) and Safaricom (M-Pesa) are not sub-processors:

- KRA receives data as a statutory disclosure.
- Safaricom is an independent controller that sends us payment notifications.

### Data subject rights

People can exercise their rights under section 26: to be informed, of access, to object, to rectification and to erasure. Requests go to the data controller (the customer business). Ecosys, as processor, gives the tools. In the web app this is **Data protection** under Period end and setup. It needs the `finance.privacy.manage` permission.

**Access (a copy):**

- For a customer or supplier: `GET /privacy/parties/{id}/export` returns everything held as JSON.
  - The party record and retention status.
  - Documents and payments.
  - Emails sent to the party.
  - M-Pesa payments.
  - Bank detail changes.
  - Integration events.
  - The full change history.
- For a person who uses the system: `GET /privacy/users/export?userId=` returns:
  - Their expense claims.
  - Their comments.
  - Emails they queued.
  - Up to 5,000 actions, without the changed values (those belong to the records).
- Each export is entered in the register.

**Rectification:** edit the party as usual. The change history records old and new values.

**Erasure of contact details, at any time:**

- Applies to email, phone and address, plus the subject, body and attachments list of the emails sent to the party.
- `POST /privacy/parties/{id}/erase` with `mode: ContactDetails` and a reason.
- The name, PIN and documents stay: they are part of the tax record. Section 26 erasure gives way to a legal obligation to keep the record.

**Anonymisation, after the retention period:**

- `mode: Full` removes everything identifying the party.
  - Name, code, PIN, contact and bank details, and external link.
  - M-Pesa payer details.
  - Requested bank details.
  - Integration payloads.
  - The buyer details in eTIMS submissions. The KRA receipt number and signature stay.
- It is allowed only when both are true:
  - The retention period has passed.
  - Nothing is outstanding: no open documents, no unallocated payments, no drafts.
- Ledger amounts, document numbers and dates never change. Reports and the trial balance are identical before and after; the test suite checks this.
- `GET /privacy/erasure-candidates` lists inactive parties ready for it.

**The audit trail and the register:**

- **The audit trail:** in both modes, the erased values are also replaced with "[erased]" in the change history.
  - The audit table stays append-only.
  - The application database role cannot update it at all. A database function is the only way in, and the database checks that every changed value becomes "[erased]" and nothing else changes. See migration `PrivacyRequests`; the tests try to get round this and fail.
  - Who changed what, and when, is kept.
- **The register:** `GET /privacy/requests` lists every export, erasure and anonymisation with date, person, reason and counts.
  - It holds the subject's id, not their name.
  - It is append-only in the database.
  - Show it to the ODPC as evidence of handling requests.

**Response times:**

- The Data Protection (General) Regulations 2021 set short deadlines: as we read them, seven days for access requests and fourteen days for rectification or erasure. *Confirm with counsel.*
- Record the date each request was received in the reason, for example "Request by email received 3 March".

**Erasure is not covered in these places:**

- Free text typed into descriptions and references of posted documents and journals. These are part of the tax record. If a description names a person, the name stays until the record's retention ends.
- Attachments, such as receipts and supplier invoices. These are financial records kept for the retention period. A removed attachment is hidden from users but kept until then. A daily scheduled job then deletes its file: once the retention period has passed (the end of the calendar year of upload plus `Privacy:RetentionYears`, 7 by default) and at least `Privacy:AttachmentPurgeGraceDays` (90) after removal. The attachment record stays, with the file's name, size and SHA-256 and who removed it and why. Attachments that were never removed are source documents and are not purged.
- Backups. Erased data remains in backups until they expire (35 days nightly, longer for month-end and year-end copies). If a backup is ever restored, re-apply erasures from the register. The register records what was erased and when.

### Security measures (section 41)

Security measures, in short (details in [nfr.md](nfr.md#security)):

- Tenant isolation is enforced by the database.
- TLS everywhere, and encryption at rest.
- Role-based permissions, with maker-checker on payments, bank detail changes and journals.
- A second sign-in factor for privileged actions.
- Append-only audit trail.
- Rate limits.
- Secrets in a secret store.
- Tested backups.

A data protection impact assessment (section 31) is recommended before switching on the assistant, because it adds a transfer abroad and automated processing. A short template:

1. Purpose and the data sent.
2. Necessity: the assistant is optional, and ordinary reports give the same figures.
3. Risks: disclosure abroad, and wrong answers.
4. Measures: opt-in, read-only, no stored conversations, figures cited with periods.
5. Residual risk and sign-off.

### Personal data breaches

Under section 43, the ODPC must be told within 72 hours of becoming aware of a breach that is likely to put people at real risk of harm. The people affected must be told as soon as practicable, unless their identity cannot be established.

As a processor, Ecosys tells the affected customer businesses without delay, within 48 hours by contract, so they can meet their own 72-hour duty.

**Procedure:**

1. **Contain:** revoke the affected credentials, block the access path, preserve logs. Do not restore over evidence; see the operations runbook.
2. **Assess within 24 hours:**
   - Which tenants are affected.
   - Which records, using the audit trail and access logs.
   - Whose data.
   - Whether it was encrypted.
   - The likely harm.
3. **Notify:**
   - The customer businesses affected.
   - The ODPC within 72 hours, through the ODPC portal, with the details the Act requires.
   - The people affected, where required.
4. **Record:** keep a breach register entry, even for breaches that did not need notifying.

## Retention

| Record | Kept for | Basis | How it is enforced |
|---|---|---|---|
| Books of account: journals, ledgers, trial balances | 7 years after the end of the financial year | Tax Procedures Act 2015, section 23: at least five years. Companies Act 2015 accounting record duties. *Confirm both periods.* | Posted journals cannot be deleted (database triggers). |
| Invoices, credit and debit notes, bills, receipts, payments, eTIMS submissions | 7 years after the year of the transaction | VAT Act 2013 and Tax Procedures Act. KRA can assess back five years, or longer for fraud. | Posted documents can only be voided by reversal, never deleted. |
| Party master data | 7 years after the year of the party's last transaction | Needed to read the records above | `Privacy:RetentionYears` (default 7) decides when anonymisation is allowed. |
| Audit trail | As long as the records it describes | Evidence for the records | Append-only. Only erasure redaction is allowed. |
| Attachments | As the record they are attached to | | Removal hides them and keeps the file; after retention and a 90-day grace period, the file of a removed attachment is deleted and its record kept. |
| Email outbox | As the related document | | Contact erasure redacts it. |
| Privacy register | 7 years after the last entry | Accountability (section 25) | Append-only. |
| Nightly backups | 35 days; month-end copies 12 months; year-end copies 7 years | Recovery; record keeping | Storage lifecycle rules (operations.md) |
| Application logs | 90 days | Security monitoring | Log platform retention |

**Why seven years:**

- Section 23 of the Tax Procedures Act asks for five years.
- Seven years from the end of the financial year covers late assessments, objections and audits that start near the end of the period.
- It is the longer period commonly applied to Kenyan company records.

If the tax adviser confirms five years is enough, set `Privacy__RetentionYears=5`. A shorter period means less personal data kept, which the Data Protection Act prefers.

## Tax adviser review checklist

The reviewer is a qualified Kenyan tax adviser, named in the sign-off table. For each item, confirm the rule against current law and KRA practice, then run the listed check in a test company.

### VAT

| # | Check | Where | How to verify |
|---|---|---|---|
| V1 | Rates and treatments: VAT16 standard 16%, VAT0 zero-rated, VATEX exempt. *Confirm whether the 8% rate on petroleum products, or any other reduced rate, is needed by target customers; it is not seeded.* | `ChartTemplates.cs`; tax codes screen | Compare with the VAT Act schedules. |
| V2 | Tax point and rounding: VAT is calculated per line and rounded half away from zero to the shilling cent. The invoice total is the sum of lines. | `TradeDocument`, `Money` | Post an invoice with fractional amounts and compare with a manual calculation. |
| V3 | Credit notes reverse output VAT in the period of the credit note, and refer to the original invoice. eTIMS credit notes wait for the original's signature. | Receivables, eTIMS outbox | Raise an invoice and a credit note across two periods. Check the VAT return. |
| V4 | Input VAT is claimed only from bills with a supplier PIN. *Confirm the time limit for claiming input VAT (six months, as we read it) and whether to enforce it.* | Payables; VAT return | Post a bill without a PIN and check the VAT return warning. |
| V5 | Withholding VAT at 2% by appointed agents: the customer withholds from payments to us (recoverable 1210); we withhold when appointed (payable 2210). | `WHVAT2`; receipts and payments | Receipt from a WHVAT customer: check the 2% posts to 1210 and the certificate report. |
| V6 | The VAT return (VAT3) layout and the iTax upload file: sections, columns and date format. | `TaxReports.cs`; `/tax/vat-return`; iTax export | Upload the generated file to the iTax validation template. |
| V7 | VAT reconciliation: the control accounts (2200, 1230) agree with the VAT return, and differences are explained. | `TaxReconciliation.cs`; `/tax/reconciliation` | Month with a manual journal to 2200: the reconciliation shows the difference. |
| V8 | Foreign currency invoices: VAT is converted at the document's exchange rate. *Confirm whether KRA expects the CBK rate on the invoice date.* | Multi-currency documents | USD invoice: compare the VAT in KES with the CBK rate. |
| V9 | Bad debt relief: not automated. *Confirm whether customers need it and the conditions; until then it is done by credit note with the adviser's guidance.* | — | — |

### Withholding income tax

| # | Check | Where | How to verify |
|---|---|---|---|
| W1 | Seeded rates: 5% professional and management fees (resident), 3% contractual fees (resident). *Confirm the current rates, and which other categories target customers need: rent, non-resident rates, dividends, interest. Add them as tax codes; no code change is needed.* | `ChartTemplates.cs` | Compare with the Income Tax Act, Third Schedule. |
| W2 | Withholding is on the gross amount excluding VAT, when the payment is made (cash basis), not when the bill is posted. | Payments; `SettlementWithholding` | Pay a bill in two parts: check withholding on each part. |
| W3 | Withholding certificates and the remittance schedule by the 20th of the following month. *Confirm the due date.* | `/tax/withholdings` | Check the certificate report fields against the iTax WHT return. |

### eTIMS

| # | Check | Where | How to verify |
|---|---|---|---|
| E1 | Every sales invoice, credit note and debit note is sent to eTIMS once. It has one eTIMS number across retries. A failed submission retries with backoff and alerts after 5 attempts. | eTIMS outbox | Force failures with the stub client: no duplicate numbers. |
| E2 | Buyer PIN on invoices to VAT-registered buyers. | Customer PIN | Invoice without a PIN to a B2B customer: check the warning. |
| E3 | The live KRA client: `StubEtimsClient` signs locally until KRA sandbox credentials are available. **The live client and its certification by KRA are a go-live blocker.** | `IEtimsClient` | KRA sandbox certification. |
| E4 | Purchases: supplier eTIMS invoice numbers are captured on bills and expense claims, for input VAT evidence. | Bills, claims | Check the claim line field `EtimsInvoiceNumber`. |

### Payroll postings, from HRMIS

| # | Check | Where | How to verify |
|---|---|---|---|
| P1 | PAYE, NSSF, SHIF, the housing levy and NITA post to their liability accounts. *Confirm the current rates in HRMIS. Finance only posts the totals it receives.* | Integration adapter `payroll.posted` | Post a sample payroll: check 2230, 2250 and 2260. |
| P2 | The employer's NSSF, housing levy and NITA are expenses (6110), not deductions. | Adapter mapping | As above. |

### General

| # | Check | Where |
|---|---|---|
| G1 | Records are kept, in English, in Kenya or accessible from Kenya on KRA's request. *Confirm KRA's position on cloud hosting outside Kenya.* | Hosting choice |
| G2 | The retention period of 7 years: confirm, or set 5. | `Privacy:RetentionYears` |
| G3 | Year-end close carries income and expense to retained earnings, and the closed year can only be reopened with permission and an audit entry. | Year-end close |
| G4 | Capital allowances (wear and tear, Second Schedule to the Income Tax Act): a full year's allowance in the year of first use, straight line or reducing balance per asset category, and a balancing charge or deduction on disposal. *Confirm each category's rate and method, and the investment deduction cases, which are not modelled.* | `CapitalAllowances.cs`; `/reports/fixed-assets/capital-allowances` |

## Open items before production

The steps for the eTIMS, ODPC and tax adviser items, and what each brings back into the system, are in [external-actions.md](external-actions.md).

1. **eTIMS:** build the live KRA eTIMS client against KRA's sandbox and certify it (E3). Only the stub exists today.
2. **Registration and agreements:**
   - Register with the ODPC.
   - Name the DPO.
   - Sign data processing agreements with sub-processors and name them in the table above.
3. **Tax review:** the tax adviser completes the checklist above, and the sign-off table is filled in.
4. **Party anonymisation review:** removed attachments are now purged automatically. Anonymising parties past retention stays a decision for a person, because it needs a reason in the register: review the "Ready to anonymise" list each quarter.
5. **Privacy notice:** publish the notice for customer businesses, covering the sub-processors and the optional assistant.
6. **Volume test and production recovery:** run the volume test and the production PITR drill ([nfr.md](nfr.md#before-go-live)).

## Sign-off

| Area | Reviewer (name, qualification) | Date | Result and notes |
|---|---|---|---|
| VAT, withholding and eTIMS (checklist above) | | | |
| Accounting treatment (IFRS for SMEs templates, year-end, fixed assets, consolidation) | | | |
| Data protection (this section, the processing agreements, the impact assessment for the assistant) | | | |
| Recovery (operations.md drill on production infrastructure) | | | |
