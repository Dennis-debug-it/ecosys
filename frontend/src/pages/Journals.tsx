import { useQuery } from "@tanstack/react-query";
import { type ReactNode, useState } from "react";
import { Link, useNavigate, useParams, useSearchParams } from "react-router";
import { api } from "../api/client";
import { accountLabel, byId, useAccounts, useAction, useCompany, useCompanyId, useCompanyPath, useCompanyQuery } from "../api/hooks";
import type { Journal, JournalStatus, Paged } from "../api/types";
import { Permission, useSession } from "../auth/session";
import { Attachments } from "../components/Attachments";
import { type LineDimensions, LineDimensionPickers, useDimensionsEnabled } from "../components/Dimensions";
import { LinesEditor } from "../components/LinesEditor";
import { AccountSelect } from "../components/pickers";
import { Table } from "../components/Table";
import { AmountInput, Button, Card, ErrorMessage, Field, Input, PageHeader, QueryState, Select, StatusBadge } from "../components/ui";
import { date, dateTime, money, moneyOrBlank, parseAmount, sum, today } from "../lib/format";

export function Journals() {
  const companyId = useCompanyId();
  const navigate = useNavigate();
  const { can } = useSession();
  const [params, setParams] = useSearchParams();
  const status = (params.get("status") ?? "") as JournalStatus | "";
  const page = Number(params.get("page") ?? 1);
  const journals = useCompanyQuery<Paged<Journal>>("journals", "/journals", { status: status || undefined, page, pageSize: 50 });

  return (
    <>
      <PageHeader
        title="Journals"
        description="Manual journals go draft → submitted → posted, approved by someone other than their author. Sub-ledger journals post themselves."
        actions={
          <>
            <Select aria-label="Status" value={status} onChange={(e) => setParams(e.target.value ? { status: e.target.value } : {})} className="w-40">
              <option value="">All statuses</option>
              <option>Draft</option>
              <option>Submitted</option>
              <option>Posted</option>
            </Select>
            {can(Permission.JournalsCreate) && <Button onClick={() => navigate(`/c/${companyId}/journals/new`)}>New journal</Button>}
          </>
        }
      />
      <QueryState query={journals}>
        {(data) => (
          <>
            <Table
              rows={data.items}
              rowKey={(j) => j.id}
              onRowClick={(j) => navigate(`/c/${companyId}/journals/${j.id}`)}
              columns={[
                { header: "Date", cell: (j) => date(j.entryDate) },
                { header: "Number", cell: (j) => j.number ?? <span className="text-slate-400">Unnumbered</span> },
                { header: "Description", cell: (j) => j.description, className: "max-w-md truncate" },
                { header: "Source", cell: (j) => j.sourceSystem ?? j.type },
                { header: "Amount", align: "right", cell: (j) => money(j.totalBaseDebit) },
                { header: "Status", cell: (j) => <StatusBadge status={j.status} /> },
              ]}
            />
            <Pager page={data.page} pageSize={data.pageSize} total={data.total} onPage={(p) => setParams({ ...(status ? { status } : {}), page: String(p) })} />
          </>
        )}
      </QueryState>
    </>
  );
}

export function Pager({ page, pageSize, total, onPage }: { page: number; pageSize: number; total: number; onPage: (page: number) => void }) {
  const pages = Math.max(1, Math.ceil(total / pageSize));
  if (pages === 1) return null;
  return (
    <div className="mt-3 flex items-center justify-end gap-2 text-sm text-slate-600">
      <Button variant="secondary" disabled={page <= 1} onClick={() => onPage(page - 1)}>
        Previous
      </Button>
      <span>
        Page {page} of {pages}
      </span>
      <Button variant="secondary" disabled={page >= pages} onClick={() => onPage(page + 1)}>
        Next
      </Button>
    </div>
  );
}

interface DraftLine extends LineDimensions {
  accountId: string;
  description: string;
  debit: string;
  credit: string;
}

const blankLine = (): DraftLine => ({ accountId: "", description: "", debit: "", credit: "" });

export function JournalForm() {
  const path = useCompanyPath();
  const companyId = useCompanyId();
  const navigate = useNavigate();
  const [header, setHeader] = useState({ entryDate: today(), description: "", reference: "", autoReverseOn: "" });
  const [lines, setLines] = useState<DraftLine[]>([blankLine(), blankLine()]);
  const dimensions = useDimensionsEnabled();
  const debit = sum(lines.map((l) => parseAmount(l.debit) || 0));
  const credit = sum(lines.map((l) => parseAmount(l.credit) || 0));
  const invalid = lines.some((l) => Number.isNaN(parseAmount(l.debit)) || Number.isNaN(parseAmount(l.credit)));

  const save = useAction(
    () =>
      api.post<Journal>(path("/journals"), {
        ...header,
        reference: header.reference || null,
        autoReverseOn: header.autoReverseOn || null,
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
      }),
    (journal) => navigate(`/c/${companyId}/journals/${journal.id}`),
  );

  return (
    <>
      <PageHeader title="New journal" description="Saved as a draft. Submit it for approval when it is ready." />
      <form
        className="space-y-4"
        onSubmit={(e) => {
          e.preventDefault();
          save.mutate();
        }}
      >
        <Card>
          <div className="grid grid-cols-1 gap-4 sm:grid-cols-4">
            <Field label="Date">{(id) => <Input id={id} type="date" value={header.entryDate} onChange={(e) => setHeader({ ...header, entryDate: e.target.value })} required />}</Field>
            <Field label="Description" className="sm:col-span-2">
              {(id) => <Input id={id} value={header.description} onChange={(e) => setHeader({ ...header, description: e.target.value })} required />}
            </Field>
            <Field label="Reference">{(id) => <Input id={id} value={header.reference} onChange={(e) => setHeader({ ...header, reference: e.target.value })} />}</Field>
            <Field label="Reverse automatically on" hint="For an accrual or prepayment: usually the first day of next month">
              {(id) => <Input id={id} type="date" value={header.autoReverseOn} onChange={(e) => setHeader({ ...header, autoReverseOn: e.target.value })} />}
            </Field>
          </div>
        </Card>
        <LinesEditor
          lines={lines}
          onChange={setLines}
          blank={blankLine}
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
        <ErrorMessage error={save.error ?? (invalid ? new Error("Amounts must be numbers.") : null)} />
        <div className="flex justify-end gap-2">
          <Button variant="secondary" onClick={() => navigate(-1)}>
            Cancel
          </Button>
          <Button type="submit" busy={save.isPending} disabled={invalid || debit === 0 || debit !== credit}>
            Save draft
          </Button>
        </div>
      </form>
    </>
  );
}

/** The document or process that posted a journal, for drill-down. */
interface JournalSource {
  entityType: string;
  entityId: string;
  label: string;
  link: string;
}

export function JournalDetail() {
  const { journalId } = useParams();
  const path = useCompanyPath();
  const companyId = useCompanyId();
  const navigate = useNavigate();
  const accounts = useAccounts();
  const company = useCompany();
  const { can, session } = useSession();
  const journal = useQuery({ queryKey: ["journal", companyId, journalId], queryFn: () => api.get<Journal>(path(`/journals/${journalId}`)) });
  const [reverse, setReverse] = useState({ open: false, date: today(), reason: "" });

  const act = useAction((action: string) => api.post<Journal>(path(`/journals/${journalId}/${action}`)));
  const remove = useAction(() => api.delete(path(`/journals/${journalId}`)), () => navigate(`/c/${companyId}/journals`));
  const doReverse = useAction(
    () => api.post<Journal>(path(`/journals/${journalId}/reverse`), { reversalDate: reverse.date, reason: reverse.reason }),
    (r) => navigate(`/c/${companyId}/journals/${r.id}`),
  );
  const accountMap = byId(accounts.data);
  const source = useQuery({
    queryKey: ["journal-source", companyId, journalId],
    queryFn: async () => (await api.get<JournalSource | undefined>(path(`/journals/${journalId}/source`))) ?? null,
    enabled: journal.data?.status === "Posted",
  });

  return (
    <QueryState query={journal}>
      {(j) => {
        const mine = j.createdBy.toLowerCase() === session?.userId.toLowerCase();
        return (
          <>
            <PageHeader
              title={j.number ?? "Draft journal"}
              description={j.description}
              actions={
                <>
                  {j.status === "Draft" && j.type === "Manual" && (
                    <>
                      <Button variant="danger" busy={remove.isPending} onClick={() => remove.mutate()}>
                        Delete
                      </Button>
                      <Button busy={act.isPending} onClick={() => act.mutate("submit")}>
                        Submit for approval
                      </Button>
                    </>
                  )}
                  {j.status === "Submitted" && (
                    <>
                      <Button variant="secondary" busy={act.isPending} onClick={() => act.mutate("return")}>
                        Return to draft
                      </Button>
                      {can(Permission.JournalsApprove) && (
                        <Button busy={act.isPending} onClick={() => act.mutate("post")} title={mine ? "You entered this journal; another person must approve it." : undefined}>
                          Approve and post
                        </Button>
                      )}
                    </>
                  )}
                  {j.status === "Posted" && !j.sourceSystem && can(Permission.JournalsReverse) && (
                    <Button variant="secondary" onClick={() => setReverse({ ...reverse, open: !reverse.open })}>
                      Reverse…
                    </Button>
                  )}
                </>
              }
            />
            <ErrorMessage error={act.error ?? remove.error ?? doReverse.error} />
            {reverse.open && (
              <Card title="Reverse this journal" className="my-4">
                <form
                  className="flex flex-wrap items-end gap-3"
                  onSubmit={(e) => {
                    e.preventDefault();
                    doReverse.mutate();
                  }}
                >
                  <Field label="Reversal date">{(id) => <Input id={id} type="date" value={reverse.date} onChange={(e) => setReverse({ ...reverse, date: e.target.value })} required />}</Field>
                  <Field label="Reason" className="min-w-80 flex-1">
                    {(id) => <Input id={id} value={reverse.reason} onChange={(e) => setReverse({ ...reverse, reason: e.target.value })} required />}
                  </Field>
                  <Button type="submit" busy={doReverse.isPending}>
                    Post reversal
                  </Button>
                </form>
              </Card>
            )}
            <dl className="my-4 grid grid-cols-2 gap-4 text-sm sm:grid-cols-4">
              <Info label="Status" value={<StatusBadge status={j.status} />} />
              <Info label="Date" value={date(j.entryDate)} />
              <Info label="Reference" value={j.reference} />
              <Info label="Source" value={j.sourceSystem ? `${j.sourceSystem} ${j.sourceReference ?? ""}` : j.type} />
              {source.data && (
                <Info
                  label="Posted from"
                  value={
                    <Link className="text-brand-700 hover:underline" to={`/c/${companyId}${source.data.link}`}>
                      {source.data.label}
                    </Link>
                  }
                />
              )}
              <Info label="Entered by" value={j.createdBy} />
              <Info label="Submitted by" value={j.submittedBy} />
              <Info label="Posted by" value={j.postedBy ? `${j.postedBy}, ${dateTime(j.postedAt)}` : null} />
              {j.reversesJournalId && (
                <Info label="Reverses" value={<Link className="text-brand-700 hover:underline" to={`/c/${companyId}/journals/${j.reversesJournalId}`}>original journal</Link>} />
              )}
            </dl>
            <Table
              dense
              rows={j.lines}
              rowKey={(l) => l.id}
              columns={[
                { header: "Account", cell: (l) => accountLabel(accountMap.get(l.accountId)) },
                { header: "Description", cell: (l) => l.description },
                { header: "Currency", cell: (l) => (l.currencyCode === company.data?.baseCurrency ? "" : `${l.currencyCode} @ ${l.exchangeRate}`) },
                { header: "Debit", align: "right", cell: (l) => moneyOrBlank(l.debit), footer: money(j.totalBaseDebit) },
                { header: "Credit", align: "right", cell: (l) => moneyOrBlank(l.credit), footer: money(j.totalBaseCredit) },
              ]}
            />
            <div className="mt-6">
              <Attachments entityType="journals" entityId={j.id} />
            </div>
          </>
        );
      }}
    </QueryState>
  );
}

export function Info({ label, value }: { label: string; value: ReactNode }) {
  return (
    <div>
      <dt className="text-xs text-slate-500">{label}</dt>
      <dd className="mt-0.5 text-slate-900">{value || <span className="text-slate-400">—</span>}</dd>
    </div>
  );
}
