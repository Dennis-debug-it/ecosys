#!/usr/bin/env python3
"""
Pilot pack: one quarter of a realistic Kenyan service company, run end to end through the API, then checked against
figures this script works out on its own (plan step 7, "pilot using realistic transactions and opening balances").

Mlima Facilities Ltd maintains buildings and data centres in Nairobi. From the books it kept in its old system it brings in
its customers, suppliers, open invoices and bills, and its trial balance at 31 December 2025. It then trades for January
to March 2026: VAT-able maintenance invoices, receipts with 2% withholding VAT deducted by an appointed agent, rent and
materials bills approved by a second person, consultants paid net of 5% withholding tax, monthly payroll from a payroll
system, statutory and VAT payments by journal, a service van bought and depreciated, and the bank statement imported and
reconciled at 31 March with a cheque still uncleared.

Every figure the script expects is worked out here from the transactions alone, by the plain rules of double entry and
Kenyan VAT and withholding, not read back from the system. It then compares, month by month:

  - every account's balance in the trial balance with the expected ledger,
  - the VAT return (output VAT, input VAT, withholding VAT credits, net payable) for each month,
  - the receivables, payables and fixed asset registers with their control accounts,
  - the balance sheet, profit and loss and cash flow with the trial balance,
  - the bank reconciliation at 31 March.

It writes the reports to --out as Excel files, with checks.csv listing each expected figure, the system's figure and the
difference, for the accountant who reviews the pilot (see docs/pilot.md).

Run it against a test installation in Development (it uses /dev/token), never production:

  python3 -I deploy/pilot/pilot.py --url http://localhost:5219 --out pilot-output

It needs only Python 3's standard library. Exit status 0 means every check agreed.
"""
import argparse, csv, io, json, os, sys, urllib.error, urllib.request, uuid
from collections import defaultdict
from datetime import date
from decimal import Decimal as D

p = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
p.add_argument("--url", default="http://localhost:8080")
p.add_argument("--out", default="pilot-output", help="folder for the exported reports and checks.csv")
args = p.parse_args()

TENANT = str(uuid.uuid4())
ZERO = D("0")


# ---------------------------------------------------------------- API

class ApiError(Exception):
    pass


def token(user):
    return call("POST", "/dev/token", {"tenantId": TENANT, "userId": user}, raw_path=True)["access_token"]


def call(method, path, body=None, user=None, raw_path=False, raw=False, multipart=None):
    url = args.url + (path if raw_path else BASE + path)
    headers = {}
    data = None
    if multipart is not None:
        name, content = multipart
        boundary = uuid.uuid4().hex
        data = (f"--{boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"{name}\"\r\n"
                f"Content-Type: text/csv\r\n\r\n").encode() + content.encode() + f"\r\n--{boundary}--\r\n".encode()
        headers["content-type"] = f"multipart/form-data; boundary={boundary}"
    elif body is not None:
        data = json.dumps(body, default=str).encode()
        headers["content-type"] = "application/json"
    if user:
        headers["authorization"] = f"Bearer {TOKENS[user]}"
    request = urllib.request.Request(url, method=method, data=data, headers=headers)
    try:
        with urllib.request.urlopen(request, timeout=120) as response:
            payload = response.read()
    except urllib.error.HTTPError as e:
        raise ApiError(f"{method} {path} -> {e.code}: {e.read().decode(errors='replace')[:800]}") from None
    if raw:
        return payload
    return json.loads(payload, parse_float=D, parse_int=D) if payload else None


# The accountant enters; the finance manager approves bills, payments and journals (separation of duties).
ACCOUNTANT, MANAGER = "accountant@mlima.example", "finance.manager@mlima.example"
TOKENS = {}
BASE = ""


def maker(method, path, body=None, **kw):
    return call(method, path, body, user=ACCOUNTANT, **kw)


def checker(method, path, body=None, **kw):
    return call(method, path, body, user=MANAGER, **kw)


# ---------------------------------------------------------------- expected ledger

EXPECTED = []  # (date, account code, debit - credit)


def post(when, *lines):
    """Records an expected journal: lines of (account code, debit, credit). It must balance."""
    debit = sum(l[1] for l in lines)
    credit = sum(l[2] for l in lines)
    assert debit == credit, f"expected journal on {when} does not balance: {debit} vs {credit}"
    for code, dr, cr in lines:
        EXPECTED.append((when, code, dr - cr))


def expected_balance(code, as_of):
    return sum((amount for when, c, amount in EXPECTED if c == code and when <= as_of), ZERO)


def vat(net):
    return (net * D("0.16")).quantize(D("0.01"))


def pct(net, rate):
    return (net * rate / 100).quantize(D("0.01"))


CHECKS = []


def check(area, what, expected, actual):
    expected, actual = D(expected), D(actual)
    CHECKS.append((area, what, expected, actual, actual - expected))


# ---------------------------------------------------------------- setup

def d(m, day):
    return date(2026, m, day)


def iso(x):
    return x.isoformat()


TOKENS[ACCOUNTANT] = token(ACCOUNTANT)
TOKENS[MANAGER] = token(MANAGER)

company = call("POST", "/api/v1/companies", {"code": "MLIMA", "name": "Mlima Facilities Ltd", "baseCurrency": "KES",
                                              "taxPin": "P052222222Z", "template": "kenya-sme"}, user=ACCOUNTANT, raw_path=True)
BASE = f"/api/v1/companies/{company['id']}"
maker("POST", "/fiscal-years", {"name": "FY2026", "startDate": "2026-01-01", "endDate": "2026-12-31"})
ACCOUNTS = {a["code"]: a["id"] for a in maker("GET", "/accounts")}
TAXES = {t["code"]: t["id"] for t in maker("GET", "/tax-codes")}
kcb = maker("POST", "/bank-accounts", {"code": "KCB-KES", "name": "KCB current account", "kind": "Bank",
                                       "glAccountId": ACCOUNTS["1110"], "bankName": "KCB", "accountNumber": "1234567890"})
print(f"Company Mlima Facilities Ltd in tenant {TENANT}")


# ---------------------------------------------------------------- migration from the old system

OPENING = date(2026, 1, 1)


def import_file(kind, rows, opening=False):
    content = "\n".join(rows) + "\n"
    query = f"/imports?kind={kind}" + (f"&openingDate={iso(OPENING)}" if opening else "")
    batch = maker("POST", query, multipart=(f"{kind}.csv", content))
    if batch["status"] != "Validated":
        raise ApiError(f"{kind} import did not validate: {batch['errors']}")
    batch = maker("POST", f"/imports/{batch['id']}/commit")
    print(f"  {kind}: {' '.join(batch['summary']) if isinstance(batch['summary'], list) else batch['summary']}")
    return batch


print("Migration at 1 January 2026")
import_file("Customers", [
    "code,name,payment_terms_days,tax_pin,email,credit_limit,withholding_vat_code",
    "C100,Kilima Towers Ltd,30,P051000001A,accounts@kilima.example,2000000,WHVAT2",
    "C200,Ngong Road Data Centre Ltd,30,P051000002B,ap@ngongdc.example,1500000,",
    "C300,Lavington Estates Management,14,P051000003C,,500000,",
])
import_file("Suppliers", [
    "code,name,payment_terms_days,tax_pin,withholding_tax_code",
    "S100,Baraka Electrical Supplies,30,P051000011D,",
    "S200,Upperhill Properties Ltd,0,P051000012E,",
    "S300,Wanjiku & Associates CPA,14,P051000013F,WHT-PROF5",
])
# Open items at 31 December 2025, VAT inclusive. Kilima's invoice is for KES 600,000 plus VAT.
import_file("OpenReceivables", [
    "party_code,number,date,due_date,amount,reference",
    "C100,INV-2025-118,20/11/2025,20/12/2025,696000,PO-4471",
    "C200,INV-2025-121,10/12/2025,09/01/2026,464000,",
], opening=True)
import_file("OpenPayables", [
    "party_code,number,date,due_date,amount,reference",
    "S100,OLD-B-0391,15/12/2025,14/01/2026,348000,BES-7781",
], opening=True)
OPENING_TB = {
    "1110": (D("5450000"), ZERO),   # KCB current account
    "1130": (D("85000"), ZERO),     # M-Pesa till
    "1200": (D("1160000"), ZERO),   # receivables, equal to the open invoices
    "2100": (ZERO, D("348000")),    # payables, equal to the open bill
    "2205": (ZERO, D("160000")),    # December VAT, declared under the old system and due 20 January
    "2230": (ZERO, D("95000")),     # December PAYE
    "2250": (ZERO, D("38000")),     # December NSSF, SHIF and housing levy
    "3100": (ZERO, D("1000000")),   # share capital
    "3200": (ZERO, D("5054000")),   # retained earnings
}
import_file("OpeningBalances", ["account_code,debit,credit"] + [f"{c},{dr or ''},{cr or ''}" for c, (dr, cr) in OPENING_TB.items()],
            opening=True)
post(OPENING, *[(c, dr, cr) for c, (dr, cr) in OPENING_TB.items()])

# The bank at cut-over: cheque 000449 to Upperhill for December rent was in the old books but not yet presented,
# so KCB's own balance at 31 December is higher than the books. The opening position records that, and the
# cheque clears on the January statement.
CUT_OVER = date(2025, 12, 31)
OLD_CHEQUE = D("120000")
opening_statement_balance = OPENING_TB["1110"][0] + OLD_CHEQUE
opening_position = maker("PUT", f"/bank-accounts/{kcb['id']}/opening-position", {
    "cutOverDate": iso(CUT_OVER), "statementBalance": str(opening_statement_balance),
    "items": [{"date": "2025-12-24", "description": "Cheque to Upperhill Properties, December rent", "amount": str(-OLD_CHEQUE),
               "reference": "CHQ 000449"}]})
print(f"  Bank opening position: KCB statement {opening_statement_balance:,.2f}, one cheque unpresented")

PARTIES = {p["code"]: p["id"] for p in maker("GET", "/customers") + maker("GET", "/suppliers")}
OPEN_DOCS = {doc["number"]: doc["id"] for path in ("/sales-invoices", "/bills") for doc in maker("GET", f"{path}?pageSize=100")["items"]}


# ---------------------------------------------------------------- trading

BANK_MOVES = []  # (date, description, reference, amount) on the KCB account, for the statement
VAT_IN = defaultdict(lambda: ZERO)
VAT_OUT = defaultdict(lambda: ZERO)
WHVAT_CREDITS = defaultdict(lambda: ZERO)
WHT_WITHHELD = defaultdict(lambda: ZERO)
SETTLED_VAT = {}  # month -> the VAT settlement the system posted for it


def line(account, description, amount, tax="VAT16", wht=None):
    return {"accountId": ACCOUNTS[account], "description": description, "quantity": 1, "unitPrice": amount,
            "taxCodeId": TAXES[tax] if tax else None, "withholdingTaxCodeId": TAXES[wht] if wht else None}


def sales_invoice(customer, when, account, description, net):
    draft = maker("POST", "/sales-invoices", {"partyId": PARTIES[customer], "date": iso(when), "lines": [line(account, description, net)]})
    doc = maker("POST", f"/sales-invoices/{draft['id']}/post")
    post(when, ("1200", net + vat(net), ZERO), (account, ZERO, net), ("2200", ZERO, vat(net)))
    VAT_OUT[when.month] += vat(net)
    return doc


def bill(supplier, when, reference, account, description, net, wht=None):
    draft = maker("POST", "/bills", {"partyId": PARTIES[supplier], "date": iso(when), "reference": reference,
                                     "lines": [line(account, description, net, wht=wht)]})
    maker("POST", f"/bills/{draft['id']}/submit")
    doc = checker("POST", f"/bills/{draft['id']}/post")
    post(when, (account, net, ZERO), ("1230", vat(net), ZERO), ("2100", ZERO, net + vat(net)))
    VAT_IN[when.month] += vat(net)
    return doc


def receipt(customer, when, document, amount, bank="1110", withholding_vat=ZERO, explicit=False, reference=None):
    """A customer pays an invoice; an appointed agent deducts 2% withholding VAT on the net and sends a certificate."""
    cash = amount - withholding_vat
    body = {"partyId": PARTIES[customer], "date": iso(when), "bankAccountId": ACCOUNTS[bank],
            "method": "MPesa" if bank == "1130" else "BankTransfer", "reference": reference,
            "allocations": [{"documentId": document, "amount": amount}]}
    if explicit:
        body["withholdings"] = [{"taxCodeId": TAXES["WHVAT2"], "amount": withholding_vat, "certificateNumber": f"KRAWV{when:%m%d}{customer}"}]
    maker("POST", "/receipts", body)
    lines = [(bank, cash, ZERO), ("1200", ZERO, amount)]
    if withholding_vat:
        lines.append(("1210", withholding_vat, ZERO))
        WHVAT_CREDITS[when.month] += withholding_vat
    post(when, *lines)
    if bank == "1110":
        BANK_MOVES.append((when, f"RTGS from {customer}", reference or "", cash))


def payment(supplier, when, document, amount, withholding=ZERO, method="BankTransfer", reference=None, on_statement=True):
    """Pays a bill; for a consultant, 5% withholding tax on the fee is kept back and paid to KRA."""
    draft = maker("POST", "/payments", {"partyId": PARTIES[supplier], "date": iso(when), "bankAccountId": ACCOUNTS["1110"],
                                        "method": method, "reference": reference,
                                        "allocations": [{"documentId": document, "amount": amount}]})
    maker("POST", f"/payments/{draft['id']}/submit")
    checker("POST", f"/payments/{draft['id']}/post")
    cash = amount - withholding
    lines = [("2100", amount, ZERO), ("1110", ZERO, cash)]
    if withholding:
        lines.append(("2220", ZERO, withholding))
        WHT_WITHHELD[when.month] += withholding
    post(when, *lines)
    if on_statement:
        BANK_MOVES.append((when, f"Payment to {supplier}", reference or "", -cash))


def journal(when, description, reference, lines, statement_text=None):
    """A manual journal: entered and submitted by the accountant, posted by the finance manager."""
    lines = [l for l in lines if l[1] or l[2]]
    body = {"entryDate": iso(when), "description": description, "reference": reference,
            "lines": [{"accountId": ACCOUNTS[c], "debit": dr, "credit": cr} for c, dr, cr in lines]}
    draft = maker("POST", "/journals", body)
    maker("POST", f"/journals/{draft['id']}/submit")
    checker("POST", f"/journals/{draft['id']}/post")
    post(when, *lines)
    bank = sum(dr - cr for c, dr, cr in lines if c == "1110")
    if bank:
        BANK_MOVES.append((when, statement_text or description, reference, bank))


def payroll(month):
    """The payroll system posts each month's payroll, and the net pay leaving the bank, through /postings."""
    gross, paye, statutory = D("420000"), D("62000"), D("38000")
    net = gross - paye - statutory
    when = d(month, 28)
    ref = f"PAY-2026-{month:02d}"
    for key, lines, text in (
        (f"{ref}-accrual", [("6100", gross, ZERO), ("2230", ZERO, paye), ("2250", ZERO, statutory), ("2260", ZERO, net)], "Payroll"),
        (f"{ref}-net-pay", [("2260", net, ZERO), ("1110", ZERO, net)], "Net salaries"),
    ):
        maker("POST", "/postings", {"idempotencyKey": key, "sourceSystem": "Payroll", "sourceReference": key, "entryDate": iso(when),
                                    "description": f"{text} {when:%B %Y}", "reference": ref,
                                    "lines": [{"accountId": ACCOUNTS[c], "debit": dr, "credit": cr} for c, dr, cr in lines]})
        post(when, *lines)
    BANK_MOVES.append((when, "Salaries bulk payment", ref, -net))
    return paye, statutory


print("Trading January to March 2026")
statutory_due = (D("95000"), D("38000"))  # December, paid by 9 January
vat_due = OPENING_TB["2205"][1]  # December, paid by 20 January
wht_due = ZERO
s100_open = OPEN_DOCS["OLD-B-0391"], D("348000")
c100_open = OPEN_DOCS["INV-2025-118"], D("696000")
c200_open = OPEN_DOCS["INV-2025-121"], D("464000")
c300_open = None
van_month = 1

for m in (1, 2, 3):
    # Rent, paid on receipt.
    rent = bill("S200", d(m, 1), f"UP-RENT-{m:02d}", "6200", f"Office and stores rent {d(m, 1):%B}", D("150000"))
    payment("S200", d(m, 3), rent["id"], rent["total"], reference=f"RENT{m:02d}")

    # Maintenance contracts invoiced.
    c100 = sales_invoice("C100", d(m, 5), "4200", f"Facilities maintenance contract {d(m, 5):%B}", D("650000"))
    c200 = sales_invoice("C200", d(m, 8), "4200", f"Data centre maintenance {d(m, 8):%B}" + (" and generator service" if m == 3 else ""),
                         D("450000") if m == 3 else D("300000"))
    if m == 2:
        c300 = sales_invoice("C300", d(2, 15), "4200", "Borehole pump repair, Lavington", D("120000"))

    # Statutory deductions for the previous month.
    paye_due, nssf_due = statutory_due
    journal(d(m, 9), f"PAYE and statutory deductions for {d(m - 1 or 12, 1):%B}", f"KRA-STAT-{m:02d}",
            [("2230", paye_due, ZERO), ("2250", nssf_due, ZERO), ("1110", ZERO, paye_due + nssf_due)], "KRA and statutory payments")

    # Materials bought on credit, paid the next month.
    materials = bill("S100", d(m, 12), f"BES-{8000 + m}", "5200", f"Electrical spares {d(m, 12):%B}", D("200000"))
    previous_doc, previous_amount = s100_open
    if m < 3:
        payment("S100", d(m, 14), previous_doc, previous_amount, reference=f"BES{m:02d}")
    else:
        # Paid by cheque on 30 March; it has not cleared by the statement date.
        payment("S100", d(3, 30), previous_doc, previous_amount, method="Cheque", reference="CHQ 000457", on_statement=False)
    s100_open = materials["id"], materials["total"]

    # The van, bought and capitalised in January, then depreciated each month.
    if m == van_month:
        category = maker("POST", "/asset-categories", {"code": "VEH", "settings": {
            "name": "Motor vehicles", "costAccountId": ACCOUNTS["1510"], "accumulatedDepreciationAccountId": ACCOUNTS["1590"],
            "depreciationExpenseAccountId": ACCOUNTS["6600"], "disposalAccountId": ACCOUNTS["4910"],
            "impairmentAccountId": ACCOUNTS["6610"], "revaluationSurplusAccountId": ACCOUNTS["3300"],
            "method": "StraightLine", "usefulLifeMonths": 48, "reducingRatePercent": 0, "residualPercent": 0,
            "taxRatePercent": 25, "taxMethod": "ReducingBalance"}})
        van = maker("POST", "/fixed-assets", {"categoryId": category["id"], "name": "Toyota Hilux service van", "acquisitionDate": "2026-01-15",
                                              "inServiceDate": "2026-01-15", "cost": D("3600000"), "serialNumber": "KDR 123X"})
        maker("POST", f"/fixed-assets/{van['id']}/capitalise", {"offsetAccountId": ACCOUNTS["1110"]})
        post(d(1, 15), ("1510", D("3600000"), ZERO), ("1110", ZERO, D("3600000")))
        BANK_MOVES.append((d(1, 15), "RTGS Toyota Kenya service van", "", D("-3600000")))

    # Customers pay the previous month's invoice.
    doc, amount = c100_open
    # Kilima withholds 2% of the net: on its December invoice of 600,000 plus VAT, and on each 650,000 contract invoice.
    receipt("C100", d(m, 18), doc, amount, withholding_vat=D("12000") if m == 1 else pct(D("650000"), 2), explicit=(m == 1))
    c100_open = c100["id"], c100["total"]

    # The previous month's VAT, settled onto 2205 VAT payable to KRA at that month end, is paid from there.
    journal(d(m, 20), f"VAT for {d(m - 1 or 12, 1):%B}", f"KRA-VAT-{m:02d}", [("2205", vat_due, ZERO), ("1110", ZERO, vat_due)],
            "KRA VAT payment")
    if wht_due:
        journal(d(m, 20), f"Withholding tax for {d(m - 1, 1):%B}", f"KRA-WHT-{m:02d}", [("2220", wht_due, ZERO), ("1110", ZERO, wht_due)],
                "KRA withholding tax payment")

    doc, amount = c200_open
    if m == 3:
        amount = D("200000")  # part payment of February's invoice
    receipt("C200", d(m, 25), doc, amount)
    c200_open = c200["id"], c200["total"]
    if m == 3:
        receipt("C300", d(3, 2), c300["id"], c300["total"], bank="1130", reference="QBC4X7L2PM")

    # The auditors' fees for the year-end work and quarterly reviews, paid net of 5% withholding tax.
    if m in (1, 3):
        fee = D("80000") if m == 1 else D("100000")
        audit = bill("S300", d(m, 10), f"WA/{m:02d}/26", "6400", "Accounting and tax services", fee, wht="WHT-PROF5")
        payment("S300", d(m, 24), audit["id"], audit["total"], withholding=pct(fee, 5), reference=f"WA{m:02d}")

    statutory_due = payroll(m)
    month_end = {1: d(1, 31), 2: d(2, 28), 3: d(3, 31)}[m]
    maker("POST", "/fixed-assets/depreciation", {"monthEnd": iso(month_end)})
    post(month_end, ("6600", D("75000"), ZERO), ("1590", ZERO, D("75000")))  # 3,600,000 over 48 months, from January

    # Settle the month's VAT: output less input less withholding VAT certificates received, onto VAT payable to KRA.
    net_vat = VAT_OUT[m] - VAT_IN[m] - WHVAT_CREDITS[m]
    SETTLED_VAT[m] = maker("POST", "/tax/vat-settlements", {"from": iso(d(m, 1)), "to": iso(month_end), "payableAccountId": ACCOUNTS["2205"]})
    post(month_end, ("2200", VAT_OUT[m], ZERO), ("1230", ZERO, VAT_IN[m]), ("1210", ZERO, WHVAT_CREDITS[m]), ("2205", ZERO, net_vat))
    vat_due = net_vat
    wht_due = WHT_WITHHELD[m]
    print(f"  {d(m, 1):%B} posted")


# ---------------------------------------------------------------- bank statement and reconciliation

MONTH_ENDS = {1: d(1, 31), 2: d(2, 28), 3: d(3, 31)}
CHARGES = {1: D("1250"), 2: D("1180"), 3: D("1320")}
moves = sorted(BANK_MOVES, key=lambda x: x[0])
moves.append((d(1, 6), "Cheque paid", "CHQ 000449", -OLD_CHEQUE))
for m, charge in CHARGES.items():
    moves.append((MONTH_ENDS[m], "Ledger fee and SMS charges", "", -charge))
moves.sort(key=lambda x: (x[0], x[3] < 0))
rows = [["Date", "Description", "Reference", "Money In", "Money Out", "Balance"]]
balance = opening_statement_balance
for when, text, reference, amount in moves:
    balance += amount
    rows.append([when.strftime("%d/%m/%Y"), text, reference, f"{amount:.2f}" if amount > 0 else "", f"{-amount:.2f}" if amount < 0 else "", f"{balance:.2f}"])
statement_balance = balance
buffer = io.StringIO()
csv.writer(buffer, lineterminator="\n").writerows(rows)
os.makedirs(args.out, exist_ok=True)
with open(os.path.join(args.out, "kcb-statement-q1.csv"), "w") as f:
    f.write(buffer.getvalue())

imported = maker("POST", f"/bank-accounts/{kcb['id']}/statements", multipart=("kcb-statement-q1.csv", buffer.getvalue()))
print(f"Bank statement: {imported['lineCount']} lines, {imported['matched']} matched on import")
for item in maker("GET", f"/bank-accounts/{kcb['id']}/statement-lines?matched=false"):
    if item["description"] == "Ledger fee and SMS charges":
        maker("POST", f"/bank-accounts/{kcb['id']}/statement-lines/{item['id']}/book", {"accountId": ACCOUNTS["6500"]})
        post(date.fromisoformat(item["date"]), ("6500", -item["amount"], ZERO), ("1110", ZERO, -item["amount"]))
    else:
        check("Bank", f"Statement line left unmatched: {item['date']} {item['description']} {item['amount']}", 0, item["amount"])

preview = maker("GET", f"/bank-accounts/{kcb['id']}/reconciliation?asOf=2026-03-31&statementBalance={statement_balance}")
check("Bank", "Book balance at 31 March", expected_balance("1110", d(3, 31)), preview["bookBalance"])
check("Bank", "Uncleared payments at 31 March (cheque 000457)", D("232000"), sum((i["amount"] for i in preview["unclearedPayments"]), ZERO))
check("Bank", "Uncleared receipts at 31 March", 0, sum((i["amount"] for i in preview["unclearedReceipts"]), ZERO))
check("Bank", "Reconciliation difference at 31 March", 0, preview["difference"])
cleared = [l for l in maker("GET", f"/bank-accounts/{kcb['id']}/statement-lines?matched=true") if l["reference"] == "CHQ 000449"]
check("Bank", "Cheque unpresented at cut-over cleared against the opening position", 1,
      1 if cleared and cleared[0]["matchedOpeningItemId"] == opening_position["items"][0]["id"] else 0)
if preview["difference"] == 0 and not preview["unmatchedStatementLines"]:
    maker("POST", f"/bank-accounts/{kcb['id']}/reconciliations", {"statementDate": "2026-03-31", "statementBalance": statement_balance})


# ---------------------------------------------------------------- checks

print("Checking the system's figures against the expected ones")
codes = sorted({c for _, c, _ in EXPECTED})
for m, as_of in MONTH_ENDS.items():
    tb = maker("GET", f"/reports/trial-balance?asOf={iso(as_of)}")
    check("Trial balance", f"{as_of:%b} balanced (debits less credits)", 0, tb["totalDebit"] - tb["totalCredit"])
    actual = {r["code"]: r["debit"] - r["credit"] for r in tb["rows"]}
    for code in sorted(set(codes) | {c for c, v in actual.items() if v}):
        check("Trial balance", f"{as_of:%b} account {code}", expected_balance(code, as_of), actual.get(code, ZERO))

    vat_return = maker("GET", f"/tax/vat-return?from={iso(d(m, 1))}&to={iso(as_of)}")
    check("VAT return", f"{as_of:%b} output VAT", VAT_OUT[m], vat_return["outputVat"])
    check("VAT return", f"{as_of:%b} input VAT", VAT_IN[m], vat_return["inputVat"])
    check("VAT return", f"{as_of:%b} withholding VAT credits", WHVAT_CREDITS[m], vat_return["withholdingVatCredits"])
    check("VAT return", f"{as_of:%b} net VAT payable", VAT_OUT[m] - VAT_IN[m] - WHVAT_CREDITS[m], vat_return["netVatPayable"])
    # The return's ledger check leaves out the VAT settlements, so the VAT accounts' movement equals the return.
    check("VAT return", f"{as_of:%b} output VAT account movement", VAT_OUT[m], vat_return["ledgerOutputVat"])
    check("VAT return", f"{as_of:%b} input VAT account movement", VAT_IN[m], vat_return["ledgerInputVat"])
    settled = SETTLED_VAT[m]
    check("VAT return", f"{as_of:%b} VAT settled onto VAT payable to KRA", VAT_OUT[m] - VAT_IN[m] - WHVAT_CREDITS[m], settled["netVatPayable"])

    for ledger in ("receivables", "payables"):
        rec = maker("GET", f"/{ledger}/reconciliation?asOf={iso(as_of)}")
        for row in rec["rows"]:
            check("Sub-ledgers", f"{as_of:%b} {ledger} {row['accountCode']}: register less control account", 0, row["subLedger"] - row["generalLedger"])
    assets = maker("GET", f"/reports/fixed-assets/reconciliation?asOf={iso(as_of)}")
    check("Fixed assets", f"{as_of:%b} register agrees with the ledger", 1, 1 if assets["reconciled"] else 0)

as_of = d(3, 31)
income = sum((expected_balance(c, as_of) for c in codes if c[0] in "4"), ZERO)
expenses = sum((expected_balance(c, as_of) for c in codes if c[0] in "5678"), ZERO)
profit = -(income + expenses)
pl = maker("GET", "/reports/profit-and-loss?from=2026-01-01&to=2026-03-31")
check("Statements", "Profit for the quarter", profit, pl["profitForPeriod"])
bs = maker("GET", "/reports/balance-sheet?asOf=2026-03-31")
check("Statements", "Balance sheet balances (assets less liabilities and equity)", 0, bs["totalAssets"] - bs["totalLiabilities"] - bs["totalEquity"])
check("Statements", "Balance sheet unclosed profit equals the quarter's profit", profit, bs["unclosedProfit"])
check("Statements", "Total assets", sum((expected_balance(c, as_of) for c in codes if c[0] == "1"), ZERO), bs["totalAssets"])
cash_flow = maker("GET", "/reports/cash-flow?from=2026-01-01&to=2026-03-31")
cash = expected_balance("1110", as_of) + expected_balance("1130", as_of)
check("Statements", "Cash flow closing cash (KCB and M-Pesa)", cash, cash_flow["closingCash"])
check("Statements", "Cash flow opening cash", OPENING_TB["1110"][0] + OPENING_TB["1130"][0], cash_flow["openingCash"])
check("Statements", "Cash flow: opening cash plus movement equals closing cash", 0,
      cash_flow["openingCash"] + cash_flow["netChange"] - cash_flow["closingCash"])
check("Statements", "Cash flow profit equals the profit and loss", pl["profitForPeriod"], cash_flow["profitForPeriod"])

# ---------------------------------------------------------------- reports for the accountant

exports = {
    "trial-balance-2026-03-31": "trial-balance.xlsx?asOf=2026-03-31",
    "profit-and-loss-2026-q1": "profit-and-loss.xlsx?from=2026-01-01&to=2026-03-31",
    "balance-sheet-2026-03-31": "balance-sheet.xlsx?asOf=2026-03-31",
    "cash-flow-2026-q1": "cash-flow.xlsx?from=2026-01-01&to=2026-03-31",
    "vat-return-2026-03": "vat-return.xlsx?from=2026-03-01&to=2026-03-31",
    "receivables-ageing-2026-03-31": "ageing.xlsx?asOf=2026-03-31&ledger=Receivables",
    "payables-ageing-2026-03-31": "ageing.xlsx?asOf=2026-03-31&ledger=Payables",
    "withholdings-2026-q1": "withholdings.xlsx?from=2026-01-01&to=2026-03-31",
}
for name, path in exports.items():
    with open(os.path.join(args.out, f"{name}.xlsx"), "wb") as f:
        f.write(maker("GET", f"/exports/{path}", raw=True))

with open(os.path.join(args.out, "checks.csv"), "w", newline="") as f:
    w = csv.writer(f)
    w.writerow(["Area", "Check", "Expected", "System", "Difference"])
    for area, what, expected, actual, diff in CHECKS:
        w.writerow([area, what] + [f"{x:.2f}" for x in (expected, actual, diff)])

failed = [c for c in CHECKS if c[4] != 0]
print(f"{len(CHECKS)} checks, {len(failed)} differences. Reports and checks.csv are in {args.out}/")
print(f"Profit for the quarter: KES {profit:,.2f}. Bank statement balance at 31 March: KES {statement_balance:,.2f}.")
for area, what, expected, actual, diff in failed:
    print(f"  DIFFERENCE {area}: {what}: expected {expected:,.2f}, system {actual:,.2f}")
sys.exit(1 if failed else 0)
