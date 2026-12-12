import { useState } from "react";
import { api, download } from "../api/client";
import { useAction, useCompanyPath, useCompanyQuery, useFiscalYears } from "../api/hooks";
import type { EtimsQueueStatus, EtimsSettings, EtimsSubmission, FiscalYear, Guid, ImportBatch, ImportKind, Period, PeriodCloseChecklist, Subledger, SubledgerCloseStatus } from "../api/types";
import { Permission, useSession } from "../auth/session";
import { Table } from "../components/Table";
import { Badge, Button, Card, ErrorMessage, Field, Input, PageHeader, QueryState, Select, StatusBadge } from "../components/ui";
import { date, dateTime, humanize, today } from "../lib/format";

export function Periods() {
  const path = useCompanyPath();
  const years = useFiscalYears();
  const { can } = useSession();
  const [reason, setReason] = useState("");
  const [checking, setChecking] = useState<Guid | null>(null);
  const change = useAction(({ period, action }: { period: Period; action: "close" | "reopen" }) =>
    api.post<Period>(path(`/periods/${period.id}/${action}`), { reason: reason || null }),
  );
  const closeYear = useAction((year: FiscalYear) => api.post(path(`/fiscal-years/${year.id}/close`)));
  const [newYear, setNewYear] = useState({ name: "", startDate: "", endDate: "" });
  const addYear = useAction(() => api.post<FiscalYear>(path("/fiscal-years"), newYear));

  return (
    <>
      <PageHeader
        title="Fiscal years and periods"
        description="Month end runs in order: close each sub-ledger once it reconciles and nothing is waiting in it, then close the period. Reopening needs its own permission and a reason, and is recorded."
        actions={<Input aria-label="Reason for reopening" placeholder="Reason (needed to reopen)" value={reason} onChange={(e) => setReason(e.target.value)} className="w-72" />}
      />
      <ErrorMessage error={change.error ?? closeYear.error ?? addYear.error} />
      <QueryState query={years}>
        {(rows) => (
          <div className="space-y-6">
            {rows.map((year) => (
              <Card
                key={year.id}
                title={`${year.name}: ${date(year.startDate)} to ${date(year.endDate)}`}
                actions={
                  year.isClosed ? (
                    <Badge>Year closed</Badge>
                  ) : (
                    <Button variant="secondary" busy={closeYear.isPending} onClick={() => closeYear.mutate(year)} title="Moves profit and loss to retained earnings and closes every period.">
                      Close year
                    </Button>
                  )
                }
              >
                <Table
                  dense
                  rows={year.periods}
                  rowKey={(p) => p.id}
                  columns={[
                    { header: "Period", cell: (p) => p.name },
                    { header: "From", cell: (p) => date(p.startDate) },
                    { header: "To", cell: (p) => date(p.endDate) },
                    { header: "Status", cell: (p) => <StatusBadge status={p.status} /> },
                    { header: "Sub-ledgers closed", cell: (p) => <SubledgerBadges closed={p.closedSubledgers} /> },
                    {
                      header: "",
                      align: "right",
                      cell: (p) =>
                        p.status === "Open"
                          ? (
                              <span className="inline-flex gap-1">
                                <Button variant="ghost" onClick={() => setChecking(checking === p.id ? null : p.id)} aria-expanded={checking === p.id}>
                                  {checking === p.id ? "Hide checklist" : "Checklist"}
                                </Button>
                                {can(Permission.PeriodsClose) && (
                                  <Button variant="ghost" onClick={() => change.mutate({ period: p, action: "close" })}>
                                    Close
                                  </Button>
                                )}
                              </span>
                            )
                          : !year.isClosed && (
                              <Button variant="ghost" disabled={!reason} onClick={() => change.mutate({ period: p, action: "reopen" })} title={reason ? undefined : "Enter a reason first"}>
                                Reopen
                              </Button>
                            ),
                    },
                  ]}
                />
                {year.periods.some((p) => p.id === checking && p.status === "Open") && <CloseChecklist periodId={checking!} reason={reason} />}
              </Card>
            ))}
            <Card title="Add a fiscal year">
              <form
                className="flex flex-wrap items-end gap-3"
                onSubmit={(e) => {
                  e.preventDefault();
                  addYear.mutate();
                }}
              >
                <Field label="Name">{(id) => <Input id={id} value={newYear.name} onChange={(e) => setNewYear({ ...newYear, name: e.target.value })} placeholder="FY2027" required />}</Field>
                <Field label="Starts">{(id) => <Input id={id} type="date" value={newYear.startDate} onChange={(e) => setNewYear({ ...newYear, startDate: e.target.value })} required />}</Field>
                <Field label="Ends">{(id) => <Input id={id} type="date" value={newYear.endDate} onChange={(e) => setNewYear({ ...newYear, endDate: e.target.value })} required />}</Field>
                <Button type="submit" busy={addYear.isPending}>
                  Add
                </Button>
              </form>
            </Card>
          </div>
        )}
      </QueryState>
    </>
  );
}

const subledgerShort: Record<Subledger, string> = { Receivables: "AR", Payables: "AP", Cash: "Cash", FixedAssets: "FA" };
const subledgerOrder: Subledger[] = ["Receivables", "Payables", "Cash", "FixedAssets"];

function SubledgerBadges({ closed }: { closed: Subledger[] }) {
  return (
    <span className="inline-flex gap-1" aria-label={closed.length ? `Closed: ${closed.join(", ")}` : "None closed"}>
      {subledgerOrder.map((l) => (
        <span key={l} className={closed.includes(l) ? "rounded bg-slate-200 px-1.5 text-xs font-medium text-slate-700" : "rounded px-1.5 text-xs text-slate-300"} aria-hidden>
          {subledgerShort[l]}
        </span>
      ))}
    </span>
  );
}

/** The month-end checklist for one period: each sub-ledger's checks, with its own close and reopen. */
function CloseChecklist({ periodId, reason }: { periodId: Guid; reason: string }) {
  const path = useCompanyPath();
  const { can } = useSession();
  const checks = useCompanyQuery<PeriodCloseChecklist>("close-checks", `/periods/${periodId}/close-checks`);
  const act = useAction(({ ledger, action }: { ledger: Subledger; action: "close" | "reopen" }) =>
    api.post<Period>(path(`/periods/${periodId}/subledgers/${ledger}/${action}`), { reason: reason || null }),
  );

  const action = (s: SubledgerCloseStatus) =>
    s.closed
      ? can(Permission.PeriodsReopen) && (
          <Button variant="ghost" disabled={!reason} title={reason ? undefined : "Enter a reason first"} onClick={() => act.mutate({ ledger: s.ledger, action: "reopen" })}>
            Reopen
          </Button>
        )
      : can(Permission.PeriodsClose) && (
          <Button variant="ghost" disabled={!s.ready} title={s.ready ? undefined : "Clear the problems listed first"} onClick={() => act.mutate({ ledger: s.ledger, action: "close" })}>
            Close
          </Button>
        );

  return (
    <div className="mt-4 border-t border-slate-200 pt-4">
      <QueryState query={checks}>
        {(c) => (
          <>
            <h3 className="mb-2 text-sm font-semibold text-slate-800">Month-end checklist for {c.period}</h3>
            <ul className="divide-y divide-slate-100 text-sm">
              {c.subledgers.map((s) => (
                <li key={s.ledger} className="flex items-start justify-between gap-4 py-2">
                  <div>
                    <p className="font-medium text-slate-800">
                      {s.label}{" "}
                      {s.closed ? <Badge>Closed</Badge> : s.ready ? <Badge tone="green">Ready to close</Badge> : <Badge tone="amber">Not ready</Badge>}
                    </p>
                    {!s.closed && s.problems.length > 0 && (
                      <ul className="mt-1 list-disc pl-5 text-slate-600">
                        {s.problems.map((p) => (
                          <li key={p} className="first-letter:uppercase">
                            {p}
                          </li>
                        ))}
                      </ul>
                    )}
                  </div>
                  {action(s)}
                </li>
              ))}
              <li className="flex items-start justify-between gap-4 py-2">
                <div>
                  <p className="font-medium text-slate-800">
                    General ledger {c.readyToClose ? <Badge tone="green">Ready to close</Badge> : <Badge tone="amber">Not ready</Badge>}
                  </p>
                  {c.pendingJournals > 0 && <p className="mt-1 text-slate-600">{c.pendingJournals} journal(s) dated in the period await approval.</p>}
                  <p className="mt-1 text-slate-500">Closing the period closes any sub-ledger still open, after the same checks.</p>
                </div>
              </li>
            </ul>
          </>
        )}
      </QueryState>
      <ErrorMessage error={act.error} />
    </div>
  );
}

export function Etims() {
  const path = useCompanyPath();
  const { can } = useSession();
  const settings = useCompanyQuery<EtimsSettings>("etims-settings", "/etims/settings");
  const status = useCompanyQuery<EtimsQueueStatus>("etims-status", "/etims/status");
  const [filter, setFilter] = useState("attention");
  const submissions = useCompanyQuery<EtimsSubmission[]>("etims-submissions", "/etims/submissions", filter === "attention" ? { needsAttention: true } : { status: filter || undefined });
  const [form, setForm] = useState<{ enabled: boolean; branchId: string; deviceSerial: string } | null>(null);
  const current = form ?? (settings.data ? { enabled: settings.data.enabled, branchId: settings.data.branchId, deviceSerial: settings.data.deviceSerial ?? "" } : null);
  const save = useAction(() => api.put<EtimsSettings>(path("/etims/settings"), { ...current, deviceSerial: current?.deviceSerial || null }), () => setForm(null));
  const retry = useAction((s: EtimsSubmission) => api.post<EtimsSubmission>(path(`/etims/submissions/${s.id}/retry`)));

  return (
    <>
      <PageHeader
        title="KRA eTIMS"
        description="Posted sales invoices and credit notes queue for signing by KRA. If eTIMS is unavailable they are retried with increasing delays and never sent twice. An invoice is final once signed."
      />
      <div className="mb-6 grid grid-cols-1 gap-4 sm:grid-cols-4">
        {[
          ["Waiting to be signed", status.data?.pending],
          ["Need attention", status.data?.needsAttention],
          ["Rejected by KRA", status.data?.rejected],
          ["Oldest waiting since", status.data?.oldestPendingSince ? dateTime(status.data.oldestPendingSince) : "—"],
        ].map(([label, value]) => (
          <div key={label as string} className="rounded-lg bg-white p-4 shadow-sm ring-1 ring-slate-200">
            <p className="text-xs text-slate-500">{label}</p>
            <p className="mt-1 text-xl font-semibold tabular-nums">{value ?? "…"}</p>
          </div>
        ))}
      </div>
      <ErrorMessage error={save.error ?? retry.error} />
      <div className="grid grid-cols-1 gap-6 xl:grid-cols-3">
        <Card title="Device settings">
          {current ? (
            <form
              className="space-y-3"
              onSubmit={(e) => {
                e.preventDefault();
                save.mutate();
              }}
            >
              <label className="flex items-center gap-2 text-sm">
                <input type="checkbox" checked={current.enabled} onChange={(e) => setForm({ ...current, enabled: e.target.checked })} disabled={!can(Permission.TaxManage)} />
                Send sales documents to eTIMS
              </label>
              <Field label="Branch ID" hint="As registered with KRA; 00 for the head office.">
                {(id) => <Input id={id} value={current.branchId} onChange={(e) => setForm({ ...current, branchId: e.target.value })} disabled={!can(Permission.TaxManage)} />}
              </Field>
              <Field label="Device serial number">
                {(id) => <Input id={id} value={current.deviceSerial} onChange={(e) => setForm({ ...current, deviceSerial: e.target.value })} disabled={!can(Permission.TaxManage)} />}
              </Field>
              <p className="text-xs text-slate-500">Next eTIMS invoice number: {settings.data?.nextInvoiceNumber}</p>
              {can(Permission.TaxManage) && (
                <Button type="submit" busy={save.isPending}>
                  Save
                </Button>
              )}
            </form>
          ) : (
            <QueryState query={settings}>{() => null}</QueryState>
          )}
        </Card>
        <div className="xl:col-span-2">
          <div className="mb-3 flex justify-end">
            <Select aria-label="Show" value={filter} onChange={(e) => setFilter(e.target.value)} className="w-52">
              <option value="attention">Needing attention</option>
              <option value="Pending">Waiting</option>
              <option value="Signed">Signed</option>
              <option value="Rejected">Rejected</option>
              <option value="">All</option>
            </Select>
          </div>
          <QueryState query={submissions}>
            {(rows) => (
              <Table
                dense
                rows={rows}
                rowKey={(s) => s.id}
                empty="Nothing here."
                columns={[
                  { header: "eTIMS no.", cell: (s) => s.invoiceNumber },
                  { header: "Queued", cell: (s) => dateTime(s.createdAt) },
                  { header: "Status", cell: (s) => <StatusBadge status={s.status} /> },
                  { header: "Attempts", align: "right", cell: (s) => s.attempts },
                  { header: "Next attempt / receipt", cell: (s) => (s.status === "Pending" ? dateTime(s.nextAttemptAt) : s.receiptNumber) },
                  { header: "Last error", cell: (s) => <span className="text-red-700">{s.lastError}</span>, className: "max-w-xs" },
                  {
                    header: "",
                    cell: (s) =>
                      s.status === "Pending" &&
                      can(Permission.TaxManage) && (
                        <Button variant="ghost" busy={retry.isPending} onClick={() => retry.mutate(s)}>
                          Send now
                        </Button>
                      ),
                  },
                ]}
              />
            )}
          </QueryState>
        </div>
      </div>
    </>
  );
}

const importSteps: { kind: ImportKind; title: string; help: string }[] = [
  { kind: "Accounts", title: "1. Chart of accounts", help: "Accounts to add to the chart. List parent headings before their children." },
  { kind: "Customers", title: "2. Customers", help: "Customer master: terms, PIN, credit limit, withholding VAT status." },
  { kind: "Suppliers", title: "3. Suppliers", help: "Supplier master: terms, PIN, withholding income tax." },
  { kind: "OpenReceivables", title: "4. Open receivables", help: "Each unpaid invoice (positive) or unapplied credit (negative), with its original number and date." },
  { kind: "OpenPayables", title: "5. Open payables", help: "Each unpaid bill with the supplier's invoice number as reference." },
  { kind: "OpeningBalances", title: "6. Opening trial balance", help: "Every balance on the opening date. Control accounts must equal their open items." },
  {
    kind: "MonthlyHistory",
    title: "7. Monthly history (optional)",
    help: "Up to two prior years of monthly account movements (period as yyyy-mm), for comparatives and budgets. Set up the prior fiscal years first; one journal posts per month.",
  },
];

export function Imports() {
  const path = useCompanyPath();
  const batches = useCompanyQuery<ImportBatch[]>("imports", "/imports");
  const [openingDate, setOpeningDate] = useState(today());
  const [latest, setLatest] = useState<ImportBatch | null>(null);
  const upload = useAction(
    ({ kind, file }: { kind: ImportKind; file: File }) =>
      api.upload<ImportBatch>(path("/imports"), file, { kind, openingDate: ["OpenReceivables", "OpenPayables", "OpeningBalances"].includes(kind) ? openingDate : undefined }),
    setLatest,
  );
  const commit = useAction((b: ImportBatch) => api.post<ImportBatch>(path(`/imports/${b.id}/commit`)), setLatest);
  const discard = useAction((b: ImportBatch) => api.post<ImportBatch>(path(`/imports/${b.id}/discard`)), setLatest);

  return (
    <>
      <PageHeader
        title="Data migration"
        description="Bring balances over from the previous system, one CSV or Excel (.xlsx) file at a time, in the order below. Each file is checked in full by a dry run; nothing is written until you commit a file with no errors."
        actions={
          <Field label="Opening date" hint="The date balances are taken from">
            {(id) => <Input id={id} type="date" value={openingDate} onChange={(e) => setOpeningDate(e.target.value)} />}
          </Field>
        }
      />
      <ErrorMessage error={upload.error ?? commit.error ?? discard.error} />
      <div className="mb-6 grid grid-cols-1 gap-4 md:grid-cols-2 xl:grid-cols-3">
        {importSteps.map((step) => (
          <Card key={step.kind} title={step.title}>
            <p className="mb-3 text-sm text-slate-600">{step.help}</p>
            <div className="flex items-center gap-3">
              <label className="inline-flex cursor-pointer items-center rounded-md bg-brand-700 px-3 py-1.5 text-sm font-medium text-white shadow-sm hover:bg-brand-800">
                Upload file
                <input
                  type="file"
                  accept=".csv,text/csv,.xlsx,application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"
                  className="sr-only"
                  onChange={(e) => {
                    const file = e.target.files?.[0];
                    if (file) upload.mutate({ kind: step.kind, file });
                    e.target.value = "";
                  }}
                />
              </label>
              <span className="text-sm text-slate-500">
                Template:{" "}
                <a className="text-brand-700 hover:underline" href="#" onClick={(e) => { e.preventDefault(); void downloadTemplate(path, step.kind, "xlsx"); }}>
                  Excel
                </a>{" "}
                ·{" "}
                <a className="text-brand-700 hover:underline" href="#" onClick={(e) => { e.preventDefault(); void downloadTemplate(path, step.kind, "csv"); }}>
                  CSV
                </a>
              </span>
            </div>
          </Card>
        ))}
      </div>
      {latest && <BatchCard batch={latest} onCommit={() => commit.mutate(latest)} onDiscard={() => discard.mutate(latest)} busy={commit.isPending || discard.isPending} />}
      <h2 className="mt-6 mb-2 text-sm font-semibold">History</h2>
      <QueryState query={batches}>
        {(rows) => (
          <Table
            dense
            rows={rows}
            rowKey={(b) => b.id}
            onRowClick={setLatest}
            empty="No files uploaded yet."
            columns={[
              { header: "Uploaded", cell: (b) => dateTime(b.createdAt) },
              { header: "Kind", cell: (b) => humanize(b.kind) },
              { header: "File", cell: (b) => b.fileName },
              { header: "Rows", align: "right", cell: (b) => b.rowCount },
              { header: "Opening date", cell: (b) => date(b.openingDate) },
              { header: "Status", cell: (b) => <StatusBadge status={b.status} /> },
              { header: "By", cell: (b) => b.committedBy ?? b.createdBy },
            ]}
          />
        )}
      </QueryState>
    </>
  );
}

function downloadTemplate(path: (p: string) => string, kind: ImportKind, format: "csv" | "xlsx") {
  return download(path(`/imports/templates/${kind}`), { format }, `${kind.toLowerCase()}-template.${format}`);
}

function BatchCard({ batch, onCommit, onDiscard, busy }: { batch: ImportBatch; onCommit: () => void; onDiscard: () => void; busy: boolean }) {
  return (
    <Card
      title={`${humanize(batch.kind)}: ${batch.fileName}`}
      actions={
        <div className="flex items-center gap-2">
          <StatusBadge status={batch.status} />
          {(batch.status === "Validated" || batch.status === "Invalid") && (
            <Button variant="secondary" busy={busy} onClick={onDiscard}>
              Discard
            </Button>
          )}
          {batch.status === "Validated" && (
            <Button busy={busy} onClick={onCommit}>
              Commit
            </Button>
          )}
        </div>
      }
    >
      <p className="mb-2 text-sm text-slate-600">
        {batch.rowCount} row{batch.rowCount === 1 ? "" : "s"}{batch.openingDate ? `, opening date ${date(batch.openingDate)}` : ""}.
      </p>
      {batch.summary.length > 0 && (
        <ul className="mb-3 list-disc pl-5 text-sm text-slate-800">
          {batch.summary.map((s) => (
            <li key={s}>{s}</li>
          ))}
        </ul>
      )}
      {batch.errors.length > 0 && (
        <ul className="space-y-1 rounded-md bg-red-50 p-3 text-sm text-red-800">
          {batch.errors.map((e) => (
            <li key={e}>{e}</li>
          ))}
        </ul>
      )}
    </Card>
  );
}
