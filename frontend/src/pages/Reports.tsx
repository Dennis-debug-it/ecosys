import { type ReactNode, useState } from "react";
import { Link } from "react-router";
import { useCompanyId, useCompanyQuery } from "../api/hooks";
import type { AgeingReport, BalanceSheet, ControlReconciliation, ProfitAndLoss, StatementSection, TradeLedger, TrialBalance } from "../api/types";
import { ExportButtons } from "../components/Exports";
import { Table } from "../components/Table";
import { Badge, Button, Card, Field, Input, PageHeader, QueryState } from "../components/ui";
import { date, money, moneyOrBlank, startOfYear, today } from "../lib/format";
import { partyResource } from "./trade";

function DateInput({ label, value, onChange }: { label: string; value: string; onChange: (v: string) => void }) {
  return <Field label={label}>{(id) => <Input id={id} type="date" value={value} onChange={(e) => onChange(e.target.value)} />}</Field>;
}

function PrintButton() {
  return (
    <Button variant="secondary" onClick={() => window.print()} className="self-end">
      Print
    </Button>
  );
}

export function TrialBalancePage() {
  const companyId = useCompanyId();
  const [range, setRange] = useState({ from: startOfYear(today()), asOf: today() });
  const tb = useCompanyQuery<TrialBalance>("trial-balance", "/reports/trial-balance", range);

  return (
    <>
      <PageHeader
        title="Trial balance"
        description="Closing balances, and movements in the period, in base currency. Select an account to see its postings."
        actions={
          <>
            <DateInput label="Movements from" value={range.from} onChange={(from) => setRange({ ...range, from })} />
            <DateInput label="As at" value={range.asOf} onChange={(asOf) => setRange({ ...range, asOf })} />
            <PrintButton />
            <ExportButtons report="trial-balance" query={range} />
          </>
        }
      />
      <QueryState query={tb}>
        {(data) => (
          <>
            {!data.isBalanced && <p className="mb-3 text-sm font-medium text-red-700">The trial balance does not balance. Report this: the database refuses unbalanced journals.</p>}
            <Table
              dense
              rows={data.rows}
              rowKey={(r) => r.accountId}
              columns={[
                {
                  header: "Account",
                  cell: (r) => (
                    <Link className="text-brand-700 hover:underline" to={`/c/${companyId}/accounts/${r.accountId}`}>
                      {r.code} {r.name}
                    </Link>
                  ),
                  footer: `Totals (${data.currency})`,
                },
                { header: "Type", cell: (r) => r.type },
                { header: "Period debit", align: "right", cell: (r) => moneyOrBlank(r.periodDebit) },
                { header: "Period credit", align: "right", cell: (r) => moneyOrBlank(r.periodCredit) },
                { header: "Debit", align: "right", cell: (r) => moneyOrBlank(r.debit), footer: money(data.totalDebit) },
                { header: "Credit", align: "right", cell: (r) => moneyOrBlank(r.credit), footer: money(data.totalCredit) },
              ]}
            />
          </>
        )}
      </QueryState>
    </>
  );
}

function Section({ section, sign = 1 }: { section: StatementSection; sign?: number }) {
  return (
    <>
      <tr>
        <td colSpan={2} className="px-3 pt-4 pb-1 font-semibold text-slate-800">
          {section.title}
        </td>
      </tr>
      {section.lines.map((l) => (
        <tr key={l.accountId}>
          <td className="px-3 py-1 pl-6">
            {l.code} {l.name}
          </td>
          <td className="px-3 py-1 text-right tabular-nums">{money(sign * l.amount)}</td>
        </tr>
      ))}
      <tr className="border-t border-slate-200">
        <td className="px-3 py-1 pl-6 text-slate-600">Total {section.title.toLowerCase()}</td>
        <td className="px-3 py-1 text-right font-medium tabular-nums">{money(sign * section.total)}</td>
      </tr>
    </>
  );
}

function TotalRow({ label, amount, strong }: { label: string; amount: number; strong?: boolean }) {
  return (
    <tr className={strong ? "border-t-2 border-b-4 border-double border-slate-400" : "border-t border-slate-300"}>
      <td className="px-3 py-2 font-semibold">{label}</td>
      <td className="px-3 py-2 text-right font-semibold tabular-nums">{money(amount)}</td>
    </tr>
  );
}

function Statement({ title, children }: { title: string; children: ReactNode }) {
  return (
    <div className="max-w-3xl overflow-hidden rounded-lg bg-white shadow-sm ring-1 ring-slate-200">
      <table className="w-full text-sm">
        <caption className="border-b border-slate-200 px-3 py-3 text-left text-sm font-semibold">{title}</caption>
        <tbody>{children}</tbody>
      </table>
    </div>
  );
}

export function ProfitAndLossPage() {
  const [range, setRange] = useState({ from: startOfYear(today()), to: today() });
  const pl = useCompanyQuery<ProfitAndLoss>("profit-and-loss", "/reports/profit-and-loss", range);
  const order = ["Revenue", "CostOfSales"];
  return (
    <>
      <PageHeader
        title="Profit and loss"
        description="IFRS for SMEs layout, expenses by function. Amounts as presented."
        actions={
          <>
            <DateInput label="From" value={range.from} onChange={(from) => setRange({ ...range, from })} />
            <DateInput label="To" value={range.to} onChange={(to) => setRange({ ...range, to })} />
            <PrintButton />
            <ExportButtons report="profit-and-loss" query={{ from: range.from, to: range.to }} />
          </>
        }
      />
      <QueryState query={pl}>
        {(data) => {
          // Sections with nothing in them are left out, as on a presented statement.
          const sections = (cats: string[], include: boolean) =>
            data.sections.filter((s) => cats.includes(s.category) === include && (s.lines.length > 0 || s.total !== 0));
          const operating = sections(["Revenue", "CostOfSales", "OtherIncome", "FinanceCost", "IncomeTaxExpense"], false);
          return (
            <Statement title={`For the period ${date(data.from)} to ${date(data.to)} (${data.currency})`}>
              {sections(order, true).map((s) => (
                <Section key={s.category} section={s} />
              ))}
              <TotalRow label="Gross profit" amount={data.grossProfit} />
              {sections(["OtherIncome"], true).map((s) => (
                <Section key={s.category} section={s} />
              ))}
              {operating.map((s) => (
                <Section key={s.category} section={s} />
              ))}
              <TotalRow label="Operating profit" amount={data.operatingProfit} />
              {sections(["FinanceCost"], true).map((s) => (
                <Section key={s.category} section={s} />
              ))}
              <TotalRow label="Profit before tax" amount={data.profitBeforeTax} />
              {sections(["IncomeTaxExpense"], true).map((s) => (
                <Section key={s.category} section={s} />
              ))}
              <TotalRow label="Profit for the period" amount={data.profitForPeriod} strong />
            </Statement>
          );
        }}
      </QueryState>
    </>
  );
}

export function BalanceSheetPage() {
  const [asOf, setAsOf] = useState(today());
  const bs = useCompanyQuery<BalanceSheet>("balance-sheet", "/reports/balance-sheet", { asOf });
  return (
    <>
      <PageHeader
        title="Balance sheet"
        description="Statement of financial position."
        actions={
          <>
            <DateInput label="As at" value={asOf} onChange={setAsOf} />
            <PrintButton />
            <ExportButtons report="balance-sheet" query={{ asOf }} />
          </>
        }
      />
      <QueryState query={bs}>
        {(data) => (
          <Statement title={`As at ${date(data.asOf)} (${data.currency})`}>
            {data.assets.map((s) => (
              <Section key={s.category} section={s} />
            ))}
            <TotalRow label="Total assets" amount={data.totalAssets} strong />
            {data.liabilities.map((s) => (
              <Section key={s.category} section={s} />
            ))}
            <TotalRow label="Total liabilities" amount={data.totalLiabilities} />
            {data.equity.map((s) => (
              <Section key={s.category} section={s} />
            ))}
            {data.unclosedProfit !== 0 && (
              <tr>
                <td className="px-3 py-1 pl-6">Profit for the year not yet closed</td>
                <td className="px-3 py-1 text-right tabular-nums">{money(data.unclosedProfit)}</td>
              </tr>
            )}
            <TotalRow label="Total equity" amount={data.totalEquity} />
            <TotalRow label="Total liabilities and equity" amount={data.totalLiabilities + data.totalEquity} strong />
          </Statement>
        )}
      </QueryState>
    </>
  );
}

export function AgeingPage({ ledger }: { ledger: TradeLedger }) {
  const companyId = useCompanyId();
  const [asOf, setAsOf] = useState(today());
  const resource = ledger === "Receivables" ? "receivables" : "payables";
  const ageing = useCompanyQuery<AgeingReport>("ageing", `/${resource}/ageing`, { asOf });
  const rec = useCompanyQuery<ControlReconciliation>("control-rec", `/${resource}/reconciliation`, { asOf });
  const bucket = (key: keyof AgeingReport["baseTotals"], header: string) => ({
    header,
    align: "right" as const,
    cell: (r: AgeingReport["rows"][number]) => moneyOrBlank(r.amounts[key]),
  });

  return (
    <>
      <PageHeader
        title={ledger === "Receivables" ? "Receivables ageing" : "Payables ageing"}
        description="By due date. Amounts in each party's currency; totals in base currency."
        actions={
          <>
            <DateInput label="As at" value={asOf} onChange={setAsOf} />
            <PrintButton />
            <ExportButtons report="ageing" query={{ asOf, ledger }} />
          </>
        }
      />
      <QueryState query={ageing}>
        {(data) => (
          <Table
            dense
            rows={data.rows}
            rowKey={(r) => r.partyId}
            columns={[
              {
                header: ledger === "Receivables" ? "Customer" : "Supplier",
                cell: (r) => (
                  <Link className="text-brand-700 hover:underline" to={`/c/${companyId}/${partyResource(ledger)}/${r.partyId}`}>
                    {r.code} {r.name}
                  </Link>
                ),
                footer: `Totals (${data.baseCurrency})`,
              },
              { header: "Cur.", cell: (r) => r.currencyCode },
              { ...bucket("current", "Current"), footer: money(data.baseTotals.current) },
              { ...bucket("days1To30", "1–30"), footer: money(data.baseTotals.days1To30) },
              { ...bucket("days31To60", "31–60"), footer: money(data.baseTotals.days31To60) },
              { ...bucket("days61To90", "61–90"), footer: money(data.baseTotals.days61To90) },
              { ...bucket("over90", "Over 90"), footer: money(data.baseTotals.over90) },
              { header: "Unapplied", align: "right", cell: (r) => (r.amounts.unapplied ? money(-r.amounts.unapplied) : ""), footer: money(-data.baseTotals.unapplied) },
              { header: "Balance", align: "right", cell: (r) => money(r.amounts.balance), footer: money(data.baseTotals.balance) },
            ]}
          />
        )}
      </QueryState>
      <Card title="Control account reconciliation" className="mt-6 max-w-3xl">
        <QueryState query={rec}>
          {(data) => (
            <>
              <p className="mb-3 text-sm">
                {data.isReconciled ? <Badge tone="green">Reconciled</Badge> : <Badge tone="red">Difference</Badge>} The sub-ledger total must equal its general ledger control account.
              </p>
              <Table
                dense
                rows={data.rows}
                rowKey={(r) => r.accountCode}
                columns={[
                  { header: "Control account", cell: (r) => `${r.accountCode} ${r.accountName}` },
                  { header: "Sub-ledger", align: "right", cell: (r) => money(r.subLedger) },
                  { header: "General ledger", align: "right", cell: (r) => money(r.generalLedger) },
                  { header: "Difference", align: "right", cell: (r) => money(r.difference) },
                ]}
              />
            </>
          )}
        </QueryState>
      </Card>
    </>
  );
}
