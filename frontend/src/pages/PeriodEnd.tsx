import { useState } from "react";
import { Link, useNavigate, useParams } from "react-router";
import { api } from "../api/client";
import { accountLabel, byId, useAccounts, useAction, useCompanyId, useCompanyPath, useCompanyQuery } from "../api/hooks";
import type { IsoDate, Journal } from "../api/types";
import { Permission, useSession } from "../auth/session";
import { type LineDimensions, LineDimensionPickers, useDimensionsEnabled } from "../components/Dimensions";
import { LinesEditor } from "../components/LinesEditor";
import { AccountSelect } from "../components/pickers";
import { describeSchedule, type RecurrenceFrequency, type RecurringStatus, type Schedule, ScheduleFields } from "../components/Recurrence";
import { Table } from "../components/Table";
import { AmountInput, Badge, Button, Card, ErrorMessage, Field, Input, PageHeader, QueryState, StatusBadge } from "../components/ui";
import { date, dateTime, money, moneyOrBlank, parseAmount, sum, today } from "../lib/format";
import { Info } from "./Journals";

interface RecurringJournalLine extends LineDimensions {
  accountId: string;
  debit: number;
  credit: number;
  branchId: string | null;
  description: string | null;
}

export interface RecurringJournal extends Schedule {
  id: string;
  name: string;
  description: string;
  reference: string | null;
  frequency: RecurrenceFrequency;
  status: RecurringStatus;
  postedCount: number;
  nextRunDate: IsoDate | null;
  total: number;
  lines: RecurringJournalLine[];
  createdBy: string;
  createdAt: string;
  approvedBy: string | null;
  approvedAt: string | null;
  lastRunAt: string | null;
  lastError: string | null;
}

export const recurringTones: Record<RecurringStatus, "gray" | "green" | "amber" | "blue"> = { Draft: "gray", Active: "green", Paused: "amber", Completed: "blue" };

export function RecurringJournals() {
  const companyId = useCompanyId();
  const path = useCompanyPath();
  const navigate = useNavigate();
  const { can } = useSession();
  const list = useCompanyQuery<RecurringJournal[]>("recurring-journals", "/recurring-journals");
  const run = useAction(() => api.post<{ posted: number }>(path("/recurring-journals/run-due"), { asOf: null }));

  return (
    <>
      <PageHeader
        title="Recurring journals"
        description="Rent, standing accruals and prepayment releases. Set up by one person, approved by another, then posted automatically on each due date."
        actions={
          <>
            {can(Permission.JournalsApprove) && (
              <Button variant="secondary" busy={run.isPending} onClick={() => run.mutate()}>
                Post what is due now
              </Button>
            )}
            {can(Permission.JournalsCreate) && <Button onClick={() => navigate(`/c/${companyId}/recurring-journals/new`)}>New recurring journal</Button>}
          </>
        }
      />
      <ErrorMessage error={run.error} />
      {run.data && <p className="mb-3 text-sm text-emerald-700">{run.data.posted} journal(s) posted.</p>}
      <QueryState query={list}>
        {(items) => (
          <Table
            rows={items}
            rowKey={(r) => r.id}
            onRowClick={(r) => navigate(`/c/${companyId}/recurring-journals/${r.id}`)}
            empty="No recurring journals yet."
            columns={[
              { header: "Name", cell: (r) => r.name },
              { header: "Schedule", cell: (r) => describeSchedule(r) },
              { header: "Next", cell: (r) => date(r.nextRunDate) },
              { header: "Posted", align: "right", cell: (r) => r.postedCount },
              { header: "Amount", align: "right", cell: (r) => money(r.total) },
              {
                header: "Status",
                cell: (r) => (
                  <span className="flex items-center gap-1">
                    <Badge tone={recurringTones[r.status]}>{r.status}</Badge>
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

interface DraftLine extends LineDimensions {
  accountId: string;
  description: string;
  debit: string;
  credit: string;
}

const blank = (): DraftLine => ({ accountId: "", description: "", debit: "", credit: "" });

export function RecurringJournalForm() {
  const { id } = useParams();
  const existing = useCompanyQuery<RecurringJournal>("recurring-journal", `/recurring-journals/${id}`, undefined, !!id);
  if (id && !existing.data) return <QueryState query={existing}>{() => null}</QueryState>;
  return <RecurringJournalEditor key={id ?? "new"} existing={existing.data} />;
}

function RecurringJournalEditor({ existing }: { existing?: RecurringJournal }) {
  const path = useCompanyPath();
  const companyId = useCompanyId();
  const navigate = useNavigate();
  const dimensions = useDimensionsEnabled();
  const [header, setHeader] = useState({ name: existing?.name ?? "", description: existing?.description ?? "", reference: existing?.reference ?? "" });
  const [schedule, setSchedule] = useState<Schedule>(
    existing ?? { frequency: "Monthly", interval: 1, startDate: today(), endDate: null, occurrences: null },
  );
  const [lines, setLines] = useState<DraftLine[]>(
    existing?.lines.map((l) => ({ ...l, description: l.description ?? "", debit: l.debit ? String(l.debit) : "", credit: l.credit ? String(l.credit) : "" })) ?? [blank(), blank()],
  );
  const debit = sum(lines.map((l) => parseAmount(l.debit) || 0));
  const credit = sum(lines.map((l) => parseAmount(l.credit) || 0));

  const save = useAction(
    () => {
      const body = {
        ...header,
        reference: header.reference || null,
        frequency: schedule.frequency,
        interval: schedule.interval,
        startDate: schedule.startDate,
        endDate: schedule.endDate,
        occurrences: schedule.occurrences,
        lines: lines
          .filter((l) => l.accountId)
          .map((l) => ({
            accountId: l.accountId,
            debit: parseAmount(l.debit),
            credit: parseAmount(l.credit),
            description: l.description || null,
            costCentreId: l.costCentreId || null,
            departmentId: l.departmentId || null,
            projectId: l.projectId || null,
          })),
      };
      return existing ? api.put<RecurringJournal>(path(`/recurring-journals/${existing.id}`), body) : api.post<RecurringJournal>(path("/recurring-journals"), body);
    },
    (r) => navigate(`/c/${companyId}/recurring-journals/${r.id}`),
  );

  return (
    <>
      <PageHeader title={existing ? `Edit ${existing.name}` : "New recurring journal"} description="Saved as a draft. Another person approves it before anything posts." />
      <form
        className="space-y-4"
        onSubmit={(e) => {
          e.preventDefault();
          save.mutate();
        }}
      >
        <Card>
          <div className="grid grid-cols-1 gap-4 sm:grid-cols-4">
            <Field label="Name">{(id) => <Input id={id} value={header.name} onChange={(e) => setHeader({ ...header, name: e.target.value })} required />}</Field>
            <Field label="Journal description" className="sm:col-span-2">
              {(id) => <Input id={id} value={header.description} onChange={(e) => setHeader({ ...header, description: e.target.value })} required />}
            </Field>
            <Field label="Reference">{(id) => <Input id={id} value={header.reference} onChange={(e) => setHeader({ ...header, reference: e.target.value })} />}</Field>
          </div>
          <div className="mt-4">
            <ScheduleFields value={schedule} onChange={setSchedule} />
          </div>
        </Card>
        <LinesEditor
          lines={lines}
          onChange={setLines}
          blank={blank}
          headers={[{ label: "Account", className: "w-80" }, { label: "Description" }, { label: "Debit", className: "w-36 text-right" }, { label: "Credit", className: "w-36 text-right" }]}
          renderLine={(line, update, i) => [
            <div key="a">
              <AccountSelect aria-label={`Account, line ${i + 1}`} value={line.accountId} onChange={(v) => update({ accountId: v })} filter={(a) => !a.isControlAccount} />
              {dimensions && <LineDimensionPickers value={line} onChange={update} line={i} />}
            </div>,
            <Input key="d" aria-label={`Description, line ${i + 1}`} value={line.description} onChange={(e) => update({ description: e.target.value })} />,
            <AmountInput key="dr" aria-label={`Debit, line ${i + 1}`} value={line.debit} onChange={(e) => update({ debit: e.target.value, credit: e.target.value ? "" : line.credit })} />,
            <AmountInput key="cr" aria-label={`Credit, line ${i + 1}`} value={line.credit} onChange={(e) => update({ credit: e.target.value, debit: e.target.value ? "" : line.debit })} />,
          ]}
          footer={
            <tfoot className="border-t-2 border-slate-300 bg-slate-50 font-semibold tabular-nums">
              <tr>
                <td className="px-2 py-2" colSpan={2}>
                  {debit !== credit && <span className="font-normal text-red-700">Out of balance by {money(Math.abs(debit - credit))}</span>}
                </td>
                <td className="px-2 py-2 text-right">{money(debit)}</td>
                <td className="px-2 py-2 text-right">{money(credit)}</td>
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
          <Button type="submit" busy={save.isPending} disabled={debit === 0 || debit !== credit}>
            Save
          </Button>
        </div>
      </form>
    </>
  );
}

export function RecurringJournalDetail() {
  const { id } = useParams();
  const path = useCompanyPath();
  const companyId = useCompanyId();
  const navigate = useNavigate();
  const { can, session } = useSession();
  const accounts = useAccounts();
  const item = useCompanyQuery<RecurringJournal>("recurring-journal", `/recurring-journals/${id}`);
  const journals = useCompanyQuery<Journal[]>("recurring-journal-journals", `/recurring-journals/${id}/journals`);
  const act = useAction((action: string) => api.post<RecurringJournal>(path(`/recurring-journals/${id}/${action}`)));
  const remove = useAction(() => api.delete(path(`/recurring-journals/${id}`)), () => navigate(`/c/${companyId}/recurring-journals`));
  const accountMap = byId(accounts.data);

  return (
    <QueryState query={item}>
      {(r) => {
        const mine = r.createdBy.toLowerCase() === session?.userId.toLowerCase();
        return (
          <>
            <PageHeader
              title={r.name}
              description={r.description}
              actions={
                <>
                  {r.status === "Draft" && can(Permission.JournalsCreate) && (
                    <>
                      <Button variant="danger" busy={remove.isPending} onClick={() => remove.mutate()}>
                        Delete
                      </Button>
                      <Button variant="secondary" onClick={() => navigate(`/c/${companyId}/recurring-journals/${r.id}/edit`)}>
                        Edit
                      </Button>
                    </>
                  )}
                  {r.status === "Draft" && can(Permission.JournalsApprove) && (
                    <Button busy={act.isPending} onClick={() => act.mutate("approve")} title={mine ? "You set this up; another person must approve it." : undefined}>
                      Approve
                    </Button>
                  )}
                  {r.status === "Active" && can(Permission.JournalsCreate) && (
                    <Button variant="secondary" busy={act.isPending} onClick={() => act.mutate("pause")}>
                      Pause
                    </Button>
                  )}
                  {r.status === "Paused" && can(Permission.JournalsApprove) && (
                    <Button busy={act.isPending} onClick={() => act.mutate("resume")}>
                      Resume
                    </Button>
                  )}
                  {(r.status === "Active" || r.status === "Paused") && can(Permission.JournalsCreate) && (
                    <Button variant="danger" busy={act.isPending} onClick={() => act.mutate("end")}>
                      End
                    </Button>
                  )}
                </>
              }
            />
            <ErrorMessage error={act.error ?? remove.error} />
            {r.lastError && <ErrorMessage error={new Error(`Last run failed: ${r.lastError}`)} />}
            <dl className="my-4 grid grid-cols-2 gap-4 text-sm sm:grid-cols-4">
              <Info label="Status" value={<Badge tone={recurringTones[r.status]}>{r.status}</Badge>} />
              <Info label="Schedule" value={describeSchedule(r)} />
              <Info label="Next posting" value={date(r.nextRunDate)} />
              <Info label="Posted so far" value={String(r.postedCount)} />
              <Info label="Set up by" value={`${r.createdBy}, ${dateTime(r.createdAt)}`} />
              <Info label="Approved by" value={r.approvedBy ? `${r.approvedBy}, ${dateTime(r.approvedAt)}` : null} />
              <Info label="Reference" value={r.reference} />
              <Info label="Last run" value={dateTime(r.lastRunAt)} />
            </dl>
            <Table
              dense
              rows={r.lines}
              rowKey={(l) => `${l.accountId}-${l.debit}-${l.credit}-${l.description}`}
              columns={[
                { header: "Account", cell: (l) => accountLabel(accountMap.get(l.accountId)) },
                { header: "Description", cell: (l) => l.description },
                { header: "Debit", align: "right", cell: (l) => moneyOrBlank(l.debit), footer: money(r.total) },
                { header: "Credit", align: "right", cell: (l) => moneyOrBlank(l.credit), footer: money(r.total) },
              ]}
            />
            <h2 className="mt-6 mb-2 text-sm font-semibold">Journals posted</h2>
            <QueryState query={journals}>
              {(js) => (
                <Table
                  dense
                  rows={js}
                  rowKey={(j) => j.id}
                  empty="Nothing posted yet."
                  columns={[
                    { header: "Date", cell: (j) => date(j.entryDate) },
                    {
                      header: "Number",
                      cell: (j) => (
                        <Link className="text-brand-700 hover:underline" to={`/c/${companyId}/journals/${j.id}`}>
                          {j.number}
                        </Link>
                      ),
                    },
                    { header: "Amount", align: "right", cell: (j) => money(j.totalBaseDebit) },
                    { header: "Status", cell: (j) => <StatusBadge status={j.status} /> },
                  ]}
                />
              )}
            </QueryState>
          </>
        );
      }}
    </QueryState>
  );
}

interface RevaluationLine {
  source: "Receivables" | "Payables" | "Bank";
  accountId: string;
  accountCode: string;
  accountName: string;
  name: string | null;
  currencyCode: string;
  foreignBalance: number;
  carryingBase: number;
  rate: number;
  revaluedBase: number;
  adjustment: number;
  gainOrLoss: number;
}

interface RevaluationPreview {
  baseCurrency: string;
  asOf: IsoDate;
  reverseOn: IsoDate;
  lines: RevaluationLine[];
  netGain: number;
  journalId: string | null;
  journalNumber: string | null;
}

export function Revaluation() {
  const companyId = useCompanyId();
  const path = useCompanyPath();
  const { can } = useSession();
  const [asOf, setAsOf] = useState(today());
  const preview = useCompanyQuery<RevaluationPreview>("revaluation-preview", "/revaluations/preview", { asOf });
  const history = useCompanyQuery<Journal[]>("revaluations", "/revaluations");
  const post = useAction(() => api.post<Journal>(path("/revaluations"), { asOf }));

  return (
    <>
      <PageHeader
        title="Currency revaluation"
        description="Restates foreign-currency receivables, payables and bank balances at the closing rate (IAS 21). The journal reverses on the first day of the next period, so realised differences are booked in full when items settle."
        actions={
          <>
            <Field label="As at">{(id) => <Input id={id} type="date" value={asOf} onChange={(e) => setAsOf(e.target.value)} />}</Field>
            {can(Permission.RevaluationRun) && (
              <Button busy={post.isPending} disabled={!preview.data || preview.data.lines.length === 0 || !!preview.data.journalId} onClick={() => post.mutate()}>
                Post revaluation
              </Button>
            )}
          </>
        }
      />
      <ErrorMessage error={post.error} />
      {post.data && (
        <p className="mb-3 text-sm text-emerald-700">
          Posted{" "}
          <Link className="underline" to={`/c/${companyId}/journals/${post.data.id}`}>
            {post.data.number}
          </Link>
          .
        </p>
      )}
      <QueryState query={preview}>
        {(p) => (
          <>
            {p.journalId && (
              <p className="mb-3 text-sm text-slate-600">
                Already posted for this date as{" "}
                <Link className="text-brand-700 underline" to={`/c/${companyId}/journals/${p.journalId}`}>
                  {p.journalNumber}
                </Link>
                .
              </p>
            )}
            <Table
              dense
              rows={p.lines}
              rowKey={(l) => `${l.source}-${l.accountId}-${l.name}-${l.currencyCode}`}
              empty="No foreign-currency balances to revalue."
              columns={[
                { header: "Source", cell: (l) => l.source },
                { header: "Account", cell: (l) => `${l.accountCode} ${l.accountName}` },
                { header: "Party or account", cell: (l) => l.name },
                { header: "Currency", cell: (l) => l.currencyCode },
                { header: "Foreign balance", align: "right", cell: (l) => money(l.foreignBalance) },
                { header: `Carrying (${p.baseCurrency})`, align: "right", cell: (l) => money(l.carryingBase) },
                { header: "Rate", align: "right", cell: (l) => l.rate },
                { header: "Revalued", align: "right", cell: (l) => money(l.revaluedBase) },
                { header: "Gain (loss)", align: "right", cell: (l) => money(l.gainOrLoss), footer: money(p.netGain) },
              ]}
            />
            <p className="mt-2 text-xs text-slate-500">Reverses on {date(p.reverseOn)}.</p>
          </>
        )}
      </QueryState>
      <h2 className="mt-8 mb-2 text-sm font-semibold">Earlier revaluations</h2>
      <QueryState query={history}>
        {(js) => (
          <Table
            dense
            rows={js}
            rowKey={(j) => j.id}
            empty="None yet."
            columns={[
              { header: "Date", cell: (j) => date(j.entryDate) },
              {
                header: "Number",
                cell: (j) => (
                  <Link className="text-brand-700 hover:underline" to={`/c/${companyId}/journals/${j.id}`}>
                    {j.number}
                  </Link>
                ),
              },
              { header: "Description", cell: (j) => j.description },
              { header: "Amount", align: "right", cell: (j) => money(j.totalBaseDebit) },
            ]}
          />
        )}
      </QueryState>
    </>
  );
}
