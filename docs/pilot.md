# Pilot pack

The plan's step 7 is a pilot with realistic transactions and opening balances before anyone relies on the system. `deploy/pilot/pilot.py` runs one such pilot end to end through the API and checks every figure against numbers it works out on its own. Its reports are what an accountant reviews before go-live.

## The company

Mlima Facilities Ltd (made up) maintains buildings and data centres in Nairobi. It moves from an old system on 1 January 2026 and trades for the first quarter.

| | What the pilot does |
|---|---|
| **Migration** | Imports 3 customers (one an appointed withholding VAT agent), 3 suppliers (one a consultant subject to 5% withholding tax), 2 open invoices, 1 open bill and the trial balance at 31 December 2025, then records the bank's position at cut-over: a December rent cheque that KCB had not yet paid. |
| **Sales** | Monthly maintenance invoices at 16% VAT, one ad hoc repair. Customers pay the previous month's invoice; the agent deducts 2% withholding VAT; one customer pays part; one pays by M-Pesa. |
| **Purchases** | Rent and materials bills entered by the accountant and approved by the finance manager; materials paid the next month; consultants paid net of 5% withholding tax; the March materials payment is a cheque that has not cleared. |
| **Payroll** | Posted each month by the payroll system through `/postings`: gross pay, PAYE, NSSF, SHIF and housing levy, net pay out of the bank. |
| **Tax payments** | Each month's VAT settled at month end onto VAT payable to KRA; PAYE and statutory deductions paid by the 9th, VAT and withholding tax by the 20th, each as a manual journal approved by a second person. December's VAT, declared under the old system, comes in on VAT payable to KRA. |
| **Fixed assets** | A service van bought in January for KES 3,600,000 and depreciated over 48 months. |
| **Bank** | The quarter's KCB statement imported, the December cheque cleared against the opening position, bank charges booked from the statement, and the account reconciled at 31 March. |

## What it checks

Every expected figure comes from the transactions alone, by the plain rules of double entry, Kenyan VAT and withholding, not from the system. For January, February and March it compares:

- every account in the trial balance with the expected ledger;
- the VAT return: output VAT, input VAT, withholding VAT credits and net VAT payable, the ledger check on the VAT accounts, and the amount each settlement moves to VAT payable;
- the receivables, payables and fixed asset registers with their control accounts;
- the profit and loss, balance sheet and cash flow with the ledger;
- the bank reconciliation at 31 March: book balance, the uncleared cheque, the cheque from before cut-over cleared, no difference.

All 115 checks agree. The quarter's profit is KES 401,250.

## Running it

Against a test installation in Development, never production (it uses the `/dev/token` endpoint):

```
python3 -I deploy/pilot/pilot.py --url http://localhost:5219 --out pilot-output
```

It needs only Python 3. Each run creates a new tenant, so it can run again on the same database. It exits with status 1 if any check differs and lists the differences. GitHub Actions runs it on every backend change and keeps the reports as the `pilot-reports` artifact.

`pilot-output/` then holds the trial balance, profit and loss, balance sheet, cash flow, March VAT return, ageing and withholding reports as Excel files, the bank statement that was imported, and `checks.csv`: each check with the expected figure, the system's figure and the difference.

## For the accountant's review

The pilot proves the system agrees with itself and with the expected figures. It does not prove the expected figures are right for Kenya. The accountant and tax adviser should look at:

1. The VAT return against what would be filed on iTax, including withholding VAT credits claimed in the month the certificate arrives.
2. The withholding tax register and the certificates it lists.
3. Whether payroll lines (PAYE, NSSF, SHIF, housing levy) land in the accounts they expect.
4. The cash flow presentation for a first year after migration.
5. The bank reconciliation layout.

Real opening balances from a real client's old system, run the same way, are the next pilot.

## Findings from the first run

| Finding | Status |
|---|---|
| The first cash flow after a migration counted the opening balances as January cash flows: opening cash showed as zero and retained earnings as financing. | Fixed in the cash flow pull request. |
| The VAT return's "ledger" figures are the month's net movement on the VAT accounts, so they include the journal that pays last month's VAT (and, in the first month, the migrated balance). The Tax page then warns of a difference every month. | Fixed: each period is settled onto 2205 VAT payable to KRA, and the check leaves settlements and the migrated balances out, so it now equals the return. |
| A migrated bank balance shows as an uncleared receipt in the bank reconciliation unless the first statement carries a "balance brought forward" line, which the pilot adds. Cheques still uncleared in the old system at cut-over cannot be brought in. | Fixed: each bank account takes an opening position (the bank's balance at cut-over and the items not yet through the bank). The pilot no longer adds a brought-forward line. |
| A journal draft without a date is accepted; it fails only when posted, with "No accounting period covers 0001-01-01". | Fixed: a journal with no date is refused when the draft is saved. |
