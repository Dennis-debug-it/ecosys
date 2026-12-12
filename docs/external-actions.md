# Go-live actions outside the code

Three things stand between the code and production use that only the business can do: KRA eTIMS certification, registration with the Office of the Data Protection Commissioner (ODPC), and the tax adviser's sign-off. None of them is done. This page says, for each, what is ready, what the business must do, and what comes back into the system.

Facts about KRA and ODPC procedure below are marked *to confirm*. Procedures and portals change, and they are to be checked with KRA, the ODPC or counsel at the time, not taken from this page.

## 1. KRA eTIMS

### Where the code stands

| Part | State |
| --- | --- |
| Outbox: every posted sales invoice, credit note and debit note is queued in the same transaction, sent by a background job, and retried with backoff | Built and tested |
| One eTIMS invoice number per document across retries. A "number already received" answer fetches the existing signature, so a sale is never recorded twice | Built and tested against the stub |
| Credit notes wait for the original's signature and carry its number | Built and tested |
| Tax types: VATEX → A, VAT16 → B, VAT0 → C, held per tax code (`etims_tax_type`) | Seeded; *confirm the mapping against the current KRA specification* |
| Receipt number and signature on the invoice PDF | Built; a QR code for KRA verification is not printed yet |
| **Client that talks to KRA** | **Not built.** `StubEtimsClient` signs locally. The live client implements `IEtimsClient` (`SubmitSaleAsync`, `LookupSaleAsync`) and replaces the stub in `DependencyInjection.cs`. |

The live client is a code task. It has not been written from memory of KRA's specification, because it can only be verified against KRA's sandbox and the current specification. Both come with integrator onboarding (step 2 below). Expect about two weeks of development and sandbox testing once they are available, plus the certification test itself.

### Steps

1. **Choose the integration type with KRA** *(to confirm)*. Online sales control unit (OSCU) for a system that is always online, which suits a cloud ledger. Virtual sales control unit (VSCU) for systems that must sign offline. The outbox already handles KRA being unreachable, so OSCU is the expected choice.
2. **Apply to KRA as a third-party system integrator** for Ecosys Finance, through the KRA eTIMS onboarding process *(to confirm the current form and portal)*. Ask for the technical specification for the chosen type, sandbox access, and KRA's certification test cases.
3. **Build and test the live client** against the sandbox. It must cover device initialisation per taxpayer branch; sales, credit notes and lookups; mapping of results and errors to the outbox's retry and attention states; and the QR code on the invoice PDF. The existing outbox tests run unchanged against it.
4. **Certification test with KRA:** run KRA's test cases, record the evidence (requests, responses and the signed documents), and fix what fails.
5. **Production credentials per customer business:** each taxpayer (KRA PIN) and branch is registered for eTIMS and its device is initialised. Store the keys in the secret store, never in configuration files.
6. **Go-live:** switch `IEtimsClient` to the live client for each company once its branch is initialised. Then check the first signed invoice on KRA's invoice checker.

### What comes back into the system

- The live client, and the sandbox and production base URLs, as configuration.
- Each company's PIN, branch ID and device key, in the secret store.
- The certification letter or reference, filed with the compliance pack. Item E3 in the [tax adviser checklist](compliance.md#etims) is then closed.

## 2. ODPC registration

[compliance.md](compliance.md#roles-and-registration) sets out the roles: Ecosys is the processor for its customers' data, and the controller for its own users and accounts. It also covers the measures, the register of processing, data subject rights and breach handling. Registration itself is the business's step.

### Details the application asks for, and where they are

The Data Protection Act 2019, section 19(2), lists what an application must describe *(confirm against the current online form)*:

| Asked for | Answer is in |
| --- | --- |
| Description of the personal data processed | [compliance.md, "Personal data held"](compliance.md#personal-data-held) |
| Purposes of the processing | Same section: accounting, tax compliance, payment and collection |
| Categories of data subjects | Customers' and suppliers' contacts, employees making expense claims, users of the system |
| Recipients, and transfers outside Kenya with their safeguards | [compliance.md, "Sub-processors and transfers"](compliance.md#sub-processors-and-transfers-outside-kenya). Fill in the hosting region and sub-processors before applying. |
| Risks, safeguards and security measures | [compliance.md, "Security measures"](compliance.md#security-measures-section-41), [nfr.md, "Security"](nfr.md#security) |
| Retention | [compliance.md, "Retention"](compliance.md#retention): 7 years by default, purged automatically |
| Contact details, and the data protection officer if one is named | To fill in |

### Steps

1. **Fill in the gaps above:** hosting region, sub-processors with signed data processing agreements, and the DPO's name.
2. **Register Ecosys** as controller and processor on the ODPC portal, and pay the fee for its size *(confirm the current fee band)*. Keep the certificate and renew it before it expires.
3. **Tell customer businesses** that they may need their own registration as controllers, depending on their size and sector *(thresholds to confirm with counsel)*. Do this in the onboarding material and the privacy notice.
4. **Publish the privacy notice:** sub-processors, the optional assistant, rights and contact details.

### What comes back into the system

Nothing in the code. File the certificate number and expiry date in the sign-off table in compliance.md, with a reminder to renew.

## 3. Tax adviser sign-off on the starting rates

The [tax adviser review checklist](compliance.md#tax-adviser-review-checklist) lists each rule, where it is in the code, and how to check it. These are the rates every new company starts with:

| Code | Meaning | Rate | Posts to (sales / purchases) | eTIMS type |
| --- | --- | --- | --- | --- |
| VAT16 | VAT standard rate | 16% | 2200 output VAT / 1230 input VAT | B |
| VAT0 | VAT zero-rated | 0% | 2200 / 1230 | C |
| VATEX | VAT exempt | none | none | A |
| WHVAT2 | Withholding VAT, by appointed agents | 2% | 1210 recoverable / 2210 payable | n/a |
| WHT-PROF5 | Withholding income tax: professional and management fees, resident | 5% | 1220 recoverable / 2220 payable | n/a |
| WHT-CONT3 | Withholding income tax: contractual fees, resident | 3% | 1220 recoverable / 2220 payable | n/a |

Not seeded: the 8% rate on petroleum products, other withholding categories (rent, non-resident, dividends, interest), and investment deductions. Any of these can be added as a tax code without a code change, if the adviser says target customers need it.

### Steps

1. **Engage a qualified Kenyan tax adviser** and give them compliance.md, this page and a test company. Load the test company with `deploy/perf/volume.py --scale 0.01 --other-tenants 0 --expected-companies 0` for realistic volumes, plus the checklist's own scenarios.
2. **The adviser works through V1–V9, W1–W3, E1–E4, P1–P2 and G1–G4**, confirming each rule or giving the change.
3. **Apply the changes:** rates and new codes in the tax codes screen (dated, so history keeps its old rate), and rules in code if any are needed.
4. **Sign off:** fill in the adviser's name, qualification, date and result in the [sign-off table](compliance.md#sign-off).

### What comes back into the system

Rate changes as dated tax rates, any new tax codes, `Privacy__RetentionYears` if the adviser confirms 5 years, and the signed table.
