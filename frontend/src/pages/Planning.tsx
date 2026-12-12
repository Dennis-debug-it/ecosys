import { useMemo, useRef, useState } from "react";
import { Link, useNavigate, useParams, useSearchParams } from "react-router";
import { api, download } from "../api/client";
import { Feature, useEntitlements } from "../api/entitlements";
import {
  accountLabel,
  byId,
  useAccounts,
  useAction,
  useCompanyId,
  useCompanyPath,
  useCompanyQuery,
  useFiscalYears,
  useParties,
} from "../api/hooks";
import type { AccountType, IsoDate } from "../api/types";
import { Permission, useSession } from "../auth/session";
import { Attachments } from "../components/Attachments";
import {
  type Dimension,
  type DimensionType,
  DimensionSelect,
  dimensionLabel,
  dimensionTypes,
  type ProjectKind,
  type ProjectStatus,
  useDimensions,
} from "../components/Dimensions";
import { AccountSelect, PartySelect } from "../components/pickers";
import { Table } from "../components/Table";
import {
  AmountInput,
  Badge,
  Button,
  Card,
  ErrorMessage,
  Field,
  Input,
  PageHeader,
  QueryState,
  Select,
} from "../components/ui";
import {
  date,
  dateTime,
  humanize,
  money,
  parseAmount,
  sum,
  today,
} from "../lib/format";
import { Info } from "./Journals";

// ---------------------------------------------------------------- Dimensions

export function Dimensions() {
  const { can } = useSession();
  const [type, setType] = useState<DimensionType>("CostCentre");
  const [editing, setEditing] = useState<Dimension | "new" | null>(null);
  const list = useCompanyQuery<Dimension[]>("dimensions", "/dimensions", {
    includeInactive: true,
  });
  const manage = can(Permission.DimensionsManage);
  const rows = (list.data ?? []).filter((d) => d.type === type);
  const all = byId(list.data);
  const customers = byId(useParties("Receivables").data);

  return (
    <>
      <PageHeader
        title="Dimensions"
        description="Cost centres, departments and projects tag journal, invoice, bill and cashbook lines, for reports and budgets. A child rolls up into its parent."
        actions={
          manage && (
            <Button onClick={() => setEditing("new")}>
              New{" "}
              {dimensionTypes.find((t) => t.type === type)?.label.toLowerCase()}
            </Button>
          )
        }
      />
      <div className="mb-3 flex gap-1">
        {dimensionTypes.map((t) => (
          <Button
            key={t.type}
            variant={type === t.type ? "primary" : "secondary"}
            onClick={() => setType(t.type)}
          >
            {t.label}s
          </Button>
        ))}
      </div>
      {editing && (
        <DimensionEditor
          key={editing === "new" ? `new-${type}` : editing.id}
          type={type}
          dimension={editing === "new" ? null : editing}
          siblings={rows}
          onDone={() => setEditing(null)}
        />
      )}
      <QueryState query={list}>
        {() => (
          <Table
            rows={rows}
            rowKey={(d) => d.id}
            onRowClick={manage ? (d) => setEditing(d) : undefined}
            empty="None yet."
            columns={[
              { header: "Code", cell: (d) => d.code },
              { header: "Name", cell: (d) => d.name },
              {
                header: "Parent",
                cell: (d) =>
                  d.parentId ? `${all.get(d.parentId)?.code ?? ""}` : "",
              },
              { header: "Manager", cell: (d) => d.managerUserId },
              ...(type === "Project"
                ? [
                    {
                      header: "Customer",
                      cell: (d: Dimension) =>
                        d.customerId ? customers.get(d.customerId)?.name : "",
                    },
                    {
                      header: "Dates",
                      cell: (d: Dimension) =>
                        d.startDate
                          ? `${date(d.startDate)} – ${date(d.endDate)}`
                          : "",
                    },
                    {
                      header: "Contract",
                      align: "right" as const,
                      cell: (d: Dimension) =>
                        d.contractValue ? money(d.contractValue) : "",
                    },
                    {
                      header: "Kind",
                      cell: (d: Dimension) =>
                        d.projectKind ? humanize(d.projectKind) : "",
                    },
                    {
                      header: "Project status",
                      cell: (d: Dimension) =>
                        d.projectStatus ? humanize(d.projectStatus) : "",
                    },
                  ]
                : []),
              {
                header: "Status",
                cell: (d) =>
                  d.isActive ? (
                    <Badge tone="green">Active</Badge>
                  ) : (
                    <Badge>Inactive</Badge>
                  ),
              },
            ]}
          />
        )}
      </QueryState>
      {manage && <DimensionRules />}
    </>
  );
}

function DimensionEditor({
  type,
  dimension,
  siblings,
  onDone,
}: {
  type: DimensionType;
  dimension: Dimension | null;
  siblings: Dimension[];
  onDone: () => void;
}) {
  const path = useCompanyPath();
  const [form, setForm] = useState({
    code: dimension?.code ?? "",
    name: dimension?.name ?? "",
    parentId: dimension?.parentId ?? "",
    managerUserId: dimension?.managerUserId ?? "",
    isActive: dimension?.isActive ?? true,
    customerId: dimension?.customerId ?? "",
    startDate: dimension?.startDate ?? "",
    endDate: dimension?.endDate ?? "",
    contractValue: dimension?.contractValue
      ? String(dimension.contractValue)
      : "",
    projectStatus: (dimension?.projectStatus ?? "Active") as ProjectStatus,
    projectKind: (dimension?.projectKind ?? "Project") as ProjectKind,
    estimatedTotalCost: dimension?.estimatedTotalCost
      ? String(dimension.estimatedTotalCost)
      : "",
  });
  const save = useAction(async () => {
    const common = {
      name: form.name,
      parentId: form.parentId || null,
      managerUserId: form.managerUserId || null,
      isActive: form.isActive,
    };
    const saved = dimension
      ? await api.put<Dimension>(path(`/dimensions/${dimension.id}`), common)
      : await api.post<Dimension>(path("/dimensions"), {
          ...common,
          type,
          code: form.code,
        });
    if (type === "Project")
      await api.put<Dimension>(path(`/dimensions/${saved.id}/project`), {
        customerId: form.customerId || null,
        startDate: form.startDate || null,
        endDate: form.endDate || null,
        contractValue: form.contractValue
          ? parseAmount(form.contractValue)
          : null,
        status: form.projectStatus,
        kind: form.projectKind,
        estimatedTotalCost: form.estimatedTotalCost
          ? parseAmount(form.estimatedTotalCost)
          : null,
      });
    return saved;
  }, onDone);

  return (
    <Card title={dimension ? `Edit ${dimension.code}` : "New"} className="mb-4">
      <form
        className="grid gap-4 sm:grid-cols-4"
        onSubmit={(e) => {
          e.preventDefault();
          save.mutate();
        }}
      >
        <Field label="Code">
          {(id) => (
            <Input
              id={id}
              value={form.code}
              onChange={(e) => setForm({ ...form, code: e.target.value })}
              disabled={!!dimension}
              required
            />
          )}
        </Field>
        <Field label="Name">
          {(id) => (
            <Input
              id={id}
              value={form.name}
              onChange={(e) => setForm({ ...form, name: e.target.value })}
              required
            />
          )}
        </Field>
        <Field label="Parent">
          {(id) => (
            <Select
              id={id}
              value={form.parentId}
              onChange={(e) => setForm({ ...form, parentId: e.target.value })}
            >
              <option value="">None</option>
              {siblings
                .filter((s) => s.id !== dimension?.id)
                .map((s) => (
                  <option key={s.id} value={s.id}>
                    {s.code} {s.name}
                  </option>
                ))}
            </Select>
          )}
        </Field>
        <Field label="Manager (user id)">
          {(id) => (
            <Input
              id={id}
              value={form.managerUserId}
              onChange={(e) =>
                setForm({ ...form, managerUserId: e.target.value })
              }
            />
          )}
        </Field>
        {type === "Project" && (
          <>
            <Field label="Customer">
              {(id) => (
                <PartySelect
                  id={id}
                  ledger="Receivables"
                  value={form.customerId}
                  onChange={(v) => setForm({ ...form, customerId: v })}
                />
              )}
            </Field>
            <Field label="Start">
              {(id) => (
                <Input
                  id={id}
                  type="date"
                  value={form.startDate}
                  onChange={(e) =>
                    setForm({ ...form, startDate: e.target.value })
                  }
                />
              )}
            </Field>
            <Field label="End">
              {(id) => (
                <Input
                  id={id}
                  type="date"
                  value={form.endDate}
                  onChange={(e) =>
                    setForm({ ...form, endDate: e.target.value })
                  }
                />
              )}
            </Field>
            <Field label="Kind">
              {(id) => (
                <Select
                  id={id}
                  value={form.projectKind}
                  onChange={(e) =>
                    setForm({
                      ...form,
                      projectKind: e.target.value as ProjectKind,
                    })
                  }
                >
                  <option value="Project">Project</option>
                  <option value="Contract">Customer contract</option>
                  <option value="WorkOrder">Work order</option>
                </Select>
              )}
            </Field>
            <Field label="Contract value">
              {(id) => (
                <AmountInput
                  id={id}
                  value={form.contractValue}
                  onChange={(e) =>
                    setForm({ ...form, contractValue: e.target.value })
                  }
                />
              )}
            </Field>
            {form.projectKind === "Contract" && (
              <Field
                label="Estimated total cost"
                hint="Measures progress for revenue over time"
              >
                {(id) => (
                  <AmountInput
                    id={id}
                    value={form.estimatedTotalCost}
                    onChange={(e) =>
                      setForm({ ...form, estimatedTotalCost: e.target.value })
                    }
                  />
                )}
              </Field>
            )}
            <Field label="Project status">
              {(id) => (
                <Select
                  id={id}
                  value={form.projectStatus}
                  onChange={(e) =>
                    setForm({
                      ...form,
                      projectStatus: e.target.value as ProjectStatus,
                    })
                  }
                >
                  {(
                    [
                      "Planned",
                      "Active",
                      "Completed",
                      "Closed",
                    ] as ProjectStatus[]
                  ).map((s) => (
                    <option key={s}>{s}</option>
                  ))}
                </Select>
              )}
            </Field>
          </>
        )}
        <label className="flex items-center gap-2 self-end pb-2 text-sm">
          <input
            type="checkbox"
            checked={form.isActive}
            onChange={(e) => setForm({ ...form, isActive: e.target.checked })}
          />
          Active
        </label>
        <div className="flex items-center justify-end gap-2 sm:col-span-4">
          <ErrorMessage error={save.error} />
          <Button variant="secondary" onClick={onDone}>
            Cancel
          </Button>
          <Button type="submit" busy={save.isPending}>
            Save
          </Button>
        </div>
      </form>
    </Card>
  );
}

function DimensionRules() {
  const path = useCompanyPath();
  const accounts = byId(useAccounts().data);
  const rules = useCompanyQuery<{ accountId: string; type: DimensionType }[]>(
    "dimension-rules",
    "/dimensions/rules",
  );
  const [form, setForm] = useState<{
    accountId: string;
    required: DimensionType[];
  }>({ accountId: "", required: [] });
  const save = useAction(
    () => api.put(path("/dimensions/rules"), form),
    () => setForm({ accountId: "", required: [] }),
  );
  const grouped = new Map<string, DimensionType[]>();
  for (const r of rules.data ?? [])
    grouped.set(r.accountId, [...(grouped.get(r.accountId) ?? []), r.type]);

  return (
    <Card title="Required dimensions" className="mt-6">
      <p className="mb-3 text-sm text-slate-600">
        Postings to these accounts are refused without the dimensions listed,
        from every source.
      </p>
      <ul className="mb-4 space-y-1 text-sm">
        {[...grouped].map(([accountId, types]) => (
          <li key={accountId} className="flex items-center justify-between">
            <span>
              {accountLabel(accounts.get(accountId))}:{" "}
              {types
                .map((t) => dimensionTypes.find((d) => d.type === t)?.label)
                .join(", ")}
            </span>
            <Button
              variant="ghost"
              onClick={() => setForm({ accountId, required: types })}
            >
              Change
            </Button>
          </li>
        ))}
        {grouped.size === 0 && <li className="text-slate-500">No rules.</li>}
      </ul>
      <form
        className="flex flex-wrap items-end gap-4"
        onSubmit={(e) => {
          e.preventDefault();
          save.mutate();
        }}
      >
        <Field label="Account" className="w-80">
          {(id) => (
            <AccountSelect
              id={id}
              value={form.accountId}
              onChange={(v) =>
                setForm({ accountId: v, required: grouped.get(v) ?? [] })
              }
              required
            />
          )}
        </Field>
        {dimensionTypes.map((t) => (
          <label
            key={t.type}
            className="flex items-center gap-1.5 pb-2 text-sm"
          >
            <input
              type="checkbox"
              checked={form.required.includes(t.type)}
              onChange={(e) =>
                setForm({
                  ...form,
                  required: e.target.checked
                    ? [...form.required, t.type]
                    : form.required.filter((x) => x !== t.type),
                })
              }
            />
            {t.label}
          </label>
        ))}
        <Button type="submit" busy={save.isPending}>
          Save rule
        </Button>
        <ErrorMessage error={save.error} />
      </form>
    </Card>
  );
}

// ---------------------------------------------------------------- Budgets

type BudgetKind = "Budget" | "Forecast";
type BudgetStatus = "Draft" | "Submitted" | "Approved" | "Superseded";

interface BudgetLine {
  accountId: string;
  amounts: number[];
  branchId: string | null;
  costCentreId: string | null;
  departmentId: string | null;
  projectId: string | null;
}

interface Budget {
  id: string;
  fiscalYearId: string;
  kind: BudgetKind;
  name: string;
  revision: number;
  revisionOf: string | null;
  periodCount: number;
  notes: string | null;
  status: BudgetStatus;
  actualsThrough: IsoDate | null;
  income: number;
  expenses: number;
  lines: BudgetLine[] | null;
  createdBy: string;
  createdAt: string;
  submittedBy: string | null;
  submittedAt: string | null;
  approvedBy: string | null;
  approvedAt: string | null;
  returnReason: string | null;
  supersededAt: string | null;
}

const budgetTones: Record<BudgetStatus, "gray" | "amber" | "green" | "blue"> = {
  Draft: "gray",
  Submitted: "amber",
  Approved: "green",
  Superseded: "blue",
};

export function Budgets() {
  const companyId = useCompanyId();
  const navigate = useNavigate();
  const { can } = useSession();
  const years = useFiscalYears();
  const [yearId, setYearId] = useState("");
  const list = useCompanyQuery<Budget[]>("budgets", "/budgets", {
    fiscalYearId: yearId || undefined,
  });
  const yearMap = byId(years.data);

  return (
    <>
      <PageHeader
        title="Budgets and forecasts"
        description="By account and period, optionally by branch and dimension. Approved versions are read-only; a change is a new revision."
        actions={
          <>
            <Select
              aria-label="Fiscal year"
              className="w-40"
              value={yearId}
              onChange={(e) => setYearId(e.target.value)}
            >
              <option value="">All years</option>
              {(years.data ?? []).map((y) => (
                <option key={y.id} value={y.id}>
                  {y.name}
                </option>
              ))}
            </Select>
            {can(Permission.BudgetsManage) && (
              <Button onClick={() => navigate(`/c/${companyId}/budgets/new`)}>
                New budget or forecast
              </Button>
            )}
          </>
        }
      />
      <QueryState query={list}>
        {(items) => (
          <Table
            rows={items}
            rowKey={(b) => b.id}
            onRowClick={(b) => navigate(`/c/${companyId}/budgets/${b.id}`)}
            empty="No budgets yet."
            columns={[
              { header: "Name", cell: (b) => b.name },
              { header: "Kind", cell: (b) => b.kind },
              {
                header: "Year",
                cell: (b) => yearMap.get(b.fiscalYearId)?.name,
              },
              { header: "Revision", align: "right", cell: (b) => b.revision },
              {
                header: "Income",
                align: "right",
                cell: (b) => money(b.income),
              },
              {
                header: "Expenses",
                align: "right",
                cell: (b) => money(b.expenses),
              },
              {
                header: "Profit",
                align: "right",
                cell: (b) => money(b.income - b.expenses),
              },
              {
                header: "Status",
                cell: (b) => (
                  <Badge tone={budgetTones[b.status]}>{b.status}</Badge>
                ),
              },
            ]}
          />
        )}
      </QueryState>
    </>
  );
}

export function BudgetForm() {
  const path = useCompanyPath();
  const companyId = useCompanyId();
  const navigate = useNavigate();
  const years = useFiscalYears();
  const [form, setForm] = useState({
    fiscalYearId: "",
    kind: "Budget" as BudgetKind,
    name: "",
    notes: "",
    seedFromFiscalYearId: "",
    growthPercent: "0",
  });
  const save = useAction(
    () =>
      api.post<Budget>(path("/budgets"), {
        fiscalYearId: form.fiscalYearId,
        kind: form.kind,
        name: form.name,
        notes: form.notes || null,
        seedFromFiscalYearId: form.seedFromFiscalYearId || null,
        growthPercent: parseAmount(form.growthPercent) || 0,
      }),
    (b) => navigate(`/c/${companyId}/budgets/${b.id}`),
  );
  return (
    <>
      <PageHeader
        title="New budget or forecast"
        description="Start empty, or from a year's actual results with a growth percentage. Then enter or import the amounts."
      />
      <Card>
        <form
          className="grid gap-4 sm:grid-cols-3"
          onSubmit={(e) => {
            e.preventDefault();
            save.mutate();
          }}
        >
          <Field label="Fiscal year">
            {(id) => (
              <Select
                id={id}
                value={form.fiscalYearId}
                onChange={(e) =>
                  setForm({ ...form, fiscalYearId: e.target.value })
                }
                required
              >
                <option value="">Choose</option>
                {(years.data ?? []).map((y) => (
                  <option key={y.id} value={y.id}>
                    {y.name}
                  </option>
                ))}
              </Select>
            )}
          </Field>
          <Field label="Kind">
            {(id) => (
              <Select
                id={id}
                value={form.kind}
                onChange={(e) =>
                  setForm({ ...form, kind: e.target.value as BudgetKind })
                }
              >
                <option>Budget</option>
                <option>Forecast</option>
              </Select>
            )}
          </Field>
          <Field label="Name">
            {(id) => (
              <Input
                id={id}
                value={form.name}
                placeholder="Operating budget"
                onChange={(e) => setForm({ ...form, name: e.target.value })}
                required
              />
            )}
          </Field>
          <Field label="Start from actuals of">
            {(id) => (
              <Select
                id={id}
                value={form.seedFromFiscalYearId}
                onChange={(e) =>
                  setForm({ ...form, seedFromFiscalYearId: e.target.value })
                }
              >
                <option value="">Nothing (start empty)</option>
                {(years.data ?? []).map((y) => (
                  <option key={y.id} value={y.id}>
                    {y.name}
                  </option>
                ))}
              </Select>
            )}
          </Field>
          <Field label="Growth %">
            {(id) => (
              <AmountInput
                id={id}
                value={form.growthPercent}
                onChange={(e) =>
                  setForm({ ...form, growthPercent: e.target.value })
                }
                disabled={!form.seedFromFiscalYearId}
              />
            )}
          </Field>
          <Field label="Notes">
            {(id) => (
              <Input
                id={id}
                value={form.notes}
                onChange={(e) => setForm({ ...form, notes: e.target.value })}
              />
            )}
          </Field>
          <div className="flex items-center justify-end gap-2 sm:col-span-3">
            <ErrorMessage error={save.error} />
            <Button variant="secondary" onClick={() => navigate(-1)}>
              Cancel
            </Button>
            <Button type="submit" busy={save.isPending}>
              Create
            </Button>
          </div>
        </form>
      </Card>
    </>
  );
}

interface GridLine {
  key: string;
  accountId: string;
  costCentreId: string;
  departmentId: string;
  projectId: string;
  amounts: string[];
}

let gridKey = 0;
const toGrid = (l: BudgetLine): GridLine => ({
  key: String(gridKey++),
  accountId: l.accountId,
  costCentreId: l.costCentreId ?? "",
  departmentId: l.departmentId ?? "",
  projectId: l.projectId ?? "",
  amounts: l.amounts.map((a) => (a ? String(a) : "")),
});

/** Spreads an annual amount evenly; the rounding goes to the last period, as the API does. */
export function spread(annual: number, periods: number): number[] {
  const each = Math.trunc((annual / periods) * 100) / 100;
  const amounts = Array.from({ length: periods }, () => each);
  amounts[periods - 1] =
    Math.round((annual - each * (periods - 1)) * 100) / 100;
  return amounts;
}

export function BudgetDetail() {
  const { id } = useParams();
  const companyId = useCompanyId();
  const budget = useCompanyQuery<Budget>("budget", `/budgets/${id}`);
  return (
    <QueryState query={budget}>
      {(b) => (
        <BudgetView
          key={`${b.id}-${b.status}-${b.revision}`}
          budget={b}
          companyId={companyId}
        />
      )}
    </QueryState>
  );
}

function BudgetView({
  budget: b,
  companyId,
}: {
  budget: Budget;
  companyId: string;
}) {
  const path = useCompanyPath();
  const navigate = useNavigate();
  const { can, session } = useSession();
  const accounts = useAccounts();
  const dims = useDimensions();
  const years = useFiscalYears();
  const file = useRef<HTMLInputElement>(null);
  const year = years.data?.find((y) => y.id === b.fiscalYearId);
  const editable = b.status === "Draft" && can(Permission.BudgetsManage);
  const [lines, setLines] = useState<GridLine[]>(() =>
    (b.lines ?? []).map(toGrid),
  );
  const [dirty, setDirty] = useState(false);
  const [returning, setReturning] = useState<string | null>(null);
  const [actualsThrough, setActualsThrough] = useState(today());
  const accountMap = byId(accounts.data);
  const plAccounts = (t?: AccountType) => t === "Revenue" || t === "Expense";
  const showDims = dimensionTypes.filter((t) =>
    (dims.data ?? []).some((d) => d.type === t.type),
  );

  const save = useAction(
    () =>
      api.put<Budget>(path(`/budgets/${b.id}`), {
        name: b.name,
        notes: b.notes,
        lines: lines
          .filter((l) => l.accountId)
          .map((l) => ({
            accountId: l.accountId,
            amounts: l.amounts.map((a) => parseAmount(a) || 0),
            costCentreId: l.costCentreId || null,
            departmentId: l.departmentId || null,
            projectId: l.projectId || null,
          })),
      }),
    () => setDirty(false),
  );
  const act = useAction(
    (action: string) => api.post<Budget>(path(`/budgets/${b.id}/${action}`)),
    (r) => r.id !== b.id && navigate(`/c/${companyId}/budgets/${r.id}`),
  );
  const doReturn = useAction(
    () =>
      api.post<Budget>(path(`/budgets/${b.id}/return`), { reason: returning }),
    () => setReturning(null),
  );
  const roll = useAction(
    () =>
      api.post<Budget>(path(`/budgets/${b.id}/roll-forward`), {
        actualsThrough,
      }),
    (r) => navigate(`/c/${companyId}/budgets/${r.id}`),
  );
  const remove = useAction(
    () => api.delete(path(`/budgets/${b.id}`)),
    () => navigate(`/c/${companyId}/budgets`),
  );
  const importCsv = useAction((f: File) =>
    api.upload<Budget>(path(`/budgets/${b.id}/import`), f),
  );

  const update = (key: string, patch: Partial<GridLine>) => {
    setLines(lines.map((l) => (l.key === key ? { ...l, ...patch } : l)));
    setDirty(true);
  };
  const totalOf = (l: GridLine) =>
    sum(l.amounts.map((a) => parseAmount(a) || 0));
  const periodTotals = useMemo(
    () =>
      Array.from({ length: b.periodCount }, (_, i) =>
        sum(
          lines.map((l) => {
            const v = parseAmount(l.amounts[i] ?? "") || 0;
            return accountMap.get(l.accountId)?.type === "Revenue" ? v : -v;
          }),
        ),
      ),
    [lines, b.periodCount, accountMap],
  );
  const mine =
    b.createdBy.toLowerCase() === session?.userId.toLowerCase() ||
    b.submittedBy?.toLowerCase() === session?.userId.toLowerCase();

  return (
    <>
      <PageHeader
        title={`${b.name} (revision ${b.revision})`}
        description={`${b.kind} for ${year?.name ?? ""}. Amounts are positive in each account's normal direction.`}
        actions={
          <>
            {editable && (
              <>
                <Button
                  variant="danger"
                  busy={remove.isPending}
                  onClick={() => remove.mutate()}
                >
                  Delete
                </Button>
                <Button
                  variant="secondary"
                  onClick={() =>
                    void download(
                      path("/budgets/template.csv"),
                      { periods: b.periodCount },
                      "budget-template.csv",
                    )
                  }
                >
                  CSV template
                </Button>
                <Button
                  variant="secondary"
                  onClick={() =>
                    void download(
                      path("/budgets/template.xlsx"),
                      { periods: b.periodCount },
                      "budget-template.xlsx",
                    )
                  }
                >
                  Excel template
                </Button>
                <input
                  ref={file}
                  type="file"
                  accept=".csv,text/csv,.xlsx,application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"
                  className="hidden"
                  aria-label="Import lines from a file"
                  onChange={(e) => {
                    const f = e.target.files?.[0];
                    if (f) importCsv.mutate(f);
                    e.target.value = "";
                  }}
                />
                <Button
                  variant="secondary"
                  busy={importCsv.isPending}
                  onClick={() => file.current?.click()}
                >
                  Import CSV or Excel
                </Button>
                <Button
                  variant="secondary"
                  busy={save.isPending}
                  disabled={!dirty}
                  onClick={() => save.mutate()}
                >
                  Save
                </Button>
                <Button
                  busy={act.isPending}
                  disabled={dirty}
                  onClick={() => act.mutate("submit")}
                >
                  Submit for approval
                </Button>
              </>
            )}
            {b.status === "Submitted" && can(Permission.BudgetsApprove) && (
              <>
                <Button variant="secondary" onClick={() => setReturning("")}>
                  Return…
                </Button>
                <Button
                  busy={act.isPending}
                  onClick={() => act.mutate("approve")}
                  title={
                    mine
                      ? "You prepared or submitted this; another person must approve it."
                      : undefined
                  }
                >
                  Approve
                </Button>
              </>
            )}
            {b.status === "Approved" && can(Permission.BudgetsManage) && (
              <Button
                variant="secondary"
                busy={act.isPending}
                onClick={() => act.mutate("revise")}
              >
                New revision
              </Button>
            )}
            {b.status === "Approved" && (
              <Button
                variant="secondary"
                onClick={() =>
                  navigate(
                    `/c/${companyId}/reports/${b.kind === "Budget" ? "budget-vs-actual" : "rolling-forecast"}?id=${b.id}`,
                  )
                }
              >
                {b.kind === "Budget" ? "Compare with actual" : "View outlook"}
              </Button>
            )}
          </>
        }
      />
      <ErrorMessage
        error={
          save.error ??
          act.error ??
          doReturn.error ??
          remove.error ??
          importCsv.error ??
          roll.error
        }
      />
      {b.returnReason && b.status === "Draft" && (
        <p className="mb-3 rounded-md bg-amber-50 px-3 py-2 text-sm text-amber-900 ring-1 ring-amber-200">
          Returned: {b.returnReason}
        </p>
      )}
      {returning !== null && (
        <Card title="Return to the preparer" className="mb-4">
          <form
            className="flex gap-2"
            onSubmit={(e) => {
              e.preventDefault();
              doReturn.mutate();
            }}
          >
            <Input
              aria-label="Reason"
              className="flex-1"
              value={returning}
              onChange={(e) => setReturning(e.target.value)}
              required
            />
            <Button type="submit" busy={doReturn.isPending}>
              Return
            </Button>
          </form>
        </Card>
      )}
      <dl className="mb-4 grid grid-cols-2 gap-4 text-sm sm:grid-cols-5">
        <Info
          label="Status"
          value={<Badge tone={budgetTones[b.status]}>{b.status}</Badge>}
        />
        <Info label="Income" value={money(b.income)} />
        <Info label="Expenses" value={money(b.expenses)} />
        <Info label="Profit" value={money(b.income - b.expenses)} />
        <Info
          label="Prepared by"
          value={`${b.createdBy}, ${dateTime(b.createdAt)}`}
        />
        {b.approvedBy && (
          <Info
            label="Approved by"
            value={`${b.approvedBy}, ${dateTime(b.approvedAt)}`}
          />
        )}
        {b.actualsThrough && (
          <Info label="Actuals through" value={date(b.actualsThrough)} />
        )}
        {b.notes && <Info label="Notes" value={b.notes} />}
      </dl>
      {b.kind === "Forecast" && editable && (
        <Card title="Roll forward" className="mb-4">
          <div className="flex flex-wrap items-end gap-3">
            <p className="text-sm text-slate-600">
              Creates a revision whose periods ended by this date hold actual
              results.
            </p>
            <Field label="Actuals through">
              {(id) => (
                <Input
                  id={id}
                  type="date"
                  value={actualsThrough}
                  onChange={(e) => setActualsThrough(e.target.value)}
                />
              )}
            </Field>
            <Button
              variant="secondary"
              busy={roll.isPending}
              onClick={() => roll.mutate()}
            >
              Roll forward
            </Button>
          </div>
        </Card>
      )}
      <div className="overflow-x-auto rounded-lg bg-white shadow-sm ring-1 ring-slate-200">
        <table className="min-w-full text-sm">
          <thead className="bg-slate-50 text-xs text-slate-600">
            <tr>
              <th className="sticky left-0 z-10 min-w-64 bg-slate-50 px-2 py-2 text-left font-medium">
                Account
              </th>
              {showDims.map((t) => (
                <th
                  key={t.type}
                  className="min-w-32 px-2 py-2 text-left font-medium"
                >
                  {t.label}
                </th>
              ))}
              {Array.from({ length: b.periodCount }, (_, i) => (
                <th
                  key={i}
                  className="min-w-24 px-2 py-2 text-right font-medium"
                >
                  {year?.periods[i]?.name ?? `P${i + 1}`}
                </th>
              ))}
              <th className="min-w-28 px-2 py-2 text-right font-medium">
                Year
              </th>
              {editable && <th />}
            </tr>
          </thead>
          <tbody className="divide-y divide-slate-100">
            {lines.map((l) => (
              <tr key={l.key}>
                <td className="sticky left-0 z-10 bg-white px-2 py-1">
                  {editable ? (
                    <AccountSelect
                      aria-label="Account"
                      value={l.accountId}
                      onChange={(v) => update(l.key, { accountId: v })}
                      filter={(a) => plAccounts(a.type)}
                    />
                  ) : (
                    accountLabel(accountMap.get(l.accountId))
                  )}
                </td>
                {showDims.map((t) => (
                  <td key={t.type} className="px-2 py-1">
                    {editable ? (
                      <DimensionSelect
                        type={t.type}
                        label={t.label}
                        value={l[t.key]}
                        onChange={(v) => update(l.key, { [t.key]: v })}
                      />
                    ) : (
                      dimensionLabel(dims.data, l[t.key])
                    )}
                  </td>
                ))}
                {l.amounts.map((a, i) => (
                  <td key={i} className="px-1 py-1 text-right tabular-nums">
                    {editable ? (
                      <AmountInput
                        aria-label={`Period ${i + 1}`}
                        value={a}
                        onChange={(e) =>
                          update(l.key, {
                            amounts: l.amounts.map((x, j) =>
                              j === i ? e.target.value : x,
                            ),
                          })
                        }
                      />
                    ) : (
                      money(parseAmount(a) || 0, 0)
                    )}
                  </td>
                ))}
                <td className="px-2 py-1 text-right font-medium tabular-nums">
                  {editable ? (
                    <AmountInput
                      aria-label="Year total, spread evenly"
                      title="Type an annual amount to spread it evenly"
                      defaultValue={money(totalOf(l))}
                      key={totalOf(l)}
                      onBlur={(e) => {
                        const annual = parseAmount(e.target.value);
                        if (!Number.isNaN(annual) && annual !== totalOf(l))
                          update(l.key, {
                            amounts: spread(annual, b.periodCount).map(String),
                          });
                      }}
                    />
                  ) : (
                    money(totalOf(l), 0)
                  )}
                </td>
                {editable && (
                  <td className="px-1">
                    <button
                      type="button"
                      aria-label="Remove line"
                      className="rounded p-1 text-slate-400 hover:text-red-600"
                      onClick={() => (
                        setLines(lines.filter((x) => x.key !== l.key)),
                        setDirty(true)
                      )}
                    >
                      ✕
                    </button>
                  </td>
                )}
              </tr>
            ))}
          </tbody>
          <tfoot className="border-t-2 border-slate-300 bg-slate-50 font-semibold tabular-nums">
            <tr>
              <td className="sticky left-0 bg-slate-50 px-2 py-2">Profit</td>
              {showDims.map((t) => (
                <td key={t.type} />
              ))}
              {periodTotals.map((t, i) => (
                <td key={i} className="px-2 py-2 text-right">
                  {money(t, 0)}
                </td>
              ))}
              <td className="px-2 py-2 text-right">
                {money(sum(periodTotals), 0)}
              </td>
              {editable && <td />}
            </tr>
          </tfoot>
        </table>
        {editable && (
          <div className="border-t border-slate-100 px-2 py-2">
            <Button
              variant="ghost"
              onClick={() => {
                setLines([
                  ...lines,
                  {
                    key: String(gridKey++),
                    accountId: "",
                    costCentreId: "",
                    departmentId: "",
                    projectId: "",
                    amounts: Array.from({ length: b.periodCount }, () => ""),
                  },
                ]);
                setDirty(true);
              }}
            >
              + Add line
            </Button>
          </div>
        )}
      </div>
      <div className="mt-6">
        <Attachments
          entityType="budgets"
          entityId={b.id}
          title="Supporting workings"
        />
      </div>
    </>
  );
}

// ---------------------------------------------------------------- Reports

interface PeriodHeading {
  number: number;
  name: string;
  startDate: IsoDate;
  endDate: IsoDate;
}

interface BvaRow {
  accountId: string;
  code: string;
  name: string;
  type: AccountType;
  budget: number[];
  actual: number[];
  budgetTotal: number;
  actualTotal: number;
  variance: number;
  variancePercent: number | null;
  favourable: boolean;
}

interface BvaTotals {
  budget: number;
  actual: number;
  variance: number;
  favourable: boolean;
}

interface BudgetVsActual {
  budgetName: string;
  revision: number;
  currency: string;
  periods: PeriodHeading[];
  throughPeriod: number;
  income: BvaRow[];
  expenses: BvaRow[];
  totalIncome: BvaTotals;
  totalExpenses: BvaTotals;
  netProfit: BvaTotals;
}

function useApprovedBudgets(kind: BudgetKind) {
  return useCompanyQuery<Budget[]>("budgets", "/budgets", { kind });
}

function Variance({
  value,
  favourable,
  percent,
}: {
  value: number;
  favourable: boolean;
  percent?: number | null;
}) {
  return (
    <span
      className={
        value === 0 ? "" : favourable ? "text-emerald-700" : "text-red-700"
      }
    >
      {money(value)}
      {percent !== undefined && percent !== null && (
        <span className="ml-1 text-xs">({percent.toFixed(1)}%)</span>
      )}
    </span>
  );
}

export function BudgetVsActualPage() {
  const companyId = useCompanyId();
  const { has } = useEntitlements();
  const [params] = useSearchParams();
  const budgets = useApprovedBudgets("Budget");
  const [budgetId, setBudgetId] = useState(params.get("id") ?? "");
  const [through, setThrough] = useState("");
  const [filter, setFilter] = useState({
    costCentreId: "",
    departmentId: "",
    projectId: "",
  });
  const dims = useDimensions();
  const selectable = (budgets.data ?? []).filter(
    (b) => b.status === "Approved" || b.id === budgetId,
  );
  const chosen = budgetId || selectable[0]?.id || "";
  const report = useCompanyQuery<BudgetVsActual>(
    "budget-vs-actual",
    "/reports/budget-vs-actual",
    { budgetId: chosen, throughPeriod: through || undefined, ...filter },
    !!chosen,
  );

  // Year to date: from the first period to the period reported through.
  const range = report.data && {
    from: report.data.periods[0]?.startDate,
    to: report.data.periods[report.data.throughPeriod - 1]?.endDate,
  };
  const comments = useCompanyQuery<{ accountId: string }[]>(
    "variance-comments",
    "/variance-comments",
    { from: range?.from, to: range?.to },
    has(Feature.VarianceAnalysis) && !!range?.from,
  );
  const commentCounts = new Map<string, number>();
  for (const c of comments.data ?? [])
    commentCounts.set(c.accountId, (commentCounts.get(c.accountId) ?? 0) + 1);
  const explain = (accountId: string) =>
    has(Feature.VarianceAnalysis) && range?.from
      ? `/c/${companyId}/reports/variance?${new URLSearchParams({ accountId, from: range.from, to: range.to!, ...Object.fromEntries(Object.entries(filter).filter(([, v]) => v)) })}`
      : null;

  const rows = (title: string, data: BvaRow[], total: BvaTotals) => (
    <>
      <tr className="bg-slate-50">
        <td colSpan={6} className="px-3 py-1.5 font-semibold">
          {title}
        </td>
      </tr>
      {data.map((r) => (
        <tr key={r.accountId}>
          <td className="px-3 py-1">
            {explain(r.accountId) ? (
              <Link
                className="text-brand-700 hover:underline"
                to={explain(r.accountId)!}
                title="Explain this variance"
              >
                {r.code} {r.name}
              </Link>
            ) : (
              `${r.code} ${r.name}`
            )}
            {(commentCounts.get(r.accountId) ?? 0) > 0 && (
              <span
                className="ml-2 text-xs text-slate-500"
                title="Explanations recorded"
              >
                ({commentCounts.get(r.accountId)} note
                {commentCounts.get(r.accountId) === 1 ? "" : "s"})
              </span>
            )}
          </td>
          <td className="px-3 py-1 text-right tabular-nums">
            {money(r.budgetTotal)}
          </td>
          <td className="px-3 py-1 text-right tabular-nums">
            {money(r.actualTotal)}
          </td>
          <td className="px-3 py-1 text-right tabular-nums">
            <Variance
              value={r.variance}
              favourable={r.favourable}
              percent={r.variancePercent}
            />
          </td>
        </tr>
      ))}
      <tr className="font-medium">
        <td className="px-3 py-1">Total {title.toLowerCase()}</td>
        <td className="border-t border-slate-300 px-3 py-1 text-right tabular-nums">
          {money(total.budget)}
        </td>
        <td className="border-t border-slate-300 px-3 py-1 text-right tabular-nums">
          {money(total.actual)}
        </td>
        <td className="border-t border-slate-300 px-3 py-1 text-right tabular-nums">
          <Variance value={total.variance} favourable={total.favourable} />
        </td>
      </tr>
    </>
  );

  return (
    <>
      <PageHeader
        title="Budget vs actual"
        description="Year to date through the period chosen. Variance is actual less budget; green is favourable."
        actions={
          <>
            <Field label="Budget">
              {(id) => (
                <Select
                  id={id}
                  value={chosen}
                  onChange={(e) => setBudgetId(e.target.value)}
                >
                  {selectable.length === 0 && (
                    <option value="">No approved budget</option>
                  )}
                  {selectable.map((b) => (
                    <option key={b.id} value={b.id}>
                      {b.name} (rev {b.revision})
                    </option>
                  ))}
                </Select>
              )}
            </Field>
            <Field label="Through period">
              {(id) => (
                <Select
                  id={id}
                  value={through}
                  onChange={(e) => setThrough(e.target.value)}
                >
                  <option value="">Latest closed</option>
                  {(report.data?.periods ?? []).map((p) => (
                    <option key={p.number} value={p.number}>
                      {p.name}
                    </option>
                  ))}
                </Select>
              )}
            </Field>
            {dimensionTypes
              .filter((t) => (dims.data ?? []).some((d) => d.type === t.type))
              .map((t) => (
                <Field key={t.type} label={t.label}>
                  {() => (
                    <DimensionSelect
                      type={t.type}
                      label={t.label}
                      emptyLabel="All"
                      value={filter[t.key]}
                      onChange={(v) => setFilter({ ...filter, [t.key]: v })}
                    />
                  )}
                </Field>
              ))}
            <Button
              variant="secondary"
              onClick={() => window.print()}
              className="self-end"
            >
              Print
            </Button>
          </>
        }
      />
      {!chosen ? (
        <p className="text-sm text-slate-500">Approve a budget first.</p>
      ) : (
        <QueryState query={report}>
          {(r) => (
            <div className="max-w-4xl overflow-x-auto rounded-lg bg-white shadow-sm ring-1 ring-slate-200">
              <table className="w-full text-sm">
                <thead className="text-xs text-slate-600">
                  <tr>
                    <th className="px-3 py-2 text-left font-medium">
                      Through {r.periods[r.throughPeriod - 1]?.name} (
                      {r.currency})
                    </th>
                    <th className="px-3 py-2 text-right font-medium">Budget</th>
                    <th className="px-3 py-2 text-right font-medium">Actual</th>
                    <th className="px-3 py-2 text-right font-medium">
                      Variance
                    </th>
                  </tr>
                </thead>
                <tbody>
                  {rows("Income", r.income, r.totalIncome)}
                  {rows("Expenses", r.expenses, r.totalExpenses)}
                  <tr className="font-semibold">
                    <td className="px-3 py-2">Net profit</td>
                    <td className="border-t-2 border-double border-slate-400 px-3 py-2 text-right tabular-nums">
                      {money(r.netProfit.budget)}
                    </td>
                    <td className="border-t-2 border-double border-slate-400 px-3 py-2 text-right tabular-nums">
                      {money(r.netProfit.actual)}
                    </td>
                    <td className="border-t-2 border-double border-slate-400 px-3 py-2 text-right tabular-nums">
                      <Variance
                        value={r.netProfit.variance}
                        favourable={r.netProfit.favourable}
                      />
                    </td>
                  </tr>
                </tbody>
              </table>
            </div>
          )}
        </QueryState>
      )}
    </>
  );
}

interface RollingForecastRow {
  accountId: string;
  code: string;
  name: string;
  type: AccountType;
  amounts: number[];
  actualToDate: number;
  remainingForecast: number;
  outlook: number;
  budget: number;
  variance: number;
  favourable: boolean;
}

interface RollingForecast {
  forecastName: string;
  revision: number;
  asOf: IsoDate;
  actualPeriods: number;
  currency: string;
  periods: PeriodHeading[];
  rows: RollingForecastRow[];
  incomeOutlook: number;
  expenseOutlook: number;
  netProfitOutlook: number;
  netProfitBudget: number;
}

export function RollingForecastPage() {
  const [params] = useSearchParams();
  const forecasts = useApprovedBudgets("Forecast");
  const budgets = useApprovedBudgets("Budget");
  const [forecastId, setForecastId] = useState(params.get("id") ?? "");
  const [budgetId, setBudgetId] = useState("");
  const [asOf, setAsOf] = useState(today());
  const chosen =
    forecastId ||
    forecasts.data?.find((f) => f.status === "Approved")?.id ||
    "";
  const report = useCompanyQuery<RollingForecast>(
    "rolling-forecast",
    "/reports/rolling-forecast",
    { forecastId: chosen, asOf, budgetId: budgetId || undefined },
    !!chosen,
  );

  return (
    <>
      <PageHeader
        title="Rolling forecast"
        description="Actual results to date plus the forecast for the rest of the year, against the approved budget."
        actions={
          <>
            <Field label="Forecast">
              {(id) => (
                <Select
                  id={id}
                  value={chosen}
                  onChange={(e) => setForecastId(e.target.value)}
                >
                  {(forecasts.data ?? []).length === 0 && (
                    <option value="">No forecast</option>
                  )}
                  {(forecasts.data ?? [])
                    .filter((f) => f.status !== "Superseded")
                    .map((f) => (
                      <option key={f.id} value={f.id}>
                        {f.name} (rev {f.revision}, {f.status.toLowerCase()})
                      </option>
                    ))}
                </Select>
              )}
            </Field>
            <Field label="Compare with">
              {(id) => (
                <Select
                  id={id}
                  value={budgetId}
                  onChange={(e) => setBudgetId(e.target.value)}
                >
                  <option value="">The approved budget</option>
                  {(budgets.data ?? [])
                    .filter((b) => b.status === "Approved")
                    .map((b) => (
                      <option key={b.id} value={b.id}>
                        {b.name}
                      </option>
                    ))}
                </Select>
              )}
            </Field>
            <Field label="As at">
              {(id) => (
                <Input
                  id={id}
                  type="date"
                  value={asOf}
                  onChange={(e) => setAsOf(e.target.value)}
                />
              )}
            </Field>
          </>
        }
      />
      {!chosen ? (
        <p className="text-sm text-slate-500">Create a forecast first.</p>
      ) : (
        <QueryState query={report}>
          {(r) => (
            <>
              <div className="mb-4 grid gap-4 sm:grid-cols-4">
                <Stat label="Income outlook" value={money(r.incomeOutlook)} />
                <Stat label="Expense outlook" value={money(r.expenseOutlook)} />
                <Stat
                  label="Profit outlook"
                  value={money(r.netProfitOutlook)}
                />
                <Stat label="Profit budget" value={money(r.netProfitBudget)} />
              </div>
              <Table
                dense
                rows={r.rows}
                rowKey={(x) => x.accountId}
                columns={[
                  { header: "Account", cell: (x) => `${x.code} ${x.name}` },
                  {
                    header: `Actual (${r.actualPeriods} periods)`,
                    align: "right",
                    cell: (x) => money(x.actualToDate),
                  },
                  {
                    header: "Remaining forecast",
                    align: "right",
                    cell: (x) => money(x.remainingForecast),
                  },
                  {
                    header: "Outlook",
                    align: "right",
                    cell: (x) => money(x.outlook),
                  },
                  {
                    header: "Budget",
                    align: "right",
                    cell: (x) => money(x.budget),
                  },
                  {
                    header: "Variance",
                    align: "right",
                    cell: (x) => (
                      <Variance value={x.variance} favourable={x.favourable} />
                    ),
                  },
                ]}
              />
            </>
          )}
        </QueryState>
      )}
    </>
  );
}

function Stat({ label, value }: { label: string; value: string }) {
  return (
    <div className="rounded-lg bg-white p-4 shadow-sm ring-1 ring-slate-200">
      <p className="text-xs font-medium text-slate-500">{label}</p>
      <p className="mt-1 text-lg font-semibold tabular-nums">{value}</p>
    </div>
  );
}

interface ProjectRow {
  projectId: string;
  code: string;
  name: string;
  status: ProjectStatus | null;
  customerId: string | null;
  contractValue: number | null;
  revenue: number;
  costs: number;
  margin: number;
  marginPercent: number | null;
  billedPercent: number | null;
  budgetedCosts: number | null;
  costToBudgetPercent: number | null;
  committed: number;
  backlog: number;
  costToBudgetWithCommittedPercent: number | null;
}

interface ProjectProfitability {
  currency: string;
  projects: ProjectRow[];
  revenue: number;
  costs: number;
  margin: number;
  committed: number;
  backlog: number;
}

const pct = (v: number | null) => (v === null ? "" : `${v.toFixed(1)}%`);

export function ProjectProfitabilityPage() {
  const companyId = useCompanyId();
  const [range, setRange] = useState({ from: "", to: today() });
  const customers = byId(useParties("Receivables").data);
  const report = useCompanyQuery<ProjectProfitability>(
    "project-profitability",
    "/reports/project-profitability",
    { from: range.from || undefined, to: range.to },
  );
  return (
    <>
      <PageHeader
        title="Project profitability"
        description="Revenue and costs posted to each project, sub-projects included, with the share of the contract billed and costs against the approved budget. Committed is open purchase orders; backlog is accepted quotations not yet invoiced."
        actions={
          <>
            <Field label="From" hint="Blank for the project's life">
              {(id) => (
                <Input
                  id={id}
                  type="date"
                  value={range.from}
                  onChange={(e) => setRange({ ...range, from: e.target.value })}
                />
              )}
            </Field>
            <Field label="To">
              {(id) => (
                <Input
                  id={id}
                  type="date"
                  value={range.to}
                  onChange={(e) => setRange({ ...range, to: e.target.value })}
                />
              )}
            </Field>
          </>
        }
      />
      <QueryState query={report}>
        {(r) => (
          <Table
            dense
            rows={r.projects}
            rowKey={(p) => p.projectId}
            empty={
              <>
                No projects. Add them under{" "}
                <Link
                  className="text-brand-700 underline"
                  to={`/c/${companyId}/dimensions`}
                >
                  Dimensions
                </Link>
                .
              </>
            }
            columns={[
              {
                header: "Project",
                cell: (p) => `${p.code} ${p.name}`,
                footer: `Total (${r.currency})`,
              },
              {
                header: "Customer",
                cell: (p) =>
                  p.customerId ? customers.get(p.customerId)?.name : "",
              },
              {
                header: "Status",
                cell: (p) => (p.status ? humanize(p.status) : ""),
              },
              {
                header: "Contract",
                align: "right",
                cell: (p) => (p.contractValue ? money(p.contractValue) : ""),
              },
              {
                header: "Revenue",
                align: "right",
                cell: (p) => money(p.revenue),
                footer: money(r.revenue),
              },
              {
                header: "Costs",
                align: "right",
                cell: (p) => money(p.costs),
                footer: money(r.costs),
              },
              {
                header: "Margin",
                align: "right",
                cell: (p) => (
                  <span className={p.margin < 0 ? "text-red-700" : ""}>
                    {money(p.margin)}
                  </span>
                ),
                footer: money(r.margin),
              },
              {
                header: "Margin %",
                align: "right",
                cell: (p) => pct(p.marginPercent),
              },
              {
                header: "Billed",
                align: "right",
                cell: (p) => pct(p.billedPercent),
              },
              {
                header: "Cost vs budget",
                align: "right",
                cell: (p) => (
                  <span
                    className={
                      (p.costToBudgetPercent ?? 0) > 100 ? "text-red-700" : ""
                    }
                  >
                    {pct(p.costToBudgetPercent)}
                  </span>
                ),
              },
              {
                header: "Committed",
                align: "right",
                cell: (p) => (p.committed ? money(p.committed) : ""),
                footer: r.committed ? money(r.committed) : "",
              },
              {
                header: "With committed",
                align: "right",
                cell: (p) => (
                  <span
                    className={
                      (p.costToBudgetWithCommittedPercent ?? 0) > 100
                        ? "text-red-700"
                        : ""
                    }
                  >
                    {pct(p.costToBudgetWithCommittedPercent)}
                  </span>
                ),
              },
              {
                header: "Backlog",
                align: "right",
                cell: (p) => (p.backlog ? money(p.backlog) : ""),
                footer: r.backlog ? money(r.backlog) : "",
              },
            ]}
          />
        )}
      </QueryState>
    </>
  );
}
