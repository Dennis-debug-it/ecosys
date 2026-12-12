import { useState } from "react";
import { useNavigate, useParams } from "react-router";
import { api } from "../api/client";
import { byId, useAction, useBankAccounts, useCompanyId, useCompanyPath, useCompanyQuery, useParties } from "../api/hooks";
import type { BankAccount, BankAccountKind, CashPosition, MpesaTransaction, ReconciliationItem, ReconciliationPreview, StatementImport, StatementLine } from "../api/types";
import { Permission, useSession } from "../auth/session";
import { AccountSelect } from "../components/pickers";
import { Table } from "../components/Table";
import { AmountInput, Badge, Button, Card, ErrorMessage, Field, Input, PageHeader, QueryState, Select, StatusBadge } from "../components/ui";
import { date, dateTime, money, parseAmount, today } from "../lib/format";

export function BankAccounts() {
  const companyId = useCompanyId();
  const navigate = useNavigate();
  const { can } = useSession();
  const [adding, setAdding] = useState(false);
  const position = useCompanyQuery<CashPosition>("cash-position", "/bank-accounts/position", { asOf: today() });
  const banks = useBankAccounts();
  const balances = new Map((position.data?.accounts ?? []).map((a) => [a.bankAccountId, a]));

  return (
    <>
      <PageHeader
        title="Bank and cash accounts"
        description="Each is linked to a cash-and-bank account in the ledger. Import statements to match and reconcile."
        actions={can(Permission.CashManage) && <Button onClick={() => setAdding(!adding)}>New account</Button>}
      />
      {adding && <NewBankAccount onDone={() => setAdding(false)} />}
      <QueryState query={banks}>
        {(rows) => (
          <Table
            rows={rows}
            rowKey={(b) => b.id}
            onRowClick={(b) => navigate(`/c/${companyId}/bank-accounts/${b.id}`)}
            columns={[
              { header: "Code", cell: (b) => <span className="font-medium">{b.code}</span> },
              { header: "Name", cell: (b) => b.name },
              { header: "Kind", cell: (b) => b.kind },
              { header: "Bank", cell: (b) => [b.bankName, b.accountNumber].filter(Boolean).join(" · ") },
              { header: "Reconciled to", cell: (b) => date(b.reconciledTo) },
              { header: "Balance", align: "right", cell: (b) => `${b.currencyCode} ${money(balances.get(b.id)?.balance ?? 0)}` },
              { header: "Base", align: "right", cell: (b) => money(balances.get(b.id)?.baseBalance ?? 0), footer: money(position.data?.totalBase) },
            ]}
          />
        )}
      </QueryState>
    </>
  );
}

function NewBankAccount({ onDone }: { onDone: () => void }) {
  const path = useCompanyPath();
  const [form, setForm] = useState({ code: "", name: "", kind: "Bank" as BankAccountKind, glAccountId: "", bankName: "", accountNumber: "", branchCode: "" });
  const save = useAction(
    () => api.post<BankAccount>(path("/bank-accounts"), { ...form, bankName: form.bankName || null, accountNumber: form.accountNumber || null, branchCode: form.branchCode || null }),
    onDone,
  );
  return (
    <Card title="New bank or cash account" className="mb-6">
      <form
        className="grid grid-cols-1 gap-4 sm:grid-cols-4"
        onSubmit={(e) => {
          e.preventDefault();
          save.mutate();
        }}
      >
        <Field label="Code">{(id) => <Input id={id} value={form.code} onChange={(e) => setForm({ ...form, code: e.target.value })} required />}</Field>
        <Field label="Name">{(id) => <Input id={id} value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} required />}</Field>
        <Field label="Kind">
          {(id) => (
            <Select id={id} value={form.kind} onChange={(e) => setForm({ ...form, kind: e.target.value as BankAccountKind })}>
              <option value="Bank">Bank</option>
              <option value="MobileMoney">Mobile money (M-Pesa)</option>
              <option value="Cash">Cash</option>
              <option value="PettyCash">Petty cash</option>
            </Select>
          )}
        </Field>
        <Field label="Ledger account">
          {(id) => <AccountSelect id={id} value={form.glAccountId} onChange={(v) => setForm({ ...form, glAccountId: v })} filter={(a) => a.category === "CashAndBank" && !a.isControlAccount} required />}
        </Field>
        <Field label="Bank">{(id) => <Input id={id} value={form.bankName} onChange={(e) => setForm({ ...form, bankName: e.target.value })} />}</Field>
        <Field label="Account number">{(id) => <Input id={id} value={form.accountNumber} onChange={(e) => setForm({ ...form, accountNumber: e.target.value })} />}</Field>
        <Field label="Branch code">{(id) => <Input id={id} value={form.branchCode} onChange={(e) => setForm({ ...form, branchCode: e.target.value })} />}</Field>
        <div className="flex items-end justify-end gap-2">
          <Button variant="secondary" onClick={onDone}>
            Cancel
          </Button>
          <Button type="submit" busy={save.isPending}>
            Save
          </Button>
        </div>
        <div className="sm:col-span-4">
          <ErrorMessage error={save.error} />
        </div>
      </form>
    </Card>
  );
}

export function BankAccountDetail() {
  const { bankAccountId } = useParams();
  const path = useCompanyPath();
  const { can } = useSession();
  const bank = useCompanyQuery<BankAccount>("bank-account", `/bank-accounts/${bankAccountId}`);
  const [asOf, setAsOf] = useState(today());
  const [statementBalance, setStatementBalance] = useState("");
  const [showMatched, setShowMatched] = useState(false);
  const balance = parseAmount(statementBalance);
  const preview = useCompanyQuery<ReconciliationPreview>("reconciliation", `/bank-accounts/${bankAccountId}/reconciliation`, {
    asOf,
    statementBalance: statementBalance && !Number.isNaN(balance) ? balance : undefined,
  });
  const lines = useCompanyQuery<StatementLine[]>("statement-lines", `/bank-accounts/${bankAccountId}/statement-lines`, { matched: showMatched ? undefined : false, to: asOf });
  const [uploaded, setUploaded] = useState<StatementImport | null>(null);
  const upload = useAction((file: File) => api.upload<StatementImport>(path(`/bank-accounts/${bankAccountId}/statements`), file), setUploaded);
  const autoMatch = useAction(() => api.post<{ matched: number }>(path(`/bank-accounts/${bankAccountId}/statement-lines/auto-match`)));
  const complete = useAction(() => api.post(path(`/bank-accounts/${bankAccountId}/reconciliations`), { statementDate: asOf, statementBalance: balance }));

  return (
    <QueryState query={bank}>
      {(b) => (
        <>
          <PageHeader
            title={`${b.code} ${b.name}`}
            description={`${b.kind} account in ${b.currencyCode}${b.reconciledTo ? `, reconciled to ${date(b.reconciledTo)}` : ""}.`}
            actions={
              can(Permission.CashManage) && (
                <>
                  <label className="inline-flex cursor-pointer items-center rounded-md bg-white px-3 py-1.5 text-sm font-medium shadow-sm ring-1 ring-slate-300 ring-inset hover:bg-slate-50">
                    {upload.isPending ? "Importing…" : "Import statement (CSV or Excel)"}
                    <input
                      type="file"
                      accept=".csv,text/csv,.xlsx,application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"
                      className="sr-only"
                      onChange={(e) => {
                        const file = e.target.files?.[0];
                        if (file) upload.mutate(file);
                        e.target.value = "";
                      }}
                    />
                  </label>
                  <Button variant="secondary" busy={autoMatch.isPending} onClick={() => autoMatch.mutate()}>
                    Auto-match
                  </Button>
                </>
              )
            }
          />
          <ErrorMessage error={upload.error ?? autoMatch.error ?? complete.error} />
          {uploaded && (
            <p className="mb-4 rounded-md bg-emerald-50 px-3 py-2 text-sm text-emerald-900">
              {uploaded.fileName}: {uploaded.lineCount} lines imported, {uploaded.duplicateCount} already held, {uploaded.matched} matched automatically.
            </p>
          )}
          {autoMatch.data && <p className="mb-4 text-sm text-slate-700">{autoMatch.data.matched} statement lines matched.</p>}

          <div className="grid grid-cols-1 gap-6 xl:grid-cols-2">
            <Card
              title="Statement lines"
              actions={
                <label className="flex items-center gap-2 text-xs text-slate-600">
                  <input type="checkbox" checked={showMatched} onChange={(e) => setShowMatched(e.target.checked)} /> Show matched
                </label>
              }
            >
              <QueryState query={lines}>
                {(rows) => <StatementLines rows={rows} bankAccountId={b.id} candidates={[...(preview.data?.unclearedReceipts ?? []), ...(preview.data?.unclearedPayments ?? [])]} />}
              </QueryState>
            </Card>
            <Card title="Reconciliation">
              <div className="mb-4 flex flex-wrap items-end gap-3">
                <Field label="Statement date">{(id) => <Input id={id} type="date" value={asOf} onChange={(e) => setAsOf(e.target.value)} />}</Field>
                <Field label="Statement closing balance">{(id) => <AmountInput id={id} value={statementBalance} onChange={(e) => setStatementBalance(e.target.value)} />}</Field>
              </div>
              <QueryState query={preview}>
                {(p) => (
                  <>
                    <table className="w-full text-sm">
                      <tbody className="tabular-nums">
                        <RecRow label="Balance per ledger" amount={p.bookBalance} />
                        <RecRow label={`Less receipts not yet on the statement (${p.unclearedReceipts.length})`} amount={-total(p.unclearedReceipts)} />
                        <RecRow label={`Add payments not yet on the statement (${p.unclearedPayments.length})`} amount={-total(p.unclearedPayments)} />
                        <RecRow label={`Statement lines not yet in the ledger (${p.unmatchedStatementLines.length})`} amount={total(p.unmatchedStatementLines)} />
                        {p.bankOnlyItems.length > 0 && <RecRow label="Matched to other accounts' postings" amount={total(p.bankOnlyItems)} />}
                        <RecRow label="Adjusted balance" amount={p.adjustedBookBalance} strong />
                        {p.statementBalance !== null && <RecRow label="Balance per statement" amount={p.statementBalance} />}
                        {p.difference !== null && <RecRow label="Difference" amount={p.difference} strong />}
                      </tbody>
                    </table>
                    {can(Permission.CashReconcile) && (
                      <div className="mt-4 flex items-center justify-end gap-3">
                        {p.unmatchedStatementLines.length > 0 && <span className="text-xs text-slate-500">Match or book every statement line first.</span>}
                        <Button busy={complete.isPending} disabled={p.difference !== 0 || p.unmatchedStatementLines.length > 0} onClick={() => complete.mutate()}>
                          Complete reconciliation
                        </Button>
                      </div>
                    )}
                    {p.unclearedReceipts.length + p.unclearedPayments.length > 0 && (
                      <>
                        <h3 className="mt-6 mb-2 text-xs font-semibold text-slate-600">In the ledger, not yet on the statement</h3>
                        <ItemTable items={[...p.unclearedReceipts, ...p.unclearedPayments]} />
                      </>
                    )}
                  </>
                )}
              </QueryState>
            </Card>
          </div>
        </>
      )}
    </QueryState>
  );
}

const total = (items: ReconciliationItem[]) => items.reduce((s, i) => s + i.amount, 0);

function RecRow({ label, amount, strong }: { label: string; amount: number; strong?: boolean }) {
  return (
    <tr className={strong ? "border-t border-slate-300 font-semibold" : ""}>
      <td className="py-1">{label}</td>
      <td className="py-1 text-right">{money(amount)}</td>
    </tr>
  );
}

function ItemTable({ items }: { items: ReconciliationItem[] }) {
  return (
    <Table
      dense
      rows={items}
      rowKey={(i) => i.id}
      columns={[
        { header: "Date", cell: (i) => date(i.date) },
        { header: "Number", cell: (i) => i.number },
        { header: "Reference", cell: (i) => i.reference },
        { header: "Amount", align: "right", cell: (i) => money(i.amount) },
      ]}
    />
  );
}

function StatementLines({ rows, bankAccountId, candidates }: { rows: StatementLine[]; bankAccountId: string; candidates: ReconciliationItem[] }) {
  const path = useCompanyPath();
  const { can } = useSession();
  const [open, setOpen] = useState<string | null>(null);
  const [choice, setChoice] = useState({ journalLineId: "", accountId: "" });
  const match = useAction((lineId: string) => {
    // An item uncleared at cut-over is matched as an opening item, not a ledger line.
    const opening = candidates.find((c) => c.id === choice.journalLineId)?.isOpeningItem;
    return api.post(path(`/bank-accounts/${bankAccountId}/statement-lines/${lineId}/match`),
      opening ? { openingItemId: choice.journalLineId } : { journalLineId: choice.journalLineId });
  }, () => setOpen(null));
  const unmatch = useAction((lineId: string) => api.delete(path(`/bank-accounts/${bankAccountId}/statement-lines/${lineId}/match`)));
  const book = useAction((line: StatementLine) => api.post(path(`/bank-accounts/${bankAccountId}/statement-lines/${line.id}/book`), { accountId: choice.accountId, description: line.description }), () => setOpen(null));
  const manage = can(Permission.CashManage);

  return (
    <>
      <ErrorMessage error={match.error ?? unmatch.error ?? book.error} />
      <Table
        dense
        rows={rows}
        rowKey={(l) => l.id}
        empty="No statement lines. Import a statement."
        columns={[
          { header: "Date", cell: (l) => date(l.date) },
          {
            header: "Details",
            cell: (l) => (
              <div>
                <div>{l.description}</div>
                <div className="text-xs text-slate-500">{l.reference}</div>
                {open === l.id && (
                  <div className="mt-2 space-y-2 rounded-md bg-slate-50 p-2">
                    <div className="flex gap-2">
                      <Select aria-label="Ledger item" value={choice.journalLineId} onChange={(e) => setChoice({ ...choice, journalLineId: e.target.value })}>
                        <option value="">Match to a ledger item…</option>
                        {candidates
                          .filter((c) => c.amount === l.amount)
                          .map((c) => (
                            <option key={c.id} value={c.id}>
                              {date(c.date)} {c.isOpeningItem ? "At cut-over" : c.number} {c.reference} {money(c.amount)}
                            </option>
                          ))}
                      </Select>
                      <Button disabled={!choice.journalLineId} busy={match.isPending} onClick={() => match.mutate(l.id)}>
                        Match
                      </Button>
                    </div>
                    <div className="flex gap-2">
                      <AccountSelect aria-label="Book to account" value={choice.accountId} onChange={(v) => setChoice({ ...choice, accountId: v })} filter={(a) => !a.isControlAccount} placeholder="Or book to an account (charges, interest)…" />
                      <Button variant="secondary" disabled={!choice.accountId} busy={book.isPending} onClick={() => book.mutate(l)}>
                        Book
                      </Button>
                    </div>
                  </div>
                )}
              </div>
            ),
          },
          { header: "Amount", align: "right", cell: (l) => money(l.amount) },
          {
            header: "",
            cell: (l) =>
              l.reconciliationId ? (
                <Badge tone="green">Reconciled</Badge>
              ) : l.matchedJournalLineId || l.matchedOpeningItemId ? (
                manage ? (
                  <Button variant="ghost" onClick={() => unmatch.mutate(l.id)}>
                    Unmatch
                  </Button>
                ) : (
                  <Badge tone="blue">Matched</Badge>
                )
              ) : (
                manage && (
                  <Button
                    variant="ghost"
                    onClick={() => {
                      setOpen(open === l.id ? null : l.id);
                      setChoice({ journalLineId: "", accountId: "" });
                    }}
                  >
                    {open === l.id ? "Close" : "Resolve"}
                  </Button>
                )
              ),
          },
        ]}
      />
    </>
  );
}

export function Mpesa() {
  const path = useCompanyPath();
  const [status, setStatus] = useState("Suspense");
  const customers = useParties("Receivables");
  const transactions = useCompanyQuery<MpesaTransaction[]>("mpesa", "/mpesa/transactions", { status: status || undefined });
  const [assign, setAssign] = useState<Record<string, string>>({});
  const doAssign = useAction((t: MpesaTransaction) => api.post(path(`/mpesa/transactions/${t.id}/assign`), { customerId: assign[t.id] }));
  const customerMap = byId(customers.data);

  return (
    <>
      <PageHeader
        title="M-Pesa"
        description="Paybill and Till payments received through Daraja. Payments that name an invoice or customer account are receipted automatically; the rest wait in suspense for you to assign."
        actions={
          <Select aria-label="Status" value={status} onChange={(e) => setStatus(e.target.value)} className="w-44">
            <option value="Suspense">In suspense</option>
            <option value="Receipted">Receipted</option>
            <option value="Assigned">Assigned</option>
            <option value="Received">Not yet processed</option>
            <option value="">All</option>
          </Select>
        }
      />
      <ErrorMessage error={doAssign.error} />
      <QueryState query={transactions}>
        {(rows) => (
          <Table
            rows={rows}
            rowKey={(t) => t.id}
            empty="No M-Pesa payments here."
            columns={[
              { header: "Time", cell: (t) => dateTime(t.transTime) },
              { header: "M-Pesa code", cell: (t) => <span className="font-mono">{t.transId}</span> },
              { header: "Payer", cell: (t) => `${t.payerName ?? ""} ${t.msisdn ?? ""}` },
              { header: "Account no.", cell: (t) => t.billRefNumber },
              { header: "Amount", align: "right", cell: (t) => money(t.amount) },
              { header: "Status", cell: (t) => <StatusBadge status={t.status} /> },
              {
                header: "Customer",
                cell: (t) =>
                  t.status === "Suspense" ? (
                    <div className="flex gap-2">
                      <Select aria-label={`Customer for ${t.transId}`} value={assign[t.id] ?? ""} onChange={(e) => setAssign({ ...assign, [t.id]: e.target.value })} className="w-56">
                        <option value="">Choose a customer</option>
                        {(customers.data ?? []).map((c) => (
                          <option key={c.id} value={c.id}>
                            {c.code} {c.name}
                          </option>
                        ))}
                      </Select>
                      <Button disabled={!assign[t.id]} busy={doAssign.isPending} onClick={() => doAssign.mutate(t)}>
                        Assign
                      </Button>
                    </div>
                  ) : (
                    (t.customerId && customerMap.get(t.customerId)?.name) ?? t.lastError
                  ),
              },
            ]}
          />
        )}
      </QueryState>
    </>
  );
}
