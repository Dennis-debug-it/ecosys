import { useState } from "react";
import { Link } from "react-router";
import { api } from "../api/client";
import { byId, useAction, useBankAccounts, useCompanyId, useCompanyPath, useCompanyQuery, useParties } from "../api/hooks";
import type { Guid, IsoDate } from "../api/types";
import { Permission, useSession } from "../auth/session";
import { AccountSelect, PartySelect } from "../components/pickers";
import { Table } from "../components/Table";
import { Badge, Button, Card, Empty, ErrorMessage, Field, Input, PageHeader, QueryState, Select } from "../components/ui";
import { date, dateTime, money, parseAmount, today } from "../lib/format";
import { RangeFields, Summary } from "./Tax";

function monthToDate(): { from: IsoDate; to: IsoDate } {
  const t = today();
  return { from: `${t.slice(0, 8)}01`, to: t };
}

function yearToDate(): { from: IsoDate; to: IsoDate } {
  const t = today();
  return { from: `${t.slice(0, 4)}-01-01`, to: t };
}

const percent = (value: number | null | undefined) => (value == null ? "" : `${value}%`);

// ---------------------------------------------------------------- Tax account reconciliation

interface TaxReconcilingItem {
  journalId: Guid;
  journalNumber: string | null;
  date: IsoDate;
  description: string;
  amount: number;
  source: string | null;
  link: string | null;
}

interface TaxAccountReconciliation {
  accountId: Guid;
  code: string;
  name: string;
  roles: string[];
  openingBalance: number;
  movement: number;
  closingBalance: number;
  fromDocuments: number;
  declared: number;
  difference: number;
  otherPostings: TaxReconcilingItem[];
  otherTotal: number;
}

interface TaxReconciliation {
  from: IsoDate;
  to: IsoDate;
  currency: string;
  accounts: TaxAccountReconciliation[];
  reconciled: boolean;
}

/** Each VAT and withholding account against what the return and register declare. */
export function TaxReconciliationPage() {
  const companyId = useCompanyId();
  const [range, setRange] = useState(monthToDate);
  const rec = useCompanyQuery<TaxReconciliation>("tax-reconciliation", "/tax/reconciliation", range);

  return (
    <>
      <PageHeader
        title="Tax account reconciliation"
        description="Amounts are in the credit direction: a liability is positive. What the documents posted must equal what the return declares; other postings (payments to KRA, adjustments, cashbook VAT) are listed to review."
        actions={<RangeFields range={range} onChange={setRange} />}
      />
      <QueryState query={rec}>
        {(r) => (
          <div className="space-y-4">
            <p className={`rounded-md px-3 py-2 text-sm ring-1 ${r.reconciled ? "bg-emerald-50 text-emerald-900 ring-emerald-200" : "bg-amber-50 text-amber-900 ring-amber-200"}`}>
              {r.reconciled
                ? "Every tax account agrees with the VAT return and withholding register for the period."
                : "At least one account differs from what the return declares. Check the documents and any journals posted to it."}
            </p>
            {r.accounts.map((a) => (
              <Card key={a.accountId} title={`${a.code} ${a.name}`} actions={a.roles.map((role) => <Badge key={role}>{role}</Badge>)}>
                <div className="mb-4 grid gap-4 sm:grid-cols-6">
                  <Summary label="Opening" value={money(a.openingBalance)} />
                  <Summary label="Movement" value={money(a.movement)} />
                  <Summary label="Closing" value={money(a.closingBalance)} strong />
                  <Summary label="From documents" value={money(a.fromDocuments)} />
                  <Summary label="Declared" value={money(a.declared)} />
                  <Summary label="Difference" value={money(a.difference)} strong={a.difference !== 0} note={a.difference !== 0 ? "Investigate" : undefined} />
                </div>
                {a.otherPostings.length === 0 ? (
                  <Empty>No other postings in the period.</Empty>
                ) : (
                  <Table
                    dense
                    rows={a.otherPostings}
                    rowKey={(i) => i.journalId}
                    columns={[
                      {
                        header: "Journal",
                        cell: (i) => (
                          <Link className="text-brand-700 hover:underline" to={`/c/${companyId}/journals/${i.journalId}`}>
                            {i.journalNumber}
                          </Link>
                        ),
                      },
                      { header: "Date", cell: (i) => date(i.date) },
                      { header: "Description", cell: (i) => i.description },
                      {
                        header: "From",
                        cell: (i) =>
                          i.link ? (
                            <Link className="text-brand-700 hover:underline" to={`/c/${companyId}${i.link}`}>
                              {i.source}
                            </Link>
                          ) : (
                            "Manual journal"
                          ),
                      },
                      { header: "Amount", align: "right", cell: (i) => money(i.amount), footer: money(a.otherTotal) },
                    ]}
                  />
                )}
              </Card>
            ))}
          </div>
        )}
      </QueryState>
    </>
  );
}

// ---------------------------------------------------------------- M-Pesa missed callbacks

interface MissedCallback {
  statementLineId: Guid;
  date: IsoDate;
  reference: string | null;
  description: string | null;
  amount: number;
  matchedInBank: boolean;
  accountReference: string | null;
}

interface MissedCallbackReport {
  statementFrom: IsoDate | null;
  statementTo: IsoDate | null;
  statementReceipts: number;
  callbacks: number;
  missed: MissedCallback[];
  notOnStatement: { transactionId: Guid; transId: string; transTime: string; amount: number; status: string }[];
  missedTotal: number;
}

/** Payments on the M-Pesa statement that Safaricom never confirmed, so nothing was receipted. */
export function MissedCallbacks() {
  const path = useCompanyPath();
  const { can } = useSession();
  const banks = useBankAccounts();
  const mobile = (banks.data ?? []).filter((b) => b.kind === "MobileMoney");
  const [bankAccountId, setBankAccountId] = useState("");
  const account = bankAccountId || mobile[0]?.id || "";
  const report = useCompanyQuery<MissedCallbackReport>("mpesa-missed", "/mpesa/missed-callbacks", { bankAccountId: account }, !!account);
  const [references, setReferences] = useState<Record<string, string>>({});
  const recover = useAction((line: MissedCallback) =>
    api.post(path(`/mpesa/missed-callbacks/${line.statementLineId}/recover`), { billRefNumber: references[line.statementLineId] || null }),
  );

  return (
    <>
      <PageHeader
        title="Missed M-Pesa callbacks"
        description="Import the M-Pesa statement on the account first. Receipts on it with no confirmation from Safaricom are listed here; recover one to receipt it as if the confirmation had arrived."
        actions={
          <Select aria-label="M-Pesa account" value={account} onChange={(e) => setBankAccountId(e.target.value)}>
            {mobile.map((b) => (
              <option key={b.id} value={b.id}>
                {b.code} {b.name}
              </option>
            ))}
          </Select>
        }
      />
      {!account && <Empty>No M-Pesa account is set up.</Empty>}
      {account && (
        <QueryState query={report}>
          {(r) => (
            <div className="space-y-4">
              <div className="grid gap-4 sm:grid-cols-4">
                <Summary label="Statement covers" value={r.statementFrom ? `${date(r.statementFrom)} – ${date(r.statementTo)}` : "No statement"} />
                <Summary label="Receipts on statement" value={String(r.statementReceipts)} />
                <Summary label="Confirmations received" value={String(r.callbacks)} />
                <Summary label="Missed" value={`${r.missed.length} · ${money(r.missedTotal)}`} strong={r.missed.length > 0} />
              </div>
              <ErrorMessage error={recover.error} />
              <Card title="On the statement, never confirmed">
                <Table
                  dense
                  rows={r.missed}
                  rowKey={(m) => m.statementLineId}
                  empty="Every receipt on the statement was confirmed."
                  columns={[
                    { header: "Date", cell: (m) => date(m.date) },
                    { header: "Receipt", cell: (m) => <span className="font-mono">{m.reference}</span> },
                    { header: "Details", cell: (m) => m.description },
                    { header: "Amount", align: "right", cell: (m) => money(m.amount) },
                    {
                      header: "Account reference",
                      cell: (m) => (
                        <Input
                          aria-label="Account reference"
                          className="w-40"
                          value={references[m.statementLineId] ?? m.accountReference ?? ""}
                          onChange={(e) => setReferences({ ...references, [m.statementLineId]: e.target.value })}
                        />
                      ),
                    },
                    {
                      header: "",
                      cell: (m) =>
                        m.matchedInBank ? (
                          <Badge tone="blue">Matched in bank</Badge>
                        ) : (
                          can(Permission.CashManage) &&
                          m.reference && (
                            <Button variant="secondary" busy={recover.isPending} onClick={() => recover.mutate(m)}>
                              Recover
                            </Button>
                          )
                        ),
                    },
                  ]}
                />
              </Card>
              {r.notOnStatement.length > 0 && (
                <Card title="Confirmed, not on the statement">
                  <Table
                    dense
                    rows={r.notOnStatement}
                    rowKey={(t) => t.transactionId}
                    columns={[
                      { header: "Time", cell: (t) => dateTime(t.transTime) },
                      { header: "Receipt", cell: (t) => <span className="font-mono">{t.transId}</span> },
                      { header: "Status", cell: (t) => t.status },
                      { header: "Amount", align: "right", cell: (t) => money(t.amount) },
                    ]}
                  />
                </Card>
              )}
            </div>
          )}
        </QueryState>
      )}
    </>
  );
}

// ---------------------------------------------------------------- Supplier statement reconciliation

interface StatementLine {
  date: IsoDate;
  reference: string | null;
  amount: number;
  description?: string | null;
}

interface BookedItem {
  id: Guid;
  kind: string;
  number: string | null;
  reference: string | null;
  date: IsoDate;
  amount: number;
  link: string;
}

interface SupplierStatementReconciliation {
  supplierName: string;
  currency: string;
  statementBalance: number;
  booksBalance: number;
  difference: number;
  broughtForward: number;
  matched: { lineIndex: number; line: StatementLine; booked: BookedItem; matchedBy: string; difference: number }[];
  onStatementOnly: { lineIndex: number; line: StatementLine }[];
  inBooksOnly: BookedItem[];
  unexplained: number;
}

/** Day/month/year or year-month-day to ISO. */
function isoDate(text: string): IsoDate | null {
  const t = text.trim();
  if (/^\d{4}-\d{2}-\d{2}/.test(t)) return t.slice(0, 10);
  const m = /^(\d{1,2})[/.-](\d{1,2})[/.-](\d{4})$/.exec(t);
  return m ? `${m[3]}-${m[2]!.padStart(2, "0")}-${m[1]!.padStart(2, "0")}` : null;
}

function splitCsv(line: string): string[] {
  const out: string[] = [];
  let cell = "";
  let quoted = false;
  for (let i = 0; i < line.length; i++) {
    const c = line[i];
    if (c === '"' && line[i + 1] === '"' && quoted) {
      cell += '"';
      i++;
    } else if (c === '"') quoted = !quoted;
    else if (c === "," && !quoted) {
      out.push(cell);
      cell = "";
    } else cell += c;
  }
  out.push(cell);
  return out.map((s) => s.trim());
}

/**
 * Reads a statement as CSV with a header row: Date, Reference, Description, and either Amount, or Debit and Credit
 * (a debit is an invoice the supplier charged; a credit is a payment or credit note).
 */
export function parseStatement(text: string): StatementLine[] {
  const rows = text.split(/\r?\n/).filter((l) => l.trim());
  if (rows.length < 2) return [];
  const header = splitCsv(rows[0]!).map((h) => h.toLowerCase());
  const col = (...names: string[]) => header.findIndex((h) => names.some((n) => h.includes(n)));
  const [d, ref, desc, amt, dr, cr] = [col("date"), col("ref", "invoice", "document"), col("desc", "detail"), col("amount"), col("debit"), col("credit")];
  return rows.slice(1).flatMap((row) => {
    const cells = splitCsv(row);
    const when = isoDate(cells[d] ?? "");
    const amount = amt >= 0 ? parseAmount(cells[amt] ?? "") : (parseAmount(cells[dr] ?? "") || 0) - (parseAmount(cells[cr] ?? "") || 0);
    if (!when || !amount) return [];
    return [{ date: when, reference: ref >= 0 ? cells[ref] || null : null, description: desc >= 0 ? cells[desc] || null : null, amount }];
  });
}

export function SupplierStatement() {
  const companyId = useCompanyId();
  const path = useCompanyPath();
  const [supplierId, setSupplierId] = useState("");
  const [statementDate, setStatementDate] = useState(today());
  const [closing, setClosing] = useState("");
  const [text, setText] = useState("");
  const [result, setResult] = useState<SupplierStatementReconciliation | null>(null);
  const lines = parseStatement(text);
  const run = useAction(
    () =>
      api.post<SupplierStatementReconciliation>(path(`/suppliers/${supplierId}/statement-reconciliation`), {
        statementDate,
        closingBalance: parseAmount(closing),
        lines,
      }),
    setResult,
  );
  const link = (b: BookedItem) => (
    <Link className="text-brand-700 hover:underline" to={`/c/${companyId}${b.link}`}>
      {b.kind} {b.number}
    </Link>
  );

  return (
    <>
      <PageHeader
        title="Supplier statement reconciliation"
        description="Paste the supplier's statement as CSV with a header row: Date, Reference, Description and Amount, or Debit and Credit columns. Invoices are positive, payments and credit notes negative."
      />
      <Card className="mb-6">
        <form
          className="grid gap-4 sm:grid-cols-3"
          onSubmit={(e) => {
            e.preventDefault();
            run.mutate();
          }}
        >
          <Field label="Supplier">{(id) => <PartySelect id={id} ledger="Payables" value={supplierId} onChange={setSupplierId} required />}</Field>
          <Field label="Statement date">{(id) => <Input id={id} type="date" value={statementDate} onChange={(e) => setStatementDate(e.target.value)} required />}</Field>
          <Field label="Closing balance per statement">{(id) => <Input id={id} inputMode="decimal" value={closing} onChange={(e) => setClosing(e.target.value)} required />}</Field>
          <Field label="Statement lines (CSV)" hint={`${lines.length} line${lines.length === 1 ? "" : "s"} read`} className="sm:col-span-3">
            {(id) => (
              <textarea
                id={id}
                className="h-40 w-full rounded-md border border-slate-300 px-3 py-2 font-mono text-xs"
                value={text}
                onChange={(e) => setText(e.target.value)}
                placeholder={"Date,Reference,Description,Debit,Credit\n05/01/2026,SI-100,Invoice,10000,\n21/01/2026,EFT77,Payment received,,10000"}
              />
            )}
          </Field>
          <div className="sm:col-span-3">
            <ErrorMessage error={run.error} />
            <Button type="submit" busy={run.isPending} disabled={!supplierId || lines.length === 0}>
              Reconcile
            </Button>
          </div>
        </form>
      </Card>
      {result && (
        <div className="space-y-4">
          <div className="grid gap-4 sm:grid-cols-5">
            <Summary label="Per statement" value={`${result.currency} ${money(result.statementBalance)}`} />
            <Summary label="Per books" value={money(result.booksBalance)} />
            <Summary label="Difference" value={money(result.difference)} strong />
            <Summary label="Brought forward" value={money(result.broughtForward)} note="Before the statement's first line" />
            <Summary label="Unexplained" value={money(result.unexplained)} strong={result.unexplained !== 0} note={result.unexplained !== 0 ? "Opening balances differ" : undefined} />
          </div>
          <Card title={`On the statement only (${result.onStatementOnly.length})`}>
            <Table
              dense
              rows={result.onStatementOnly}
              rowKey={(l) => String(l.lineIndex)}
              empty="Nothing."
              columns={[
                { header: "Date", cell: (l) => date(l.line.date) },
                { header: "Reference", cell: (l) => l.line.reference },
                { header: "Description", cell: (l) => l.line.description },
                { header: "Amount", align: "right", cell: (l) => money(l.line.amount) },
              ]}
            />
          </Card>
          <Card title={`In the books only (${result.inBooksOnly.length})`}>
            <Table
              dense
              rows={result.inBooksOnly}
              rowKey={(b) => b.id}
              empty="Nothing."
              columns={[
                { header: "Document", cell: link },
                { header: "Date", cell: (b) => date(b.date) },
                { header: "Supplier ref", cell: (b) => b.reference },
                { header: "Amount", align: "right", cell: (b) => money(b.amount) },
              ]}
            />
          </Card>
          <Card title={`Matched (${result.matched.length})`}>
            <Table
              dense
              rows={result.matched}
              rowKey={(m) => String(m.lineIndex)}
              columns={[
                { header: "Statement", cell: (m) => `${date(m.line.date)} ${m.line.reference ?? ""}` },
                { header: "Books", cell: (m) => link(m.booked) },
                { header: "By", cell: (m) => m.matchedBy },
                { header: "Amount", align: "right", cell: (m) => money(m.line.amount) },
                { header: "Difference", align: "right", cell: (m) => (m.difference ? <Badge tone="amber">{money(m.difference)}</Badge> : "") },
              ]}
            />
          </Card>
        </div>
      )}
    </>
  );
}

// ---------------------------------------------------------------- Profitability

type ProfitabilityBy = "Customer" | "Project" | "Contract" | "WorkOrder" | "Site" | "CostCentre" | "Department";

interface CostBreakdown {
  labour: number;
  materials: number;
  transport: number;
  subcontract: number;
  equipment: number;
  overhead: number;
  other: number;
  unclassified: number;
  direct: number;
  total: number;
}

interface ProfitabilityRow {
  id: Guid | null;
  code: string;
  name: string;
  revenue: number;
  costs: CostBreakdown;
  directCosts: number;
  grossMargin: number;
  grossMarginPercent: number | null;
  contribution: number;
  contributionPercent: number | null;
}

interface Profitability {
  currency: string;
  rows: ProfitabilityRow[];
  total: ProfitabilityRow;
}

const groupings: { by: ProfitabilityBy; label: string }[] = [
  { by: "Customer", label: "Customer" },
  { by: "Contract", label: "Contract" },
  { by: "WorkOrder", label: "Work order" },
  { by: "Project", label: "Project" },
  { by: "Site", label: "Site" },
  { by: "CostCentre", label: "Cost centre" },
  { by: "Department", label: "Department" },
];

const costColumns: { key: keyof CostBreakdown; label: string }[] = [
  { key: "labour", label: "Labour" },
  { key: "materials", label: "Materials" },
  { key: "transport", label: "Transport" },
  { key: "subcontract", label: "Subcontract" },
  { key: "equipment", label: "Equipment" },
  { key: "other", label: "Other" },
  { key: "unclassified", label: "Unclassified" },
  { key: "overhead", label: "Overhead" },
];

export function ProfitabilityPage() {
  const [by, setBy] = useState<ProfitabilityBy>("Customer");
  const [range, setRange] = useState(yearToDate);
  const report = useCompanyQuery<Profitability>("profitability", "/reports/profitability", { by, ...range });

  return (
    <>
      <PageHeader
        title="Profitability"
        description="Revenue less direct costs by cost type gives the gross margin; less allocated overhead, the contribution. Set each expense account's cost type in the chart of accounts."
        actions={
          <>
            <Select aria-label="Group by" value={by} onChange={(e) => setBy(e.target.value as ProfitabilityBy)}>
              {groupings.map((g) => (
                <option key={g.by} value={g.by}>
                  By {g.label.toLowerCase()}
                </option>
              ))}
            </Select>
            <RangeFields range={range} onChange={setRange} />
          </>
        }
      />
      <QueryState query={report}>
        {(r) => {
          const used = costColumns.filter((c) => r.total.costs[c.key] !== 0);
          return (
            <Table
              dense
              rows={r.rows}
              rowKey={(x) => x.id ?? "none"}
              empty="Nothing posted in the period."
              columns={[
                { header: groupings.find((g) => g.by === by)!.label, cell: (x) => (x.id ? `${x.code} ${x.name}` : <span className="text-slate-500">{x.name}</span>), footer: "Total" },
                { header: "Revenue", align: "right", cell: (x) => money(x.revenue), footer: money(r.total.revenue) },
                ...used.map((c) => ({ header: c.label, align: "right" as const, cell: (x: ProfitabilityRow) => money(x.costs[c.key]), footer: money(r.total.costs[c.key]) })),
                { header: "Gross margin", align: "right", cell: (x) => money(x.grossMargin), footer: money(r.total.grossMargin) },
                { header: "GM %", align: "right", cell: (x) => percent(x.grossMarginPercent), footer: percent(r.total.grossMarginPercent) },
                { header: "Contribution", align: "right", cell: (x) => money(x.contribution), footer: money(r.total.contribution) },
              ]}
            />
          );
        }}
      </QueryState>
    </>
  );
}

// ---------------------------------------------------------------- Cost centre performance

interface CostCentrePerformanceRow {
  costCentreId: Guid | null;
  code: string;
  name: string;
  managerUserId: string | null;
  income: number;
  expenses: number;
  budget: number;
  variance: number;
  usedPercent: number | null;
  overBudget: boolean;
  overspends: { accountId: Guid; code: string; name: string; budget: number; actual: number; variance: number }[];
}

interface CostCentrePerformance {
  budgetName: string | null;
  rows: CostCentrePerformanceRow[];
  expenses: number;
  budget: number;
  variance: number;
}

export function CostCentrePerformancePage() {
  const [range, setRange] = useState(yearToDate);
  const report = useCompanyQuery<CostCentrePerformance>("cost-centre-performance", "/reports/cost-centre-performance", range);

  return (
    <>
      <PageHeader
        title="Cost centre performance"
        description="Spend against the approved budget for the accounting periods wholly inside the range, with the accounts that ran most over."
        actions={<RangeFields range={range} onChange={setRange} />}
      />
      <QueryState query={report}>
        {(r) => (
          <>
            <p className="mb-3 text-sm text-slate-600">{r.budgetName ? `Against budget “${r.budgetName}”.` : "No approved budget covers the range; showing spend only."}</p>
            <Table
              rows={r.rows}
              rowKey={(x) => x.costCentreId ?? "none"}
              columns={[
                { header: "Cost centre", cell: (x) => (x.costCentreId ? `${x.code} ${x.name}` : <span className="text-slate-500">{x.name}</span>), footer: "Total" },
                { header: "Manager", cell: (x) => x.managerUserId },
                { header: "Budget", align: "right", cell: (x) => money(x.budget), footer: money(r.budget) },
                { header: "Spent", align: "right", cell: (x) => money(x.expenses), footer: money(r.expenses) },
                {
                  header: "Variance",
                  align: "right",
                  cell: (x) => <span className={x.overBudget ? "font-medium text-red-700" : "text-emerald-700"}>{money(x.variance)}</span>,
                  footer: money(r.variance),
                },
                { header: "Used", align: "right", cell: (x) => percent(x.usedPercent) },
                {
                  header: "Most over budget",
                  cell: (x) =>
                    x.overspends
                      .slice(0, 3)
                      .map((o) => `${o.code} ${o.name} +${money(o.variance)}`)
                      .join("; "),
                },
              ]}
            />
          </>
        )}
      </QueryState>
    </>
  );
}

// ---------------------------------------------------------------- Contract WIP (IFRS 15)

interface ContractWipRow {
  projectId: Guid;
  code: string;
  name: string;
  customerId: Guid | null;
  contractValue: number;
  estimatedTotalCost: number | null;
  costToDate: number;
  percentComplete: number | null;
  revenueEarned: number;
  revenueInLedger: number;
  contractAsset: number;
  contractLiability: number;
  expectedLoss: number;
  lossProvision: number;
  warning: string | null;
}

interface ContractWip {
  asOf: IsoDate;
  currency: string;
  contracts: ContractWipRow[];
  contractAssets: number;
  contractLiabilities: number;
  lossProvisions: number;
}

export function ContractWipPage() {
  const companyId = useCompanyId();
  const path = useCompanyPath();
  const { can } = useSession();
  const [asOf, setAsOf] = useState(today());
  const report = useCompanyQuery<ContractWip>("contract-wip", "/reports/contract-wip", { asOf });
  const customers = byId(useParties("Receivables").data);
  const [form, setForm] = useState({ contractAssetAccountId: "", contractLiabilityAccountId: "", revenueAccountId: "", lossExpenseAccountId: "", lossProvisionAccountId: "" });
  const [drafted, setDrafted] = useState<{ id: Guid } | null>(null);
  const draft = useAction(
    () =>
      api.post<{ id: Guid }>(path("/reports/contract-wip/journal"), {
        asOf,
        ...form,
        lossExpenseAccountId: form.lossExpenseAccountId || null,
        lossProvisionAccountId: form.lossProvisionAccountId || null,
      }),
    setDrafted,
  );
  const byType = (type: string) => (a: { type: string; isControlAccount: boolean }) => a.type === type && !a.isControlAccount;

  return (
    <>
      <PageHeader
        title="Contract work in progress"
        description="Revenue on customer contracts is earned over time by the cost-to-cost method (IFRS 15): cost to date over estimated total cost. Unbilled work is a contract asset; billing ahead of work is a contract liability. Expected losses are provided for at once."
        actions={<Field label="As of">{(id) => <Input id={id} type="date" value={asOf} onChange={(e) => setAsOf(e.target.value)} />}</Field>}
      />
      <QueryState query={report}>
        {(r) => (
          <div className="space-y-4">
            <div className="grid gap-4 sm:grid-cols-3">
              <Summary label="Contract assets (unbilled)" value={money(r.contractAssets)} />
              <Summary label="Contract liabilities (billed ahead)" value={money(r.contractLiabilities)} />
              <Summary label="Loss provisions" value={money(r.lossProvisions)} strong={r.lossProvisions > 0} />
            </div>
            <Table
              dense
              rows={r.contracts}
              rowKey={(c) => c.projectId}
              empty="No customer contracts. Set a project's kind to Customer contract under Dimensions."
              columns={[
                { header: "Contract", cell: (c) => `${c.code} ${c.name}` },
                { header: "Customer", cell: (c) => (c.customerId ? customers.get(c.customerId)?.name : "") },
                { header: "Value", align: "right", cell: (c) => money(c.contractValue) },
                { header: "Estimated cost", align: "right", cell: (c) => (c.estimatedTotalCost == null ? "" : money(c.estimatedTotalCost)) },
                { header: "Cost to date", align: "right", cell: (c) => money(c.costToDate) },
                { header: "Complete", align: "right", cell: (c) => percent(c.percentComplete) },
                { header: "Earned", align: "right", cell: (c) => money(c.revenueEarned) },
                { header: "In ledger", align: "right", cell: (c) => money(c.revenueInLedger) },
                { header: "Asset", align: "right", cell: (c) => (c.contractAsset ? money(c.contractAsset) : "") },
                { header: "Liability", align: "right", cell: (c) => (c.contractLiability ? money(c.contractLiability) : "") },
                { header: "Loss provision", align: "right", cell: (c) => (c.lossProvision ? <Badge tone="red">{money(c.lossProvision)}</Badge> : "") },
                { header: "", cell: (c) => c.warning && <Badge tone="amber">{c.warning}</Badge> },
              ]}
            />
            {can(Permission.JournalsCreate) && (
              <Card title="Draft the adjustment journal">
                <p className="mb-3 text-sm text-slate-600">The journal is dated {date(asOf)}, reverses the next day, and goes for approval like any manual journal.</p>
                <form
                  className="grid gap-4 sm:grid-cols-3"
                  onSubmit={(e) => {
                    e.preventDefault();
                    draft.mutate();
                  }}
                >
                  <Field label="Contract asset account">
                    {(id) => <AccountSelect id={id} value={form.contractAssetAccountId} onChange={(v) => setForm({ ...form, contractAssetAccountId: v })} filter={byType("Asset")} required />}
                  </Field>
                  <Field label="Contract liability account">
                    {(id) => <AccountSelect id={id} value={form.contractLiabilityAccountId} onChange={(v) => setForm({ ...form, contractLiabilityAccountId: v })} filter={byType("Liability")} required />}
                  </Field>
                  <Field label="Contract revenue account">
                    {(id) => <AccountSelect id={id} value={form.revenueAccountId} onChange={(v) => setForm({ ...form, revenueAccountId: v })} filter={byType("Revenue")} required />}
                  </Field>
                  {r.lossProvisions > 0 && (
                    <>
                      <Field label="Loss expense account">
                        {(id) => <AccountSelect id={id} value={form.lossExpenseAccountId} onChange={(v) => setForm({ ...form, lossExpenseAccountId: v })} filter={byType("Expense")} required />}
                      </Field>
                      <Field label="Loss provision account">
                        {(id) => <AccountSelect id={id} value={form.lossProvisionAccountId} onChange={(v) => setForm({ ...form, lossProvisionAccountId: v })} filter={byType("Liability")} required />}
                      </Field>
                    </>
                  )}
                  <div className="flex items-end gap-3 sm:col-span-3">
                    <Button type="submit" busy={draft.isPending}>
                      Draft journal
                    </Button>
                    {drafted && (
                      <Link className="text-sm text-brand-700 hover:underline" to={`/c/${companyId}/journals/${drafted.id}`}>
                        Open the draft journal
                      </Link>
                    )}
                    <ErrorMessage error={draft.error} />
                  </div>
                </form>
              </Card>
            )}
          </div>
        )}
      </QueryState>
    </>
  );
}
