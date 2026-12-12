import { useState } from "react";
import { Link, useNavigate, useParams, useSearchParams } from "react-router";
import { api } from "../api/client";
import { accountLabel, byId, useAccounts, useAction, useCompanyId, useCompanyPath, useCompanyQuery, useParties, useTaxCodes } from "../api/hooks";
import type { IsoDate, Paged, TradeDocument } from "../api/types";
import { Permission, useSession } from "../auth/session";
import { LineDimensionPickers, useDimensionsEnabled } from "../components/Dimensions";
import { LinesEditor } from "../components/LinesEditor";
import { AccountSelect, PartySelect, TaxSelect } from "../components/pickers";
import { describeSchedule, type RecurringStatus, type Schedule, ScheduleFields } from "../components/Recurrence";
import { Table } from "../components/Table";
import { AmountInput, Badge, Button, Card, ErrorMessage, Field, Input, PageHeader, QueryState, Select, StatusBadge } from "../components/ui";
import { date, dateTime, money, parseAmount, sum, today } from "../lib/format";
import { blankLine, type DraftLine, lineAmounts, rateOn } from "./Documents";
import { Info, Pager } from "./Journals";
import { recurringTones } from "./PeriodEnd";

interface RecurringInvoiceLine {
  accountId: string;
  description: string;
  quantity: number;
  unitPrice: number;
  discountPercent: number;
  taxCodeId: string | null;
  withholdingTaxCodeId: string | null;
  branchId: string | null;
  costCentreId: string | null;
  departmentId: string | null;
  projectId: string | null;
}

interface RecurringInvoice extends Schedule {
  id: string;
  customerId: string;
  name: string;
  reference: string | null;
  description: string | null;
  emailToCustomer: boolean;
  status: RecurringStatus;
  postedCount: number;
  nextRunDate: IsoDate | null;
  lines: RecurringInvoiceLine[];
  createdBy: string;
  createdAt: string;
  lastRunAt: string | null;
  lastError: string | null;
}

export function RecurringInvoices() {
  const companyId = useCompanyId();
  const path = useCompanyPath();
  const navigate = useNavigate();
  const { can } = useSession();
  const customers = byId(useParties("Receivables").data);
  const list = useCompanyQuery<RecurringInvoice[]>("recurring-invoices", "/recurring-invoices");
  const run = useAction(() => api.post<{ posted: number }>(path("/recurring-invoices/run-due"), { asOf: null }));
  const manage = can(Permission.ReceivablesManage);

  return (
    <>
      <PageHeader
        title="Recurring invoices"
        description="Subscriptions, retainers and rent. Each due invoice is raised and posted automatically, signed through eTIMS, and emailed if you choose."
        actions={
          manage && (
            <>
              <Button variant="secondary" busy={run.isPending} onClick={() => run.mutate()}>
                Raise what is due now
              </Button>
              <Button onClick={() => navigate(`/c/${companyId}/recurring-invoices/new`)}>New recurring invoice</Button>
            </>
          )
        }
      />
      <ErrorMessage error={run.error} />
      {run.data && <p className="mb-3 text-sm text-emerald-700">{run.data.posted} invoice(s) raised.</p>}
      <QueryState query={list}>
        {(items) => (
          <Table
            rows={items}
            rowKey={(r) => r.id}
            onRowClick={(r) => navigate(`/c/${companyId}/recurring-invoices/${r.id}`)}
            empty="No recurring invoices yet."
            columns={[
              { header: "Name", cell: (r) => r.name },
              { header: "Customer", cell: (r) => customers.get(r.customerId)?.name },
              { header: "Schedule", cell: (r) => describeSchedule(r) },
              { header: "Next", cell: (r) => date(r.nextRunDate) },
              { header: "Raised", align: "right", cell: (r) => r.postedCount },
              {
                header: "Status",
                cell: (r) => (
                  <span className="flex gap-1">
                    <Badge tone={recurringTones[r.status]}>{r.status}</Badge>
                    {r.emailToCustomer && <Badge tone="blue">Emailed</Badge>}
                    {r.lastError && <Badge tone="red">Failed</Badge>}
                  </span>
                ),
              },
            ]}
          />
        )}
      </QueryState>
    </>
  );
}

export function RecurringInvoiceForm() {
  const { id } = useParams();
  const existing = useCompanyQuery<RecurringInvoice>("recurring-invoice", `/recurring-invoices/${id}`, undefined, !!id);
  if (id && !existing.data) return <QueryState query={existing}>{() => null}</QueryState>;
  return <RecurringInvoiceEditor key={id ?? "new"} existing={existing.data} />;
}

function RecurringInvoiceEditor({ existing }: { existing?: RecurringInvoice }) {
  const path = useCompanyPath();
  const companyId = useCompanyId();
  const navigate = useNavigate();
  const taxes = byId(useTaxCodes().data);
  const dimensions = useDimensionsEnabled();
  const [header, setHeader] = useState({
    customerId: existing?.customerId ?? "",
    name: existing?.name ?? "",
    reference: existing?.reference ?? "",
    description: existing?.description ?? "",
    emailToCustomer: existing?.emailToCustomer ?? true,
  });
  const [schedule, setSchedule] = useState<Schedule>(existing ?? { frequency: "Monthly", interval: 1, startDate: today(), endDate: null, occurrences: null });
  const [lines, setLines] = useState<DraftLine[]>(
    existing?.lines.map((l) => ({
      accountId: l.accountId,
      description: l.description,
      quantity: String(l.quantity),
      unitPrice: String(l.unitPrice),
      discountPercent: l.discountPercent ? String(l.discountPercent) : "",
      taxCodeId: l.taxCodeId ?? "",
      costCentreId: l.costCentreId,
      departmentId: l.departmentId,
      projectId: l.projectId,
    })) ?? [blankLine()],
  );
  const amounts = lines.map((l) => lineAmounts(l, rateOn(taxes.get(l.taxCodeId), schedule.startDate)));
  const net = sum(amounts.map((a) => a.net));
  const tax = sum(amounts.map((a) => a.tax));

  const save = useAction(
    () => {
      const body = {
        ...header,
        reference: header.reference || null,
        description: header.description || null,
        ...{ frequency: schedule.frequency, interval: schedule.interval, startDate: schedule.startDate, endDate: schedule.endDate, occurrences: schedule.occurrences },
        lines: lines.map((l) => ({
          accountId: l.accountId,
          description: l.description,
          quantity: parseAmount(l.quantity),
          unitPrice: parseAmount(l.unitPrice),
          discountPercent: parseAmount(l.discountPercent) || 0,
          taxCodeId: l.taxCodeId || null,
          costCentreId: l.costCentreId || null,
          departmentId: l.departmentId || null,
          projectId: l.projectId || null,
        })),
      };
      return existing ? api.put<RecurringInvoice>(path(`/recurring-invoices/${existing.id}`), body) : api.post<RecurringInvoice>(path("/recurring-invoices"), body);
    },
    (r) => navigate(`/c/${companyId}/recurring-invoices/${r.id}`),
  );

  return (
    <>
      <PageHeader title={existing ? `Edit ${existing.name}` : "New recurring invoice"} description="Active as soon as it is saved. The first invoice is raised on the first date." />
      <form
        className="space-y-4"
        onSubmit={(e) => {
          e.preventDefault();
          save.mutate();
        }}
      >
        <Card>
          <div className="grid grid-cols-1 gap-4 sm:grid-cols-4">
            <Field label="Customer" className="sm:col-span-2">
              {(id) => <PartySelect id={id} ledger="Receivables" value={header.customerId} onChange={(v) => setHeader({ ...header, customerId: v })} required disabled={!!existing} />}
            </Field>
            <Field label="Name">{(id) => <Input id={id} value={header.name} onChange={(e) => setHeader({ ...header, name: e.target.value })} required />}</Field>
            <Field label="Customer reference">{(id) => <Input id={id} value={header.reference} onChange={(e) => setHeader({ ...header, reference: e.target.value })} />}</Field>
            <Field label="Invoice description" className="sm:col-span-3">
              {(id) => <Input id={id} value={header.description} onChange={(e) => setHeader({ ...header, description: e.target.value })} />}
            </Field>
            <label className="flex items-center gap-2 self-end pb-2 text-sm">
              <input type="checkbox" checked={header.emailToCustomer} onChange={(e) => setHeader({ ...header, emailToCustomer: e.target.checked })} />
              Email each invoice to the customer
            </label>
          </div>
          <div className="mt-4">
            <ScheduleFields value={schedule} onChange={setSchedule} />
          </div>
        </Card>
        <LinesEditor
          lines={lines}
          onChange={setLines}
          blank={blankLine}
          headers={[
            { label: "Income account", className: "w-64" },
            { label: "Description" },
            { label: "Qty", className: "w-20 text-right" },
            { label: "Unit price", className: "w-32 text-right" },
            { label: "Disc %", className: "w-20 text-right" },
            { label: "VAT", className: "w-28" },
            { label: "Net", className: "w-32 text-right" },
          ]}
          renderLine={(line, update, i) => [
            <div key="a">
              <AccountSelect aria-label={`Account, line ${i + 1}`} value={line.accountId} onChange={(v) => update({ accountId: v })} filter={(a) => !a.isControlAccount} required />
              {dimensions && <LineDimensionPickers value={line} onChange={update} line={i} />}
            </div>,
            <Input key="d" aria-label={`Description, line ${i + 1}`} value={line.description} onChange={(e) => update({ description: e.target.value })} required />,
            <AmountInput key="q" aria-label={`Quantity, line ${i + 1}`} value={line.quantity} onChange={(e) => update({ quantity: e.target.value })} required />,
            <AmountInput key="p" aria-label={`Unit price, line ${i + 1}`} value={line.unitPrice} onChange={(e) => update({ unitPrice: e.target.value })} required />,
            <AmountInput key="disc" aria-label={`Discount, line ${i + 1}`} value={line.discountPercent} onChange={(e) => update({ discountPercent: e.target.value })} />,
            <TaxSelect key="t" aria-label={`VAT, line ${i + 1}`} value={line.taxCodeId} onChange={(v) => update({ taxCodeId: v })} />,
            <div key="n" className="py-1.5 text-right tabular-nums">
              {money(amounts[i]?.net ?? 0)}
            </div>,
          ]}
          footer={
            <tfoot className="border-t-2 border-slate-300 bg-slate-50 tabular-nums">
              <tr>
                <td colSpan={6} className="px-2 py-1 text-right font-medium">
                  Each invoice (net {money(net)} + VAT {money(tax)})
                </td>
                <td className="px-2 py-1 text-right font-semibold">{money(sum([net, tax]))}</td>
                <td />
              </tr>
            </tfoot>
          }
        />
        <ErrorMessage error={save.error} />
        <div className="flex justify-end gap-2">
          <Button variant="secondary" onClick={() => navigate(-1)}>
            Cancel
          </Button>
          <Button type="submit" busy={save.isPending}>
            Save
          </Button>
        </div>
      </form>
    </>
  );
}

export function RecurringInvoiceDetail() {
  const { id } = useParams();
  const path = useCompanyPath();
  const companyId = useCompanyId();
  const navigate = useNavigate();
  const { can } = useSession();
  const accounts = byId(useAccounts().data);
  const taxes = byId(useTaxCodes().data);
  const customers = byId(useParties("Receivables").data);
  const item = useCompanyQuery<RecurringInvoice>("recurring-invoice", `/recurring-invoices/${id}`);
  const invoices = useCompanyQuery<TradeDocument[]>("recurring-invoice-documents", `/recurring-invoices/${id}/invoices`);
  const act = useAction((action: string) => api.post<RecurringInvoice>(path(`/recurring-invoices/${id}/${action}`)));
  const remove = useAction(() => api.delete(path(`/recurring-invoices/${id}`)), () => navigate(`/c/${companyId}/recurring-invoices`));
  const manage = can(Permission.ReceivablesManage);

  return (
    <QueryState query={item}>
      {(r) => (
        <>
          <PageHeader
            title={r.name}
            description={customers.get(r.customerId)?.name}
            actions={
              manage && (
                <>
                  {r.postedCount === 0 && (
                    <Button variant="danger" busy={remove.isPending} onClick={() => remove.mutate()}>
                      Delete
                    </Button>
                  )}
                  {r.status !== "Completed" && (
                    <Button variant="secondary" onClick={() => navigate(`/c/${companyId}/recurring-invoices/${r.id}/edit`)}>
                      Edit
                    </Button>
                  )}
                  {r.status === "Active" && (
                    <Button variant="secondary" busy={act.isPending} onClick={() => act.mutate("pause")}>
                      Pause
                    </Button>
                  )}
                  {r.status === "Paused" && (
                    <Button busy={act.isPending} onClick={() => act.mutate("resume")}>
                      Resume
                    </Button>
                  )}
                  {r.status !== "Completed" && (
                    <Button variant="danger" busy={act.isPending} onClick={() => act.mutate("end")}>
                      End
                    </Button>
                  )}
                </>
              )
            }
          />
          <ErrorMessage error={act.error ?? remove.error} />
          {r.lastError && <ErrorMessage error={new Error(`Last run failed: ${r.lastError}`)} />}
          <dl className="my-4 grid grid-cols-2 gap-4 text-sm sm:grid-cols-4">
            <Info label="Status" value={<Badge tone={recurringTones[r.status]}>{r.status}</Badge>} />
            <Info label="Schedule" value={describeSchedule(r)} />
            <Info label="Next invoice" value={date(r.nextRunDate)} />
            <Info label="Raised so far" value={String(r.postedCount)} />
            <Info label="Emailed to customer" value={r.emailToCustomer ? "Yes" : "No"} />
            <Info label="Reference" value={r.reference} />
            <Info label="Set up by" value={`${r.createdBy}, ${dateTime(r.createdAt)}`} />
            <Info label="Last run" value={dateTime(r.lastRunAt)} />
          </dl>
          <Table
            dense
            rows={r.lines}
            rowKey={(l) => `${l.accountId}-${l.description}`}
            columns={[
              { header: "Account", cell: (l) => accountLabel(accounts.get(l.accountId)) },
              { header: "Description", cell: (l) => l.description },
              { header: "Qty", align: "right", cell: (l) => l.quantity },
              { header: "Unit price", align: "right", cell: (l) => money(l.unitPrice) },
              { header: "Disc %", align: "right", cell: (l) => (l.discountPercent ? l.discountPercent : "") },
              { header: "VAT", cell: (l) => (l.taxCodeId ? taxes.get(l.taxCodeId)?.code : "") },
            ]}
          />
          <h2 className="mt-6 mb-2 text-sm font-semibold">Invoices raised</h2>
          <QueryState query={invoices}>
            {(docs) => (
              <Table
                dense
                rows={docs}
                rowKey={(d) => d.id}
                empty="None yet."
                columns={[
                  { header: "Date", cell: (d) => date(d.date) },
                  {
                    header: "Number",
                    cell: (d) => (
                      <Link className="text-brand-700 hover:underline" to={`/c/${companyId}/sales-invoices/${d.id}`}>
                        {d.number}
                      </Link>
                    ),
                  },
                  { header: "Total", align: "right", cell: (d) => money(d.total) },
                  { header: "Outstanding", align: "right", cell: (d) => money(d.outstanding) },
                  { header: "Status", cell: (d) => <StatusBadge status={d.status} /> },
                ]}
              />
            )}
          </QueryState>
        </>
      )}
    </QueryState>
  );
}

interface ReminderSettings {
  enabled: boolean;
  stages: number[];
  minimumAmount: number;
  paymentInstructions: string | null;
  excludedCustomerIds: string[];
}

interface ReminderLog {
  id: string;
  documentId: string;
  customerId: string;
  stage: number;
  emailId: string;
  sentOn: IsoDate;
}

export function Reminders() {
  const companyId = useCompanyId();
  const settings = useCompanyQuery<ReminderSettings>("reminder-settings", "/reminders/settings");
  const log = useCompanyQuery<ReminderLog[]>("reminders", "/reminders");
  const customers = byId(useParties("Receivables").data);

  return (
    <>
      <PageHeader
        title="Payment reminders"
        description="Polite reminders emailed to customers on overdue invoices, at the days overdue you choose. Each stage is sent once per invoice."
      />
      <QueryState query={settings}>{(s) => <ReminderSettingsForm key={JSON.stringify(s)} settings={s} />}</QueryState>
      <h2 className="mt-6 mb-2 text-sm font-semibold">Reminders sent</h2>
      <QueryState query={log}>
        {(rows) => (
          <Table
            dense
            rows={rows}
            rowKey={(r) => r.id}
            empty="No reminders sent yet."
            columns={[
              { header: "Sent", cell: (r) => date(r.sentOn) },
              { header: "Customer", cell: (r) => customers.get(r.customerId)?.name },
              {
                header: "Invoice",
                cell: (r) => (
                  <Link className="text-brand-700 hover:underline" to={`/c/${companyId}/sales-invoices/${r.documentId}`}>
                    Open
                  </Link>
                ),
              },
              { header: "Stage", cell: (r) => `Reminder ${r.stage}` },
            ]}
          />
        )}
      </QueryState>
    </>
  );
}

function ReminderSettingsForm({ settings }: { settings: ReminderSettings }) {
  const path = useCompanyPath();
  const { can } = useSession();
  const parties = useParties("Receivables");
  const [form, setForm] = useState({
    enabled: settings.enabled,
    stages: settings.stages.join(", "),
    minimumAmount: String(settings.minimumAmount),
    paymentInstructions: settings.paymentInstructions ?? "",
    excluded: settings.excludedCustomerIds,
  });
  const save = useAction(() =>
    api.put<ReminderSettings>(path("/reminders/settings"), {
      enabled: form.enabled,
      stages: form.stages
        .split(/[,\s]+/)
        .filter(Boolean)
        .map(Number),
      minimumAmount: parseAmount(form.minimumAmount) || 0,
      paymentInstructions: form.paymentInstructions || null,
      excludedCustomerIds: form.excluded,
    }),
  );
  const manage = can(Permission.ReceivablesManage);

  return (
    <Card title="Settings">
      <form
        className="grid gap-4 sm:grid-cols-4"
        onSubmit={(e) => {
          e.preventDefault();
          save.mutate();
        }}
      >
        <label className="flex items-center gap-2 text-sm sm:col-span-4">
          <input type="checkbox" checked={form.enabled} onChange={(e) => setForm({ ...form, enabled: e.target.checked })} disabled={!manage} />
          Send reminders automatically
        </label>
        <Field label="Days overdue" hint="For example 7, 21, 45">
          {(id) => <Input id={id} value={form.stages} onChange={(e) => setForm({ ...form, stages: e.target.value })} disabled={!manage} />}
        </Field>
        <Field label="Minimum outstanding" hint="Smaller balances are not chased">
          {(id) => <AmountInput id={id} value={form.minimumAmount} onChange={(e) => setForm({ ...form, minimumAmount: e.target.value })} disabled={!manage} />}
        </Field>
        <Field label="How to pay" className="sm:col-span-2" hint="Paybill, bank details; shown in every reminder">
          {(id) => <Input id={id} value={form.paymentInstructions} onChange={(e) => setForm({ ...form, paymentInstructions: e.target.value })} disabled={!manage} />}
        </Field>
        <Field label="Customers never reminded" className="sm:col-span-4" hint="Hold Ctrl or ⌘ to choose several">
          {(id) => (
            <Select
              id={id}
              multiple
              className="h-28"
              value={form.excluded}
              disabled={!manage}
              onChange={(e) => setForm({ ...form, excluded: Array.from(e.target.selectedOptions, (o) => o.value) })}
            >
              {(parties.data ?? []).map((p) => (
                <option key={p.id} value={p.id}>
                  {p.code} {p.name}
                </option>
              ))}
            </Select>
          )}
        </Field>
        <div className="flex items-center justify-end gap-2 sm:col-span-4">
          <ErrorMessage error={save.error} />
          {save.isSuccess && <span className="text-sm text-emerald-700">Saved.</span>}
          {manage && (
            <Button type="submit" busy={save.isPending}>
              Save settings
            </Button>
          )}
        </div>
      </form>
    </Card>
  );
}

type EmailStatus = "Pending" | "Sent" | "Failed" | "Cancelled";

interface Email {
  id: string;
  to: string;
  subject: string;
  category: string;
  relatedId: string | null;
  attachments: { kind: string; id: string; fileName: string }[];
  status: EmailStatus;
  attempts: number;
  nextAttemptAt: string;
  lastError: string | null;
  createdBy: string;
  createdAt: string;
  sentAt: string | null;
}

const emailTones: Record<EmailStatus, "amber" | "green" | "red" | "gray"> = { Pending: "amber", Sent: "green", Failed: "red", Cancelled: "gray" };

export function Emails() {
  const path = useCompanyPath();
  const { can } = useSession();
  const [params, setParams] = useSearchParams();
  const status = params.get("status") ?? "";
  const page = Number(params.get("page") ?? 1);
  const list = useCompanyQuery<Paged<Email>>("emails", "/emails", { status: status || undefined, page, pageSize: 50 });
  const act = useAction(({ id, action }: { id: string; action: "retry" | "cancel" }) => api.post<Email>(path(`/emails/${id}/${action}`)));
  const manage = can(Permission.ReceivablesManage);

  return (
    <>
      <PageHeader
        title="Email outbox"
        description="Invoices, statements and reminders sent to customers. Failed messages are retried automatically for a day, then wait here."
        actions={
          <Select aria-label="Status" className="w-40" value={status} onChange={(e) => setParams(e.target.value ? { status: e.target.value } : {})}>
            <option value="">All</option>
            {Object.keys(emailTones).map((s) => (
              <option key={s}>{s}</option>
            ))}
          </Select>
        }
      />
      <ErrorMessage error={act.error} />
      <QueryState query={list}>
        {(data) => (
          <>
            <Table
              dense
              rows={data.items}
              rowKey={(e) => e.id}
              empty="No emails."
              columns={[
                { header: "Created", cell: (e) => dateTime(e.createdAt) },
                { header: "To", cell: (e) => e.to },
                { header: "Subject", cell: (e) => e.subject, className: "max-w-sm truncate" },
                { header: "Attachments", cell: (e) => e.attachments.map((a) => a.fileName).join(", ") },
                {
                  header: "Status",
                  cell: (e) => (
                    <span title={e.lastError ?? undefined}>
                      <Badge tone={emailTones[e.status]}>{e.status}</Badge>
                      {e.status === "Sent" && <span className="ml-1 text-xs text-slate-500">{dateTime(e.sentAt)}</span>}
                      {e.lastError && e.status !== "Sent" && <span className="ml-1 text-xs text-red-700">{e.lastError}</span>}
                    </span>
                  ),
                },
                {
                  header: "",
                  cell: (e) =>
                    manage &&
                    (e.status === "Failed" || e.status === "Pending") && (
                      <span className="flex gap-1">
                        {e.status === "Failed" && (
                          <Button variant="ghost" onClick={() => act.mutate({ id: e.id, action: "retry" })}>
                            Retry
                          </Button>
                        )}
                        <Button variant="ghost" onClick={() => act.mutate({ id: e.id, action: "cancel" })}>
                          Cancel
                        </Button>
                      </span>
                    ),
                },
              ]}
            />
            <Pager page={data.page} pageSize={data.pageSize} total={data.total} onPage={(p) => setParams({ ...(status ? { status } : {}), page: String(p) })} />
          </>
        )}
      </QueryState>
    </>
  );
}
