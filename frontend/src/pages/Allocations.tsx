import { useState } from "react";
import { Link, useNavigate, useParams } from "react-router";
import { api } from "../api/client";
import { accountLabel, byId, useAccounts, useAction, useCompanyId, useCompanyPath, useCompanyQuery } from "../api/hooks";
import type { Guid, IsoDate } from "../api/types";
import { Permission, useSession } from "../auth/session";
import { type DimensionType, DimensionSelect, dimensionTypes, useDimensions } from "../components/Dimensions";
import { Table } from "../components/Table";
import { Badge, Button, Card, ErrorMessage, Field, Input, PageHeader, QueryState, Select } from "../components/ui";
import { date, dateTime, money, today } from "../lib/format";
import { RangeFields, Summary } from "./Tax";

type AllocationBasis = "FixedPercent" | "Revenue" | "DirectCost" | "DirectLabour";

interface AllocationRule {
  id: Guid;
  name: string;
  description: string | null;
  sequence: number;
  sourceAccountIds: Guid[];
  sourceCostCentreId: Guid | null;
  targetType: DimensionType;
  basis: AllocationBasis;
  targets: { dimensionId: Guid; percent: number | null }[];
  isActive: boolean;
}

interface AllocationRun {
  id: Guid;
  ruleId: Guid;
  from: IsoDate;
  to: IsoDate;
  amount: number;
  journalId: Guid | null;
  reversalJournalId: Guid | null;
  runBy: string;
  runAt: string;
}

interface AllocationPreview {
  pool: number;
  targets: { dimensionId: Guid; code: string; name: string; basisAmount: number; percent: number; amount: number }[];
}

const bases: { basis: AllocationBasis; label: string }[] = [
  { basis: "FixedPercent", label: "Fixed percentages" },
  { basis: "Revenue", label: "Revenue in the period" },
  { basis: "DirectCost", label: "Direct costs in the period" },
  { basis: "DirectLabour", label: "Labour cost in the period" },
];

function lastMonth(): { from: IsoDate; to: IsoDate } {
  const [y, m] = today().split("-").map(Number) as [number, number];
  const year = m === 1 ? y - 1 : y;
  const month = m === 1 ? 12 : m - 1;
  const end = new Date(Date.UTC(year, month, 0)).getUTCDate();
  const mm = String(month).padStart(2, "0");
  return { from: `${year}-${mm}-01`, to: `${year}-${mm}-${end}` };
}

/** Rules that spread pooled overheads, and running them all for a period. */
export function Allocations() {
  const companyId = useCompanyId();
  const path = useCompanyPath();
  const navigate = useNavigate();
  const { can } = useSession();
  const rules = useCompanyQuery<AllocationRule[]>("allocation-rules", "/allocation-rules");
  const runs = useCompanyQuery<AllocationRun[]>("allocation-runs", "/allocation-runs");
  const dims = byId(useDimensions().data);
  const [period, setPeriod] = useState(lastMonth);
  const [ran, setRan] = useState<AllocationRun[] | null>(null);
  const runAll = useAction(() => api.post<AllocationRun[]>(path("/allocation-rules/run"), period), setRan);
  const manage = can(Permission.AllocationsManage);
  const ruleNames = byId(rules.data);

  return (
    <>
      <PageHeader
        title="Overhead allocation"
        description="Each rule moves the costs pooled on its accounts to cost centres, departments or projects, on the same accounts, so profit is unchanged and each target carries its share. Rules run in sequence order, so service departments can be stepped down first."
        actions={manage && <Button onClick={() => navigate(`/c/${companyId}/allocations/new`)}>New rule</Button>}
      />
      <QueryState query={rules}>
        {(rows) => (
          <Table
            rows={rows}
            rowKey={(r) => r.id}
            onRowClick={(r) => navigate(`/c/${companyId}/allocations/${r.id}`)}
            empty="No allocation rules yet."
            columns={[
              { header: "#", cell: (r) => r.sequence },
              { header: "Rule", cell: (r) => <span className="font-medium">{r.name}</span> },
              { header: "From", cell: (r) => (r.sourceCostCentreId ? `${dims.get(r.sourceCostCentreId)?.code ?? ""} cost centre` : "Untagged costs") },
              { header: "To", cell: (r) => `${r.targets.length} ${dimensionTypes.find((t) => t.type === r.targetType)?.label.toLowerCase()}${r.targets.length === 1 ? "" : "s"}` },
              { header: "Basis", cell: (r) => bases.find((b) => b.basis === r.basis)?.label },
              { header: "", cell: (r) => !r.isActive && <Badge>Inactive</Badge> },
            ]}
          />
        )}
      </QueryState>
      {manage && (
        <Card title="Run every active rule" className="mt-6">
          <form
            className="flex flex-wrap items-end gap-3"
            onSubmit={(e) => {
              e.preventDefault();
              runAll.mutate();
            }}
          >
            <RangeFields range={period} onChange={setPeriod} />
            <Button type="submit" busy={runAll.isPending}>
              Run allocations
            </Button>
            <ErrorMessage error={runAll.error} />
          </form>
          {ran && <p className="mt-3 text-sm text-slate-600">{ran.length === 0 ? "Nothing was left to allocate." : `${ran.length} rule${ran.length === 1 ? "" : "s"} posted.`}</p>}
        </Card>
      )}
      <Card title="Recent runs" className="mt-6">
        <QueryState query={runs}>{(rows) => <RunTable runs={rows} ruleName={(id) => ruleNames.get(id)?.name ?? ""} />}</QueryState>
      </Card>
    </>
  );
}

function RunTable({ runs, ruleName }: { runs: AllocationRun[]; ruleName?: (id: Guid) => string }) {
  const companyId = useCompanyId();
  const path = useCompanyPath();
  const { can } = useSession();
  const undo = useAction((run: AllocationRun) => api.post(path(`/allocation-runs/${run.id}/undo`), { date: null }));
  return (
    <>
      <ErrorMessage error={undo.error} />
      <Table
        dense
        rows={runs}
        rowKey={(r) => r.id}
        empty="Not run yet."
        columns={[
          ...(ruleName ? [{ header: "Rule", cell: (r: AllocationRun) => ruleName(r.ruleId) }] : []),
          { header: "Period", cell: (r) => `${date(r.from)} – ${date(r.to)}` },
          { header: "Amount", align: "right", cell: (r) => money(r.amount) },
          { header: "Run", cell: (r) => `${r.runBy}, ${dateTime(r.runAt)}` },
          {
            header: "",
            cell: (r) => (
              <div className="flex items-center justify-end gap-3">
                {r.journalId && (
                  <Link className="text-brand-700 hover:underline" to={`/c/${companyId}/journals/${r.journalId}`}>
                    Journal
                  </Link>
                )}
                {r.reversalJournalId ? (
                  <Badge>Undone</Badge>
                ) : (
                  can(Permission.AllocationsManage) && (
                    <Button variant="ghost" busy={undo.isPending} onClick={() => undo.mutate(r)}>
                      Undo
                    </Button>
                  )
                )}
              </div>
            ),
          },
        ]}
      />
    </>
  );
}

export function AllocationDetail() {
  const { id } = useParams();
  const companyId = useCompanyId();
  const path = useCompanyPath();
  const navigate = useNavigate();
  const { can } = useSession();
  const rule = useCompanyQuery<AllocationRule>("allocation-rule", `/allocation-rules/${id}`);
  const runs = useCompanyQuery<AllocationRun[]>("allocation-runs", "/allocation-runs", { ruleId: id });
  const accounts = byId(useAccounts().data);
  const dims = byId(useDimensions().data);
  const [period, setPeriod] = useState(lastMonth);
  const preview = useCompanyQuery<AllocationPreview>("allocation-preview", `/allocation-rules/${id}/preview`, period);
  const run = useAction(() => api.post(path(`/allocation-rules/${id}/run`), period));
  const remove = useAction(() => api.delete(path(`/allocation-rules/${id}`)), () => navigate(`/c/${companyId}/allocations`));
  const manage = can(Permission.AllocationsManage);

  return (
    <QueryState query={rule}>
      {(r) => (
        <>
          <PageHeader
            title={r.name}
            description={r.description ?? undefined}
            actions={
              manage && (
                <>
                  <Button variant="danger" busy={remove.isPending} onClick={() => remove.mutate()}>
                    Delete
                  </Button>
                  <Button variant="secondary" onClick={() => navigate(`/c/${companyId}/allocations/${r.id}/edit`)}>
                    Edit
                  </Button>
                </>
              )
            }
          />
          <ErrorMessage error={remove.error} />
          <Card className="mb-4">
            <dl className="grid gap-4 text-sm sm:grid-cols-4">
              <div>
                <dt className="text-slate-500">Source accounts</dt>
                <dd>{r.sourceAccountIds.map((a) => accountLabel(accounts.get(a))).join(", ")}</dd>
              </div>
              <div>
                <dt className="text-slate-500">Pool</dt>
                <dd>{r.sourceCostCentreId ? `Costs in cost centre ${dims.get(r.sourceCostCentreId)?.code}` : "Costs with no target tag"}</dd>
              </div>
              <div>
                <dt className="text-slate-500">Basis</dt>
                <dd>{bases.find((b) => b.basis === r.basis)?.label}</dd>
              </div>
              <div>
                <dt className="text-slate-500">Sequence</dt>
                <dd>
                  {r.sequence} {!r.isActive && <Badge>Inactive</Badge>}
                </dd>
              </div>
            </dl>
          </Card>
          <Card
            title="Preview"
            actions={
              <div className="flex items-end gap-2">
                <RangeFields range={period} onChange={setPeriod} />
                {manage && r.isActive && (
                  <Button busy={run.isPending} disabled={!preview.data?.pool} onClick={() => run.mutate()}>
                    Post allocation
                  </Button>
                )}
              </div>
            }
          >
            <ErrorMessage error={run.error} />
            <QueryState query={preview}>
              {(p) => (
                <>
                  <div className="mb-3 grid gap-4 sm:grid-cols-3">
                    <Summary label="Left in the pool" value={money(p.pool)} strong />
                  </div>
                  <Table
                    dense
                    rows={p.targets}
                    rowKey={(t) => t.dimensionId}
                    columns={[
                      { header: "Target", cell: (t) => `${t.code} ${t.name}` },
                      { header: r.basis === "FixedPercent" ? "Set %" : "Basis", align: "right", cell: (t) => (r.basis === "FixedPercent" ? `${t.basisAmount}%` : money(t.basisAmount)) },
                      { header: "Share", align: "right", cell: (t) => `${t.percent}%` },
                      { header: "Amount", align: "right", cell: (t) => money(t.amount), footer: money(p.pool) },
                    ]}
                  />
                </>
              )}
            </QueryState>
          </Card>
          <Card title="Runs" className="mt-4">
            <QueryState query={runs}>{(rows) => <RunTable runs={rows} />}</QueryState>
          </Card>
        </>
      )}
    </QueryState>
  );
}

export function AllocationForm() {
  const { id } = useParams();
  const existing = useCompanyQuery<AllocationRule>("allocation-rule", `/allocation-rules/${id}`, undefined, !!id);
  if (id && !existing.data) return <QueryState query={existing}>{() => null}</QueryState>;
  return <RuleEditor key={id ?? "new"} existing={existing.data} />;
}

function RuleEditor({ existing }: { existing?: AllocationRule }) {
  const companyId = useCompanyId();
  const path = useCompanyPath();
  const navigate = useNavigate();
  const accounts = useAccounts();
  const [form, setForm] = useState({
    name: existing?.name ?? "",
    description: existing?.description ?? "",
    sequence: String(existing?.sequence ?? 10),
    sourceAccountIds: existing?.sourceAccountIds ?? [],
    sourceCostCentreId: existing?.sourceCostCentreId ?? "",
    targetType: existing?.targetType ?? ("CostCentre" as DimensionType),
    basis: existing?.basis ?? ("FixedPercent" as AllocationBasis),
    isActive: existing?.isActive ?? true,
  });
  const [targets, setTargets] = useState<{ dimensionId: string; percent: string }[]>(
    existing?.targets.map((t) => ({ dimensionId: t.dimensionId, percent: t.percent == null ? "" : String(t.percent) })) ?? [{ dimensionId: "", percent: "" }],
  );
  const fixed = form.basis === "FixedPercent";
  const totalPercent = targets.reduce((s, t) => s + (Number(t.percent) || 0), 0);
  const save = useAction(
    () => {
      const body = {
        ...form,
        sequence: Number(form.sequence) || 0,
        description: form.description || null,
        sourceCostCentreId: form.sourceCostCentreId || null,
        targets: targets.filter((t) => t.dimensionId).map((t) => ({ dimensionId: t.dimensionId, percent: fixed ? Number(t.percent) : null })),
      };
      return existing ? api.put<AllocationRule>(path(`/allocation-rules/${existing.id}`), body) : api.post<AllocationRule>(path("/allocation-rules"), body);
    },
    (r) => navigate(`/c/${companyId}/allocations/${r.id}`),
  );
  const expense = (accounts.data ?? []).filter((a) => a.type === "Expense" && a.isPostable);

  return (
    <>
      <PageHeader title={existing ? `Edit ${existing.name}` : "New allocation rule"} />
      <form
        className="space-y-4"
        onSubmit={(e) => {
          e.preventDefault();
          save.mutate();
        }}
      >
        <Card>
          <div className="grid gap-4 sm:grid-cols-4">
            <Field label="Name" className="sm:col-span-2">
              {(fid) => <Input id={fid} value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} placeholder="Head office rent" required />}
            </Field>
            <Field label="Sequence" hint="Lower runs first">
              {(fid) => <Input id={fid} type="number" value={form.sequence} onChange={(e) => setForm({ ...form, sequence: e.target.value })} />}
            </Field>
            <label className="flex items-center gap-2 self-end pb-2 text-sm">
              <input type="checkbox" checked={form.isActive} onChange={(e) => setForm({ ...form, isActive: e.target.checked })} />
              Active
            </label>
            <Field label="Description" className="sm:col-span-4">
              {(fid) => <Input id={fid} value={form.description} onChange={(e) => setForm({ ...form, description: e.target.value })} />}
            </Field>
            <Field label="Source accounts" hint="Hold Ctrl or Cmd to choose several" className="sm:col-span-2">
              {(fid) => (
                <select
                  id={fid}
                  multiple
                  className="h-40 w-full rounded-md border border-slate-300 px-2 py-1 text-sm"
                  value={form.sourceAccountIds}
                  onChange={(e) => setForm({ ...form, sourceAccountIds: Array.from(e.target.selectedOptions, (o) => o.value) })}
                >
                  {expense.map((a) => (
                    <option key={a.id} value={a.id}>
                      {a.code} {a.name}
                    </option>
                  ))}
                </select>
              )}
            </Field>
            <div className="space-y-4 sm:col-span-2">
              <Field label="Pool" hint="Leave blank to take costs not yet tagged with the target type">
                {() => <DimensionSelect type="CostCentre" label="Source cost centre" value={form.sourceCostCentreId} onChange={(v) => setForm({ ...form, sourceCostCentreId: v })} emptyLabel="Untagged costs" />}
              </Field>
              <Field label="Allocate to">
                {(fid) => (
                  <Select id={fid} value={form.targetType} onChange={(e) => {
                    setForm({ ...form, targetType: e.target.value as DimensionType });
                    setTargets([{ dimensionId: "", percent: "" }]);
                  }}>
                    {dimensionTypes.map((t) => (
                      <option key={t.type} value={t.type}>
                        {t.label}s
                      </option>
                    ))}
                  </Select>
                )}
              </Field>
              <Field label="Basis">
                {(fid) => (
                  <Select id={fid} value={form.basis} onChange={(e) => setForm({ ...form, basis: e.target.value as AllocationBasis })}>
                    {bases.map((b) => (
                      <option key={b.basis} value={b.basis}>
                        {b.label}
                      </option>
                    ))}
                  </Select>
                )}
              </Field>
            </div>
          </div>
        </Card>
        <Card title="Targets" actions={fixed && <span className={`text-sm ${totalPercent === 100 ? "text-emerald-700" : "text-amber-700"}`}>Total {totalPercent}%</span>}>
          <div className="space-y-2">
            {targets.map((t, i) => (
              <div key={i} className="flex items-center gap-2">
                <DimensionSelect type={form.targetType} label={`Target ${i + 1}`} value={t.dimensionId} onChange={(v) => setTargets(targets.map((x, j) => (j === i ? { ...x, dimensionId: v } : x)))} emptyLabel="Choose" />
                {fixed && (
                  <Input
                    aria-label={`Percent for target ${i + 1}`}
                    className="w-24"
                    inputMode="decimal"
                    value={t.percent}
                    onChange={(e) => setTargets(targets.map((x, j) => (j === i ? { ...x, percent: e.target.value } : x)))}
                    placeholder="%"
                  />
                )}
                <Button variant="ghost" aria-label={`Remove target ${i + 1}`} disabled={targets.length === 1} onClick={() => setTargets(targets.filter((_, j) => j !== i))}>
                  ✕
                </Button>
              </div>
            ))}
          </div>
          <Button variant="secondary" className="mt-3" onClick={() => setTargets([...targets, { dimensionId: "", percent: "" }])}>
            Add target
          </Button>
        </Card>
        <ErrorMessage error={save.error} />
        <div className="flex justify-end gap-2">
          <Button variant="secondary" onClick={() => navigate(-1)}>
            Cancel
          </Button>
          <Button type="submit" busy={save.isPending}>
            Save rule
          </Button>
        </div>
      </form>
    </>
  );
}
