import { useState } from "react";
import { Link } from "react-router";
import { api, download } from "../api/client";
import { useAccounts, useAction, useCompanyId, useCompanyPath, useCompanyQuery } from "../api/hooks";
import type { IsoDate, TradeLedger } from "../api/types";
import { Permission, useSession } from "../auth/session";
import { ExportButtons } from "../components/Exports";
import { AccountSelect } from "../components/pickers";
import { Table } from "../components/Table";
import { Badge, Button, Card, ErrorMessage, Field, Input, PageHeader, QueryState } from "../components/ui";
import { date, humanize, money, today } from "../lib/format";

/** The previous calendar month, the usual VAT and withholding period. */
function lastMonth(): { from: IsoDate; to: IsoDate } {
  const [y, m] = today().split("-").map(Number) as [number, number];
  const year = m === 1 ? y - 1 : y;
  const month = m === 1 ? 12 : m - 1;
  const end = new Date(Date.UTC(year, month, 0)).getUTCDate();
  const mm = String(month).padStart(2, "0");
  return { from: `${year}-${mm}-01`, to: `${year}-${mm}-${end}` };
}

export function RangeFields({ range, onChange }: { range: { from: IsoDate; to: IsoDate }; onChange: (r: { from: IsoDate; to: IsoDate }) => void }) {
  return (
    <>
      <Field label="From">{(id) => <Input id={id} type="date" value={range.from} onChange={(e) => onChange({ ...range, from: e.target.value })} />}</Field>
      <Field label="To">{(id) => <Input id={id} type="date" value={range.to} onChange={(e) => onChange({ ...range, to: e.target.value })} />}</Field>
    </>
  );
}

interface VatReturnLine {
  taxCodeId: string;
  code: string;
  name: string;
  treatment: "Standard" | "ZeroRated" | "Exempt";
  taxableValue: number;
  vat: number;
}

interface VatReturn {
  currency: string;
  from: IsoDate;
  to: IsoDate;
  sales: VatReturnLine[];
  purchases: VatReturnLine[];
  outputVat: number;
  inputVat: number;
  withholdingVatCredits: number;
  netVatPayable: number;
  ledgerOutputVat: number;
  ledgerInputVat: number;
}

export interface VatSettlement {
  id: string;
  from: IsoDate;
  to: IsoDate;
  date: IsoDate;
  outputVat: number;
  inputVat: number;
  withholdingVatCredits: number;
  netVatPayable: number;
  payableAccountId: string;
  journalId: string | null;
  reversalJournalId: string | null;
  reversalReason: string | null;
  isReversed: boolean;
  settledBy: string;
  settledAt: string;
}

/**
 * Settling clears the period's VAT accounts, as the return declares them, onto the VAT payable account; paying KRA is then
 * a payment from that account. Shows the live settlement for the range, or the button to settle it.
 */
function VatSettlementPanel({ range, v }: { range: { from: IsoDate; to: IsoDate }; v: VatReturn }) {
  const path = useCompanyPath();
  const { can } = useSession();
  const accounts = useAccounts();
  const settlements = useCompanyQuery<VatSettlement[]>("vat-settlements", "/tax/vat-settlements", range);
  const suggested = accounts.data?.find((a) => a.code === "2205")?.id ?? "";
  const [account, setAccount] = useState("");
  const [reason, setReason] = useState("");
  const settle = useAction(() => api.post(path("/tax/vat-settlements"), { ...range, payableAccountId: account || suggested }));
  const reverse = useAction((id: string) => api.post(path(`/tax/vat-settlements/${id}/reverse`), { reason }));
  const live = settlements.data?.find((s) => !s.isReversed);
  const manage = can(Permission.TaxManage);

  if (live) {
    const exact = live.from === range.from && live.to === range.to;
    const changed = exact && live.netVatPayable !== v.netVatPayable;
    return (
      <Card title="Settlement">
        <p className="text-sm text-slate-700">
          {exact ? "This period" : `${date(live.from)} to ${date(live.to)}`} was settled on {date(live.date)}:{" "}
          {live.netVatPayable >= 0 ? `${money(live.netVatPayable)} moved to VAT payable` : `a credit of ${money(-live.netVatPayable)} carried forward`}.
        </p>
        {changed && (
          <p className="mt-2 rounded-md bg-amber-50 px-3 py-2 text-sm text-amber-900 ring-1 ring-amber-200">
            The return now shows {money(v.netVatPayable)}, so documents in the period changed after it was settled. Reverse the settlement and settle again.
          </p>
        )}
        {manage && (
          <div className="mt-3 flex flex-wrap items-end gap-2">
            <Field label="Reason for reversing">{(id) => <Input id={id} value={reason} onChange={(e) => setReason(e.target.value)} />}</Field>
            <Button variant="secondary" disabled={!reason.trim() || reverse.isPending} onClick={() => reverse.mutate(live.id)}>
              Reverse settlement
            </Button>
          </div>
        )}
        <ErrorMessage error={reverse.error} />
      </Card>
    );
  }
  if (!manage) return null;
  return (
    <Card title="Settle VAT for this period">
      <p className="text-sm text-slate-600">
        Clears output VAT, input VAT and withholding VAT credits for the period onto the VAT payable account. Pay KRA from that account afterwards.
      </p>
      <div className="mt-3 flex flex-wrap items-end gap-2">
        <Field label="VAT payable account">
          {(id) => <AccountSelect id={id} value={account || suggested} onChange={setAccount} filter={(a) => a.type === "Liability"} />}
        </Field>
        <Button disabled={!(account || suggested) || settle.isPending} onClick={() => settle.mutate()}>
          Settle {v.currency} {money(Math.abs(v.netVatPayable))}
        </Button>
      </div>
      <ErrorMessage error={settle.error} />
    </Card>
  );
}

interface VatScheduleRow {
  documentId: string;
  type: string;
  partyPin: string | null;
  partyName: string;
  number: string | null;
  date: IsoDate;
  taxCode: string;
  taxableValue: number;
  vat: number;
  originalNumber: string | null;
  originalDate: IsoDate | null;
}

function VatLines({ title, lines, total }: { title: string; lines: VatReturnLine[]; total: number }) {
  return (
    <Card title={title}>
      <Table
        dense
        rows={lines}
        rowKey={(l) => l.taxCodeId}
        empty="Nothing in the period."
        columns={[
          { header: "Tax code", cell: (l) => `${l.code} ${l.name}` },
          { header: "Treatment", cell: (l) => humanize(l.treatment) },
          { header: "Taxable value", align: "right", cell: (l) => money(l.taxableValue), footer: money(lines.reduce((s, l) => s + l.taxableValue, 0)) },
          { header: "VAT", align: "right", cell: (l) => money(l.vat), footer: money(total) },
        ]}
      />
    </Card>
  );
}

export function VatReturnPage() {
  const companyId = useCompanyId();
  const path = useCompanyPath();
  const [range, setRange] = useState(lastMonth);
  const [schedule, setSchedule] = useState<TradeLedger>("Receivables");
  const [error, setError] = useState<unknown>(null);
  const vat = useCompanyQuery<VatReturn>("vat-return", "/tax/vat-return", range);
  const rows = useCompanyQuery<VatScheduleRow[]>("vat-schedule", `/tax/vat-return/${schedule}`, range);
  const csv = (ledger: TradeLedger) => download(path(`/tax/vat-return/${ledger}`), { ...range, format: "csv" }, `vat3-${ledger}.csv`).catch(setError);

  return (
    <>
      <PageHeader
        title="VAT return"
        description="Output and input VAT for the period (KRA VAT3), from posted documents dated in it. The schedules download as CSV in the iTax column order."
        actions={
          <>
            <RangeFields range={range} onChange={setRange} />
            <ExportButtons report="vat-return" query={range} />
          </>
        }
      />
      <ErrorMessage error={error} />
      <QueryState query={vat}>
        {(v) => (
          <div className="space-y-4">
            <div className="grid gap-4 sm:grid-cols-4">
              <Summary label="Output VAT" value={money(v.outputVat)} />
              <Summary label="Input VAT" value={money(v.inputVat)} />
              <Summary label="Withholding VAT credits" value={money(v.withholdingVatCredits)} />
              <Summary label={v.netVatPayable >= 0 ? "Net VAT payable" : "Credit to carry forward"} value={`${v.currency} ${money(Math.abs(v.netVatPayable))}`} strong />
            </div>
            {(v.ledgerOutputVat !== v.outputVat || v.ledgerInputVat !== v.inputVat) && (
              <p className="rounded-md bg-amber-50 px-3 py-2 text-sm text-amber-900 ring-1 ring-amber-200">
                The ledger shows output VAT of {money(v.ledgerOutputVat)} and input VAT of {money(v.ledgerInputVat)} for the period. Differences usually come from manual journals to the VAT accounts.
              </p>
            )}
            <VatSettlementPanel range={range} v={v} />
            <div className="grid gap-4 lg:grid-cols-2">
              <VatLines title="Sales" lines={v.sales} total={v.outputVat} />
              <VatLines title="Purchases" lines={v.purchases} total={v.inputVat} />
            </div>
          </div>
        )}
      </QueryState>
      <div className="mt-6 mb-2 flex flex-wrap items-center justify-between gap-2">
        <div className="flex gap-1">
          {(["Receivables", "Payables"] as TradeLedger[]).map((l) => (
            <Button key={l} variant={schedule === l ? "primary" : "secondary"} onClick={() => setSchedule(l)}>
              {l === "Receivables" ? "Sales schedule" : "Purchases schedule"}
            </Button>
          ))}
        </div>
        <div className="flex gap-2">
          <Link to={`/c/${companyId}/tax/reconciliation`}>
            <Button variant="ghost">Reconcile tax accounts</Button>
          </Link>
          <Button variant="secondary" onClick={() => void csv(schedule)}>
            Download schedule CSV
          </Button>
          <Button variant="secondary" onClick={() => void download(path("/tax/vat-return/itax"), range, "vat3.zip").catch(setError)}>
            iTax VAT3 files (zip)
          </Button>
        </div>
      </div>
      <QueryState query={rows}>
        {(data) => (
          <Table
            dense
            rows={data}
            rowKey={(r) => `${r.documentId}-${r.taxCode}`}
            empty="No documents in the period."
            columns={[
              { header: "PIN", cell: (r) => r.partyPin ?? <Badge tone="amber">No PIN</Badge> },
              { header: "Name", cell: (r) => r.partyName },
              {
                header: "Number",
                cell: (r) =>
                  r.type === "Expense claim" ? (
                    r.number
                  ) : (
                    <Link className="text-brand-700 hover:underline" to={`/c/${companyId}/${schedule === "Receivables" ? "sales-invoices" : "bills"}/${r.documentId}`}>
                      {r.number}
                    </Link>
                  ),
              },
              { header: "Date", cell: (r) => date(r.date) },
              { header: "Type", cell: (r) => r.type },
              { header: "Tax code", cell: (r) => r.taxCode },
              { header: "Taxable value", align: "right", cell: (r) => money(r.taxableValue) },
              { header: "VAT", align: "right", cell: (r) => money(r.vat) },
            ]}
          />
        )}
      </QueryState>
    </>
  );
}

export function Summary({ label, value, strong, note }: { label: string; value: string; strong?: boolean; note?: string }) {
  return (
    <div className="rounded-lg bg-white p-4 shadow-sm ring-1 ring-slate-200">
      <p className="text-xs font-medium text-slate-500">{label}</p>
      <p className={strong ? "mt-1 text-xl font-semibold tabular-nums" : "mt-1 text-lg tabular-nums"}>{value}</p>
      {note && <p className="mt-1 text-xs text-slate-500">{note}</p>}
    </div>
  );
}

interface WithholdingRow {
  withholdingId: string;
  settlementId: string;
  ledger: TradeLedger;
  direction: string;
  kind: "WithholdingVat" | "WithholdingIncomeTax" | "Vat";
  taxCode: string;
  partyName: string;
  partyPin: string | null;
  settlementNumber: string | null;
  date: IsoDate;
  amount: number;
  baseAmount: number;
  currency: string;
  certificateNumber: string | null;
}

interface WithholdingRegister {
  rows: WithholdingRow[];
  deductedFromSuppliers: number;
  deductedByCustomers: number;
  missingCertificates: number;
}

export function WithholdingsPage() {
  const companyId = useCompanyId();
  const path = useCompanyPath();
  const { can } = useSession();
  const [range, setRange] = useState(lastMonth);
  const [editing, setEditing] = useState<{ id: string; number: string } | null>(null);
  const register = useCompanyQuery<WithholdingRegister>("withholdings", "/tax/withholdings", range);
  const save = useAction(
    ({ id, number }: { id: string; number: string }) => api.put<WithholdingRow>(path(`/tax/withholdings/${id}/certificate`), { certificateNumber: number }),
    () => setEditing(null),
  );

  return (
    <>
      <PageHeader
        title="Withholding tax"
        description="Withholding VAT and income tax deducted from supplier payments (to remit to KRA by the 20th) and deducted by customers (claimable once you hold their certificate)."
        actions={
          <>
            <RangeFields range={range} onChange={setRange} />
            <ExportButtons report="withholdings" query={range} />
          </>
        }
      />
      <ErrorMessage error={save.error} />
      <QueryState query={register}>
        {(r) => (
          <>
            <div className="mb-4 grid gap-4 sm:grid-cols-3">
              <Summary label="Deducted from suppliers (to remit)" value={money(r.deductedFromSuppliers)} />
              <Summary label="Deducted by customers (to claim)" value={money(r.deductedByCustomers)} />
              <Summary label="Certificates missing" value={String(r.missingCertificates)} />
            </div>
            <Table
              dense
              rows={r.rows}
              rowKey={(w) => w.withholdingId}
              empty="No withholdings in the period."
              columns={[
                { header: "Date", cell: (w) => date(w.date) },
                { header: "Direction", cell: (w) => w.direction },
                { header: "Tax", cell: (w) => w.taxCode },
                { header: "Party", cell: (w) => `${w.partyName}${w.partyPin ? ` (${w.partyPin})` : ""}` },
                {
                  header: "Settlement",
                  cell: (w) => (
                    <Link className="text-brand-700 hover:underline" to={`/c/${companyId}/${w.ledger === "Receivables" ? "receipts" : "payments"}/${w.settlementId}`}>
                      {w.settlementNumber}
                    </Link>
                  ),
                },
                { header: "Amount", align: "right", cell: (w) => `${w.currency} ${money(w.amount)}` },
                {
                  header: "Certificate",
                  cell: (w) =>
                    editing?.id === w.withholdingId ? (
                      <form
                        className="flex gap-1"
                        onSubmit={(e) => {
                          e.preventDefault();
                          save.mutate(editing);
                        }}
                      >
                        <Input aria-label="Certificate number" value={editing.number} onChange={(e) => setEditing({ ...editing, number: e.target.value })} required />
                        <Button type="submit" busy={save.isPending}>
                          Save
                        </Button>
                      </form>
                    ) : w.certificateNumber ? (
                      w.certificateNumber
                    ) : can(Permission.TaxManage) ? (
                      <Button variant="ghost" onClick={() => setEditing({ id: w.withholdingId, number: "" })}>
                        Record…
                      </Button>
                    ) : (
                      <Badge tone="amber">Missing</Badge>
                    ),
                },
              ]}
            />
          </>
        )}
      </QueryState>
    </>
  );
}

interface CashFlowLine {
  description: string;
  amount: number;
  accountId: string | null;
  code: string | null;
}

interface CashFlowStatement {
  currency: string;
  profitForPeriod: number;
  operating: CashFlowLine[];
  netOperating: number;
  investing: CashFlowLine[];
  netInvesting: number;
  financing: CashFlowLine[];
  netFinancing: number;
  exchangeEffectOnCash: number;
  netChange: number;
  openingCash: number;
  closingCash: number;
}

function FlowRows({ title, lines, total, totalLabel }: { title: string; lines: CashFlowLine[]; total: number; totalLabel: string }) {
  return (
    <>
      <tr>
        <td colSpan={2} className="px-3 pt-4 pb-1 font-semibold text-slate-800">
          {title}
        </td>
      </tr>
      {lines.map((l, i) => (
        <tr key={`${l.description}-${i}`}>
          <td className="px-3 py-1 pl-6">{l.description}</td>
          <td className="px-3 py-1 text-right tabular-nums">{money(l.amount)}</td>
        </tr>
      ))}
      <tr className="font-medium">
        <td className="px-3 py-1">{totalLabel}</td>
        <td className="border-t border-slate-300 px-3 py-1 text-right tabular-nums">{money(total)}</td>
      </tr>
    </>
  );
}

export function CashFlowPage() {
  const [range, setRange] = useState(() => ({ from: `${today().slice(0, 4)}-01-01`, to: today() }));
  const report = useCompanyQuery<CashFlowStatement>("cash-flow", "/reports/cash-flow", range);
  return (
    <>
      <PageHeader
        title="Statement of cash flows"
        description="Indirect method (IAS 7; IFRS for SMEs Section 7), from the movement on every balance sheet account."
        actions={
          <>
            <RangeFields range={range} onChange={setRange} />
            <ExportButtons report="cash-flow" query={range} />
            <Button variant="secondary" onClick={() => window.print()} className="self-end">
              Print
            </Button>
          </>
        }
      />
      <QueryState query={report}>
        {(c) => (
          <div className="max-w-3xl overflow-hidden rounded-lg bg-white shadow-sm ring-1 ring-slate-200">
            <table className="w-full text-sm">
              <tbody>
                <tr>
                  <td className="px-3 pt-3">Profit for the period</td>
                  <td className="px-3 pt-3 text-right tabular-nums">{money(c.profitForPeriod)}</td>
                </tr>
                <FlowRows title="Operating activities" lines={c.operating} total={c.netOperating} totalLabel="Net cash from operating activities" />
                <FlowRows title="Investing activities" lines={c.investing} total={c.netInvesting} totalLabel="Net cash used in investing activities" />
                <FlowRows title="Financing activities" lines={c.financing} total={c.netFinancing} totalLabel="Net cash from financing activities" />
                <tr>
                  <td className="px-3 pt-4">Effect of exchange rate changes on cash</td>
                  <td className="px-3 pt-4 text-right tabular-nums">{money(c.exchangeEffectOnCash)}</td>
                </tr>
                <tr className="font-semibold">
                  <td className="px-3 py-1">Net change in cash</td>
                  <td className="px-3 py-1 text-right tabular-nums">{money(c.netChange)}</td>
                </tr>
                <tr>
                  <td className="px-3 py-1">Cash at the start of the period</td>
                  <td className="px-3 py-1 text-right tabular-nums">{money(c.openingCash)}</td>
                </tr>
                <tr className="font-semibold">
                  <td className="px-3 pt-1 pb-3">Cash at the end of the period ({c.currency})</td>
                  <td className="border-t-2 border-double border-slate-400 px-3 pt-1 pb-3 text-right tabular-nums">{money(c.closingCash)}</td>
                </tr>
              </tbody>
            </table>
          </div>
        )}
      </QueryState>
    </>
  );
}
