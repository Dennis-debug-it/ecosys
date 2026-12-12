import { useState } from "react";
import { api } from "../api/client";
import { useAction, useCompanyPath, useCompanyQuery } from "../api/hooks";
import type { IsoDate } from "../api/types";
import { Permission, useSession } from "../auth/session";
import { Table } from "../components/Table";
import { Badge, Button, Card, ErrorMessage, Field, Input, PageHeader, QueryState } from "../components/ui";
import { date, dateTime, humanize, money, today } from "../lib/format";

type ApprovalDocumentType = "ManualJournal" | "SupplierBill" | "SupplierPayment";
const documentTypes: ApprovalDocumentType[] = ["ManualJournal", "SupplierBill", "SupplierPayment"];

interface Delegation {
  id: string;
  delegatorId: string;
  delegateId: string;
  documentTypes: ApprovalDocumentType[];
  startsOn: IsoDate;
  endsOn: IsoDate;
  reason: string | null;
  createdBy: string;
  createdAt: string;
  revokedBy: string | null;
  revokedAt: string | null;
}

interface DelegatedApproval {
  id: string;
  delegationId: string;
  documentType: ApprovalDocumentType;
  documentId: string | null;
  amount: number;
  approvedBy: string;
  onBehalfOf: string;
  approvedAt: string;
}

function addDays(d: IsoDate, days: number): IsoDate {
  const t = new Date(`${d}T00:00:00Z`);
  t.setUTCDate(t.getUTCDate() + days);
  return t.toISOString().slice(0, 10);
}

export function Delegations() {
  const path = useCompanyPath();
  const { session, can } = useSession();
  const admin = can(Permission.SetupManage);
  const list = useCompanyQuery<Delegation[]>("delegations", "/approval-delegations");
  const approvals = useCompanyQuery<DelegatedApproval[]>("delegated-approvals", "/approval-delegations/approvals");
  const [form, setForm] = useState({ delegatorId: "", delegateId: "", types: [...documentTypes], startsOn: today(), endsOn: addDays(today(), 14), reason: "" });
  const create = useAction(
    () =>
      api.post<Delegation>(path("/approval-delegations"), {
        delegatorId: admin && form.delegatorId ? form.delegatorId : null,
        delegateId: form.delegateId,
        documentTypes: form.types,
        startsOn: form.startsOn,
        endsOn: form.endsOn,
        reason: form.reason || null,
      }),
    () => setForm({ ...form, delegateId: "", reason: "" }),
  );
  const revoke = useAction((id: string) => api.post<Delegation>(path(`/approval-delegations/${id}/revoke`)));
  const t = today();

  return (
    <>
      <PageHeader
        title="Approval cover"
        description="While you are away, let a colleague approve within your limits, for up to 90 days. Everything they approve for you is listed here for your review."
      />
      <Card title="Delegate my approvals" className="mb-6">
        <form
          className="grid gap-4 sm:grid-cols-6"
          onSubmit={(e) => {
            e.preventDefault();
            create.mutate();
          }}
        >
          {admin && (
            <Field label="On behalf of" hint="Blank for yourself" className="sm:col-span-2">
              {(id) => <Input id={id} placeholder={session?.userId} value={form.delegatorId} onChange={(e) => setForm({ ...form, delegatorId: e.target.value })} />}
            </Field>
          )}
          <Field label="Colleague (user id)" className="sm:col-span-2">
            {(id) => <Input id={id} value={form.delegateId} onChange={(e) => setForm({ ...form, delegateId: e.target.value })} required />}
          </Field>
          <Field label="From">{(id) => <Input id={id} type="date" value={form.startsOn} onChange={(e) => setForm({ ...form, startsOn: e.target.value })} required />}</Field>
          <Field label="To">{(id) => <Input id={id} type="date" value={form.endsOn} onChange={(e) => setForm({ ...form, endsOn: e.target.value })} required />}</Field>
          <fieldset className="sm:col-span-3">
            <legend className="text-xs font-medium text-slate-600">Covers</legend>
            <div className="mt-2 flex flex-wrap gap-4 text-sm">
              {documentTypes.map((d) => (
                <label key={d} className="flex items-center gap-1.5">
                  <input
                    type="checkbox"
                    checked={form.types.includes(d)}
                    onChange={(e) => setForm({ ...form, types: e.target.checked ? [...form.types, d] : form.types.filter((x) => x !== d) })}
                  />
                  {humanize(d)}
                </label>
              ))}
            </div>
          </fieldset>
          <Field label="Reason" className="sm:col-span-3">
            {(id) => <Input id={id} value={form.reason} placeholder="Annual leave" onChange={(e) => setForm({ ...form, reason: e.target.value })} />}
          </Field>
          <div className="flex items-center justify-end gap-2 sm:col-span-6">
            <ErrorMessage error={create.error} />
            <Button type="submit" busy={create.isPending} disabled={form.types.length === 0}>
              Delegate
            </Button>
          </div>
        </form>
      </Card>
      <ErrorMessage error={revoke.error} />
      <QueryState query={list}>
        {(items) => (
          <Table
            dense
            rows={items}
            rowKey={(d) => d.id}
            empty="No delegations."
            columns={[
              { header: "Approver", cell: (d) => d.delegatorId },
              { header: "Covered by", cell: (d) => d.delegateId },
              { header: "Period", cell: (d) => `${date(d.startsOn)} to ${date(d.endsOn)}` },
              { header: "Covers", cell: (d) => d.documentTypes.map(humanize).join(", ") },
              { header: "Reason", cell: (d) => d.reason },
              {
                header: "Status",
                cell: (d) =>
                  d.revokedAt ? (
                    <Badge>Revoked {dateTime(d.revokedAt)}</Badge>
                  ) : d.endsOn < t ? (
                    <Badge>Ended</Badge>
                  ) : d.startsOn > t ? (
                    <Badge tone="blue">Scheduled</Badge>
                  ) : (
                    <Badge tone="green">Active</Badge>
                  ),
              },
              {
                header: "",
                cell: (d) =>
                  !d.revokedAt &&
                  d.endsOn >= t &&
                  (admin || d.delegatorId.toLowerCase() === session?.userId.toLowerCase()) && (
                    <Button variant="ghost" busy={revoke.isPending} onClick={() => revoke.mutate(d.id)}>
                      Revoke
                    </Button>
                  ),
              },
            ]}
          />
        )}
      </QueryState>
      <h2 className="mt-6 mb-2 text-sm font-semibold">Approvals made under cover</h2>
      <QueryState query={approvals}>
        {(rows) => (
          <Table
            dense
            rows={rows}
            rowKey={(a) => a.id}
            empty="None yet."
            columns={[
              { header: "When", cell: (a) => dateTime(a.approvedAt) },
              { header: "Document", cell: (a) => humanize(a.documentType) },
              { header: "Approved by", cell: (a) => a.approvedBy },
              { header: "On behalf of", cell: (a) => a.onBehalfOf },
              { header: "Amount", align: "right", cell: (a) => money(a.amount) },
            ]}
          />
        )}
      </QueryState>
    </>
  );
}
