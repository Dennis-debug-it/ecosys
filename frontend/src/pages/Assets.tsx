import { useState } from "react";
import { Link, useNavigate, useParams } from "react-router";
import { api } from "../api/client";
import { accountLabel, byId, useAccounts, useAction, useBranches, useCompanyId, useCompanyPath, useCompanyQuery, useFiscalYears } from "../api/hooks";
import type { IsoDate, Journal } from "../api/types";
import { Permission, useSession } from "../auth/session";
import { Attachments } from "../components/Attachments";
import { DimensionSelect, dimensionLabel, dimensionTypes, useDimensions, useDimensionsEnabled } from "../components/Dimensions";
import { AccountSelect } from "../components/pickers";
import { Table } from "../components/Table";
import { AmountInput, Badge, Button, Card, ErrorMessage, Field, Input, PageHeader, QueryState, Select } from "../components/ui";
import { date, dateTime, humanize, money, parseAmount, today } from "../lib/format";
import { Info } from "./Journals";

const splitTags = (text: string): string[] =>
  text
    .split(",")
    .map((t) => t.trim())
    .filter(Boolean);

type DepreciationMethod = "StraightLine" | "ReducingBalance" | "None";
type AssetStatus = "Draft" | "Active" | "Disposed";

interface AssetCategory {
  id: string;
  code: string;
  name: string;
  costAccountId: string;
  accumulatedDepreciationAccountId: string;
  depreciationExpenseAccountId: string;
  disposalAccountId: string;
  impairmentAccountId: string;
  revaluationSurplusAccountId: string | null;
  method: DepreciationMethod;
  usefulLifeMonths: number;
  reducingRatePercent: number;
  residualPercent: number;
  taxRatePercent: number;
  taxMethod: DepreciationMethod;
  isActive: boolean;
}

interface FixedAsset {
  id: string;
  number: string | null;
  categoryId: string;
  name: string;
  description: string | null;
  serialNumber: string | null;
  status: AssetStatus;
  acquisitionDate: IsoDate;
  inServiceDate: IsoDate;
  branchId: string | null;
  costCentreId: string | null;
  departmentId: string | null;
  projectId: string | null;
  location: string | null;
  custodianUserId: string | null;
  method: DepreciationMethod;
  usefulLifeMonths: number;
  reducingRatePercent: number;
  residualValue: number;
  cost: number;
  accumulatedDepreciation: number;
  accumulatedImpairment: number;
  carryingAmount: number;
  revaluationSurplus: number;
  monthsDepreciated: number;
  depreciatedThrough: IsoDate | null;
  taxCost: number;
  disposalDate: IsoDate | null;
  disposalProceeds: number | null;
  disposalGain: number | null;
  acquisitionJournalId: string | null;
  sourceDocumentId: string | null;
  tagNumber: string | null;
  tags: string[];
  createdBy: string;
  createdAt: string;
}

interface AssetEvent {
  id: string;
  type: string;
  date: IsoDate;
  costChange: number;
  depreciationChange: number;
  impairmentChange: number;
  surplusChange: number;
  journalEntryId: string | null;
  notes: string | null;
  createdBy: string;
  createdAt: string;
}

const statusTone: Record<AssetStatus, "gray" | "green" | "blue"> = { Draft: "gray", Active: "green", Disposed: "blue" };
const methods: DepreciationMethod[] = ["StraightLine", "ReducingBalance", "None"];

function useCategories() {
  return useCompanyQuery<AssetCategory[]>("asset-categories", "/asset-categories");
}

// ---------------------------------------------------------------- Categories

export function AssetCategories() {
  const { can } = useSession();
  const accounts = byId(useAccounts().data);
  const list = useCategories();
  const [editing, setEditing] = useState<AssetCategory | "new" | null>(null);
  const manage = can(Permission.AssetsManage);

  return (
    <>
      <PageHeader
        title="Asset categories"
        description="Each category holds its ledger accounts, default depreciation and the wear and tear (capital allowance) rate. Check the rates against the current Second Schedule of the Income Tax Act."
        actions={manage && <Button onClick={() => setEditing("new")}>New category</Button>}
      />
      {editing && <CategoryEditor key={editing === "new" ? "new" : editing.id} category={editing === "new" ? null : editing} onDone={() => setEditing(null)} />}
      <QueryState query={list}>
        {(items) => (
          <Table
            rows={items}
            rowKey={(c) => c.id}
            onRowClick={manage ? (c) => setEditing(c) : undefined}
            empty="No categories yet."
            columns={[
              { header: "Code", cell: (c) => c.code },
              { header: "Name", cell: (c) => c.name },
              { header: "Cost account", cell: (c) => accountLabel(accounts.get(c.costAccountId)) },
              { header: "Depreciation", cell: (c) => (c.method === "StraightLine" ? `Straight line, ${c.usefulLifeMonths / 12} years` : c.method === "ReducingBalance" ? `Reducing balance, ${c.reducingRatePercent}%` : "None") },
              { header: "Residual", align: "right", cell: (c) => `${c.residualPercent}%` },
              { header: "Wear and tear", cell: (c) => `${c.taxRatePercent}% ${c.taxMethod === "ReducingBalance" ? "reducing" : "straight line"}` },
              { header: "Status", cell: (c) => (c.isActive ? <Badge tone="green">Active</Badge> : <Badge>Inactive</Badge>) },
            ]}
          />
        )}
      </QueryState>
    </>
  );
}

function CategoryEditor({ category, onDone }: { category: AssetCategory | null; onDone: () => void }) {
  const path = useCompanyPath();
  const [f, setF] = useState({
    code: category?.code ?? "",
    name: category?.name ?? "",
    costAccountId: category?.costAccountId ?? "",
    accumulatedDepreciationAccountId: category?.accumulatedDepreciationAccountId ?? "",
    depreciationExpenseAccountId: category?.depreciationExpenseAccountId ?? "",
    disposalAccountId: category?.disposalAccountId ?? "",
    impairmentAccountId: category?.impairmentAccountId ?? "",
    revaluationSurplusAccountId: category?.revaluationSurplusAccountId ?? "",
    method: category?.method ?? ("StraightLine" as DepreciationMethod),
    usefulLifeMonths: String(category?.usefulLifeMonths ?? 48),
    reducingRatePercent: String(category?.reducingRatePercent ?? 0),
    residualPercent: String(category?.residualPercent ?? 0),
    taxRatePercent: String(category?.taxRatePercent ?? 25),
    taxMethod: category?.taxMethod ?? ("StraightLine" as DepreciationMethod),
    isActive: category?.isActive ?? true,
  });
  const set = (patch: Partial<typeof f>) => setF({ ...f, ...patch });
  const save = useAction(() => {
    const body = {
      code: f.code,
      isActive: f.isActive,
      settings: {
        name: f.name,
        costAccountId: f.costAccountId,
        accumulatedDepreciationAccountId: f.accumulatedDepreciationAccountId,
        depreciationExpenseAccountId: f.depreciationExpenseAccountId,
        disposalAccountId: f.disposalAccountId,
        impairmentAccountId: f.impairmentAccountId,
        revaluationSurplusAccountId: f.revaluationSurplusAccountId || null,
        method: f.method,
        usefulLifeMonths: Number(f.usefulLifeMonths) || 0,
        reducingRatePercent: parseAmount(f.reducingRatePercent) || 0,
        residualPercent: parseAmount(f.residualPercent) || 0,
        taxRatePercent: parseAmount(f.taxRatePercent) || 0,
        taxMethod: f.taxMethod,
      },
    };
    return category ? api.put(path(`/asset-categories/${category.id}`), body) : api.post(path("/asset-categories"), body);
  }, onDone);
  const account = (label: string, key: keyof typeof f, types: string[], optional = false) => (
    <Field label={label}>
      {(id) => (
        <AccountSelect
          id={id}
          value={f[key] as string}
          onChange={(v) => set({ [key]: v })}
          filter={(a) => types.includes(a.type) && !a.isControlAccount}
          placeholder={optional ? "None" : "Choose an account"}
          required={!optional}
        />
      )}
    </Field>
  );

  return (
    <Card title={category ? `Edit ${category.code}` : "New category"} className="mb-4">
      <form
        className="grid gap-4 sm:grid-cols-4"
        onSubmit={(e) => {
          e.preventDefault();
          save.mutate();
        }}
      >
        <Field label="Code">{(id) => <Input id={id} value={f.code} onChange={(e) => set({ code: e.target.value })} required disabled={!!category} />}</Field>
        <Field label="Name" className="sm:col-span-2">
          {(id) => <Input id={id} value={f.name} onChange={(e) => set({ name: e.target.value })} required />}
        </Field>
        <label className="flex items-center gap-2 self-end pb-2 text-sm">
          <input type="checkbox" checked={f.isActive} onChange={(e) => set({ isActive: e.target.checked })} /> Active
        </label>
        {account("Cost", "costAccountId", ["Asset"])}
        {account("Accumulated depreciation", "accumulatedDepreciationAccountId", ["Asset"])}
        {account("Depreciation expense", "depreciationExpenseAccountId", ["Expense"])}
        {account("Gain or loss on disposal", "disposalAccountId", ["Revenue", "Expense"])}
        {account("Impairment loss", "impairmentAccountId", ["Expense"])}
        {account("Revaluation surplus", "revaluationSurplusAccountId", ["Equity"], true)}
        <Field label="Method">
          {(id) => (
            <Select id={id} value={f.method} onChange={(e) => set({ method: e.target.value as DepreciationMethod })}>
              {methods.map((m) => (
                <option key={m} value={m}>
                  {humanize(m)}
                </option>
              ))}
            </Select>
          )}
        </Field>
        {f.method === "ReducingBalance" ? (
          <Field label="Rate % a year">{(id) => <AmountInput id={id} value={f.reducingRatePercent} onChange={(e) => set({ reducingRatePercent: e.target.value })} />}</Field>
        ) : (
          <Field label="Useful life (months)">{(id) => <Input id={id} type="number" min={1} value={f.usefulLifeMonths} onChange={(e) => set({ usefulLifeMonths: e.target.value })} />}</Field>
        )}
        <Field label="Residual value % of cost">{(id) => <AmountInput id={id} value={f.residualPercent} onChange={(e) => set({ residualPercent: e.target.value })} />}</Field>
        <Field label="Wear and tear rate %">{(id) => <AmountInput id={id} value={f.taxRatePercent} onChange={(e) => set({ taxRatePercent: e.target.value })} />}</Field>
        <Field label="Wear and tear method">
          {(id) => (
            <Select id={id} value={f.taxMethod} onChange={(e) => set({ taxMethod: e.target.value as DepreciationMethod })}>
              <option value="StraightLine">Straight line</option>
              <option value="ReducingBalance">Reducing balance</option>
            </Select>
          )}
        </Field>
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

// ---------------------------------------------------------------- Register

export function FixedAssets() {
  const companyId = useCompanyId();
  const navigate = useNavigate();
  const { can } = useSession();
  const [status, setStatus] = useState<AssetStatus | "">("");
  const [categoryId, setCategoryId] = useState("");
  const [tag, setTag] = useState("");
  const categories = useCategories();
  const list = useCompanyQuery<FixedAsset[]>("fixed-assets", "/fixed-assets", { status: status || undefined, categoryId: categoryId || undefined, tag: tag.trim() || undefined });
  const categoryMap = byId(categories.data);

  return (
    <>
      <PageHeader
        title="Fixed assets"
        description="Register assets in draft, then capitalise them to assign a number and start depreciation."
        actions={
          <>
            <Input aria-label="Tag" className="w-40" placeholder="Tag or label" value={tag} onChange={(e) => setTag(e.target.value)} />
            <Select aria-label="Category" className="w-44" value={categoryId} onChange={(e) => setCategoryId(e.target.value)}>
              <option value="">All categories</option>
              {(categories.data ?? []).map((c) => (
                <option key={c.id} value={c.id}>
                  {c.name}
                </option>
              ))}
            </Select>
            <Select aria-label="Status" className="w-36" value={status} onChange={(e) => setStatus(e.target.value as AssetStatus | "")}>
              <option value="">All statuses</option>
              <option>Draft</option>
              <option>Active</option>
              <option>Disposed</option>
            </Select>
            {can(Permission.AssetsManage) && <Button onClick={() => navigate(`/c/${companyId}/fixed-assets/new`)}>Register asset</Button>}
          </>
        }
      />
      <QueryState query={list}>
        {(items) => (
          <Table
            rows={items}
            rowKey={(a) => a.id}
            onRowClick={(a) => navigate(`/c/${companyId}/fixed-assets/${a.id}`)}
            empty="No assets."
            columns={[
              { header: "Number", cell: (a) => a.number ?? <span className="text-slate-400">Draft</span> },
              { header: "Name", cell: (a) => a.name },
              { header: "Tag", cell: (a) => a.tagNumber },
              { header: "Category", cell: (a) => categoryMap.get(a.categoryId)?.name },
              { header: "In use from", cell: (a) => date(a.inServiceDate) },
              { header: "Location", cell: (a) => a.location },
              { header: "Cost", align: "right", cell: (a) => money(a.cost), footer: money(items.reduce((s, a) => s + a.cost, 0)) },
              { header: "Carrying amount", align: "right", cell: (a) => money(a.carryingAmount), footer: money(items.reduce((s, a) => s + a.carryingAmount, 0)) },
              { header: "Status", cell: (a) => <Badge tone={statusTone[a.status]}>{a.status}</Badge> },
            ]}
          />
        )}
      </QueryState>
    </>
  );
}

export function FixedAssetForm() {
  const { id } = useParams();
  const existing = useCompanyQuery<FixedAsset>("fixed-asset", `/fixed-assets/${id}`, undefined, !!id);
  if (id && !existing.data) return <QueryState query={existing}>{() => null}</QueryState>;
  return <AssetEditor key={id ?? "new"} existing={existing.data} />;
}

function AssetEditor({ existing }: { existing?: FixedAsset }) {
  const path = useCompanyPath();
  const companyId = useCompanyId();
  const navigate = useNavigate();
  const categories = useCategories();
  const branches = useBranches();
  const dimensions = useDimensionsEnabled();
  const [f, setF] = useState({
    categoryId: existing?.categoryId ?? "",
    name: existing?.name ?? "",
    description: existing?.description ?? "",
    serialNumber: existing?.serialNumber ?? "",
    tagNumber: existing?.tagNumber ?? "",
    tags: existing?.tags.join(", ") ?? "",
    acquisitionDate: existing?.acquisitionDate ?? today(),
    inServiceDate: existing?.inServiceDate ?? today(),
    cost: existing ? String(existing.cost) : "",
    branchId: existing?.branchId ?? "",
    costCentreId: existing?.costCentreId ?? "",
    departmentId: existing?.departmentId ?? "",
    projectId: existing?.projectId ?? "",
    location: existing?.location ?? "",
    custodianUserId: existing?.custodianUserId ?? "",
    override: false,
    method: existing?.method ?? ("StraightLine" as DepreciationMethod),
    usefulLifeMonths: existing ? String(existing.usefulLifeMonths) : "",
    reducingRatePercent: existing ? String(existing.reducingRatePercent) : "",
    residualValue: existing ? String(existing.residualValue) : "",
    migrated: false,
    openingDepreciation: "",
    depreciatedThrough: "",
    monthsDepreciated: "",
    taxWrittenDownValue: "",
  });
  const set = (patch: Partial<typeof f>) => setF({ ...f, ...patch });
  const save = useAction(
    () => {
      const body = {
        categoryId: f.categoryId,
        name: f.name,
        acquisitionDate: f.acquisitionDate,
        inServiceDate: f.inServiceDate,
        cost: parseAmount(f.cost),
        description: f.description || null,
        serialNumber: f.serialNumber || null,
        tagNumber: f.tagNumber || null,
        tags: splitTags(f.tags),
        branchId: f.branchId || null,
        costCentreId: f.costCentreId || null,
        departmentId: f.departmentId || null,
        projectId: f.projectId || null,
        location: f.location || null,
        custodianUserId: f.custodianUserId || null,
        ...(f.override
          ? {
              method: f.method,
              usefulLifeMonths: f.usefulLifeMonths ? Number(f.usefulLifeMonths) : null,
              reducingRatePercent: f.reducingRatePercent ? parseAmount(f.reducingRatePercent) : null,
              residualValue: f.residualValue ? parseAmount(f.residualValue) : null,
            }
          : {}),
        opening: f.migrated
          ? {
              accumulatedDepreciation: parseAmount(f.openingDepreciation) || 0,
              depreciatedThrough: f.depreciatedThrough,
              monthsDepreciated: Number(f.monthsDepreciated) || 0,
              taxWrittenDownValue: f.taxWrittenDownValue ? parseAmount(f.taxWrittenDownValue) : null,
            }
          : null,
      };
      return existing ? api.put<FixedAsset>(path(`/fixed-assets/${existing.id}`), body) : api.post<FixedAsset>(path("/fixed-assets"), body);
    },
    (a) => navigate(`/c/${companyId}/fixed-assets/${a.id}`),
  );

  return (
    <>
      <PageHeader title={existing ? `Edit ${existing.name}` : "Register an asset"} description="Saved in draft. Capitalising it assigns the number and starts depreciation." />
      <form
        className="space-y-4"
        onSubmit={(e) => {
          e.preventDefault();
          save.mutate();
        }}
      >
        <Card>
          <div className="grid gap-4 sm:grid-cols-4">
            <Field label="Category">
              {(id) => (
                <Select id={id} value={f.categoryId} onChange={(e) => set({ categoryId: e.target.value })} required>
                  <option value="">Choose</option>
                  {(categories.data ?? [])
                    .filter((c) => c.isActive)
                    .map((c) => (
                      <option key={c.id} value={c.id}>
                        {c.code} {c.name}
                      </option>
                    ))}
                </Select>
              )}
            </Field>
            <Field label="Name" className="sm:col-span-2">
              {(id) => <Input id={id} value={f.name} onChange={(e) => set({ name: e.target.value })} required />}
            </Field>
            <Field label="Serial number">{(id) => <Input id={id} value={f.serialNumber} onChange={(e) => set({ serialNumber: e.target.value })} />}</Field>
            <Field label="Asset tag" hint="The barcode or QR label fixed to the asset">{(id) => <Input id={id} value={f.tagNumber} onChange={(e) => set({ tagNumber: e.target.value })} />}</Field>
            <Field label="Labels" hint="Comma separated, for grouping">{(id) => <Input id={id} value={f.tags} onChange={(e) => set({ tags: e.target.value })} />}</Field>
            <Field label="Acquired">{(id) => <Input id={id} type="date" value={f.acquisitionDate} onChange={(e) => set({ acquisitionDate: e.target.value })} required />}</Field>
            <Field label="In use from">{(id) => <Input id={id} type="date" value={f.inServiceDate} onChange={(e) => set({ inServiceDate: e.target.value })} required />}</Field>
            <Field label="Cost">{(id) => <AmountInput id={id} value={f.cost} onChange={(e) => set({ cost: e.target.value })} required />}</Field>
            <Field label="Description">{(id) => <Input id={id} value={f.description} onChange={(e) => set({ description: e.target.value })} />}</Field>
            <Field label="Branch">
              {(id) => (
                <Select id={id} value={f.branchId} onChange={(e) => set({ branchId: e.target.value })}>
                  <option value="">None</option>
                  {(branches.data ?? []).map((b) => (
                    <option key={b.id} value={b.id}>
                      {b.code} {b.name}
                    </option>
                  ))}
                </Select>
              )}
            </Field>
            <Field label="Location">{(id) => <Input id={id} value={f.location} onChange={(e) => set({ location: e.target.value })} />}</Field>
            <Field label="Custodian (user id)">{(id) => <Input id={id} value={f.custodianUserId} onChange={(e) => set({ custodianUserId: e.target.value })} />}</Field>
            {dimensions &&
              dimensionTypes.map((t) => (
                <Field key={t.type} label={t.label}>
                  {() => <DimensionSelect type={t.type} label={t.label} value={f[t.key]} onChange={(v) => set({ [t.key]: v })} />}
                </Field>
              ))}
          </div>
        </Card>
        <Card>
          <label className="flex items-center gap-2 text-sm">
            <input type="checkbox" checked={f.override} onChange={(e) => set({ override: e.target.checked })} />
            Depreciate differently from the category
          </label>
          {f.override && (
            <div className="mt-3 grid gap-4 sm:grid-cols-4">
              <Field label="Method">
                {(id) => (
                  <Select id={id} value={f.method} onChange={(e) => set({ method: e.target.value as DepreciationMethod })}>
                    {methods.map((m) => (
                      <option key={m} value={m}>
                        {humanize(m)}
                      </option>
                    ))}
                  </Select>
                )}
              </Field>
              <Field label="Useful life (months)">{(id) => <Input id={id} type="number" value={f.usefulLifeMonths} onChange={(e) => set({ usefulLifeMonths: e.target.value })} />}</Field>
              <Field label="Reducing rate %">{(id) => <AmountInput id={id} value={f.reducingRatePercent} onChange={(e) => set({ reducingRatePercent: e.target.value })} />}</Field>
              <Field label="Residual value">{(id) => <AmountInput id={id} value={f.residualValue} onChange={(e) => set({ residualValue: e.target.value })} />}</Field>
            </div>
          )}
          {!existing && (
            <>
              <label className="mt-4 flex items-center gap-2 text-sm">
                <input type="checkbox" checked={f.migrated} onChange={(e) => set({ migrated: e.target.checked })} />
                Brought over from another system, partly depreciated
              </label>
              {f.migrated && (
                <div className="mt-3 grid gap-4 sm:grid-cols-4">
                  <Field label="Accumulated depreciation">{(id) => <AmountInput id={id} value={f.openingDepreciation} onChange={(e) => set({ openingDepreciation: e.target.value })} required />}</Field>
                  <Field label="Depreciated through">{(id) => <Input id={id} type="date" value={f.depreciatedThrough} onChange={(e) => set({ depreciatedThrough: e.target.value })} required />}</Field>
                  <Field label="Months depreciated">{(id) => <Input id={id} type="number" value={f.monthsDepreciated} onChange={(e) => set({ monthsDepreciated: e.target.value })} required />}</Field>
                  <Field label="Tax written down value" hint="Optional">
                    {(id) => <AmountInput id={id} value={f.taxWrittenDownValue} onChange={(e) => set({ taxWrittenDownValue: e.target.value })} />}
                  </Field>
                </div>
              )}
            </>
          )}
        </Card>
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

/** Tags change on an asset in any state: labels get replaced in the field without touching the books. */
function AssetTagsForm({ asset, onDone }: { asset: FixedAsset; onDone: () => void }) {
  const path = useCompanyPath();
  const [tagNumber, setTagNumber] = useState(asset.tagNumber ?? "");
  const [tags, setTags] = useState(asset.tags.join(", "));
  const save = useAction(() => api.put(path(`/fixed-assets/${asset.id}/tags`), { tagNumber: tagNumber || null, tags: splitTags(tags) }), onDone);
  return (
    <Card title="Asset tag and labels" className="mb-6">
      <form
        className="grid gap-4 sm:grid-cols-3"
        onSubmit={(e) => {
          e.preventDefault();
          save.mutate();
        }}
      >
        <Field label="Asset tag">{(id) => <Input id={id} value={tagNumber} onChange={(e) => setTagNumber(e.target.value)} />}</Field>
        <Field label="Labels" hint="Comma separated">{(id) => <Input id={id} value={tags} onChange={(e) => setTags(e.target.value)} />}</Field>
        <div className="flex items-end gap-2">
          <Button type="submit" busy={save.isPending}>
            Save
          </Button>
          <Button variant="secondary" onClick={onDone}>
            Cancel
          </Button>
        </div>
        <div className="sm:col-span-3">
          <ErrorMessage error={save.error} />
        </div>
      </form>
    </Card>
  );
}

type AssetAction = "capitalise" | "revalue" | "impair" | "transfer" | "dispose";

export function FixedAssetDetail() {
  const { id } = useParams();
  const path = useCompanyPath();
  const companyId = useCompanyId();
  const navigate = useNavigate();
  const { can } = useSession();
  const categories = byId(useCategories().data);
  const branches = byId(useBranches().data);
  const dims = useDimensions();
  const asset = useCompanyQuery<FixedAsset>("fixed-asset", `/fixed-assets/${id}`);
  const history = useCompanyQuery<AssetEvent[]>("fixed-asset-history", `/fixed-assets/${id}/history`);
  const [action, setAction] = useState<AssetAction | null>(null);
  const [tagging, setTagging] = useState(false);
  const remove = useAction(() => api.delete(path(`/fixed-assets/${id}`)), () => navigate(`/c/${companyId}/fixed-assets`));
  const manage = can(Permission.AssetsManage);

  return (
    <QueryState query={asset}>
      {(a) => (
        <>
          <PageHeader
            title={`${a.number ?? "Draft"} ${a.name}`}
            description={categories.get(a.categoryId)?.name}
            actions={
              manage && (
                <>
                  {a.status === "Draft" && (
                    <>
                      <Button variant="danger" busy={remove.isPending} onClick={() => remove.mutate()}>
                        Delete
                      </Button>
                      <Button variant="secondary" onClick={() => navigate(`/c/${companyId}/fixed-assets/${a.id}/edit`)}>
                        Edit
                      </Button>
                      <Button onClick={() => setAction("capitalise")}>Capitalise…</Button>
                    </>
                  )}
                  {a.status !== "Draft" && (
                    <Button variant="secondary" onClick={() => setTagging(!tagging)}>
                      Tags…
                    </Button>
                  )}
                  {a.status === "Active" &&
                    (["transfer", "revalue", "impair", "dispose"] as AssetAction[]).map((x) => (
                      <Button key={x} variant={x === "dispose" ? "danger" : "secondary"} onClick={() => setAction(action === x ? null : x)}>
                        {humanize(x)}…
                      </Button>
                    ))}
                </>
              )
            }
          />
          <ErrorMessage error={remove.error} />
          {action && <AssetActionForm key={action} asset={a} action={action} onDone={() => setAction(null)} />}
          {tagging && <AssetTagsForm asset={a} onDone={() => setTagging(false)} />}
          <div className="mb-6 grid gap-4 sm:grid-cols-5">
            <Stat label="Cost" value={money(a.cost)} />
            <Stat label="Accumulated depreciation" value={money(a.accumulatedDepreciation)} />
            <Stat label="Impairment" value={money(a.accumulatedImpairment)} />
            <Stat label="Carrying amount" value={money(a.carryingAmount)} />
            <Stat label="Revaluation surplus" value={money(a.revaluationSurplus)} />
          </div>
          <dl className="mb-6 grid grid-cols-2 gap-4 text-sm sm:grid-cols-4">
            <Info label="Status" value={<Badge tone={statusTone[a.status]}>{a.status}</Badge>} />
            <Info label="Acquired" value={date(a.acquisitionDate)} />
            <Info label="In use from" value={date(a.inServiceDate)} />
            <Info
              label="Depreciation"
              value={a.method === "StraightLine" ? `Straight line over ${a.usefulLifeMonths} months` : a.method === "ReducingBalance" ? `Reducing balance at ${a.reducingRatePercent}%` : "None"}
            />
            <Info label="Depreciated through" value={a.depreciatedThrough ? `${date(a.depreciatedThrough)} (${a.monthsDepreciated} months)` : null} />
            <Info label="Residual value" value={money(a.residualValue)} />
            <Info label="Serial number" value={a.serialNumber} />
            <Info label="Asset tag" value={a.tagNumber} />
            <Info label="Labels" value={a.tags.length ? a.tags.join(", ") : null} />
            <Info label="Location" value={a.location} />
            <Info label="Branch" value={a.branchId ? branches.get(a.branchId)?.name : null} />
            {dimensionTypes.map((t) => (a[t.key] ? <Info key={t.type} label={t.label} value={dimensionLabel(dims.data, a[t.key])} /> : null))}
            <Info label="Custodian" value={a.custodianUserId} />
            <Info label="Tax cost" value={money(a.taxCost)} />
            {a.disposalDate && <Info label="Disposed" value={`${date(a.disposalDate)}, proceeds ${money(a.disposalProceeds)}, gain ${money(a.disposalGain)}`} />}
            {a.sourceDocumentId && (
              <Info label="Bought on" value={<Link className="text-brand-700 hover:underline" to={`/c/${companyId}/bills/${a.sourceDocumentId}`}>supplier bill</Link>} />
            )}
            <Info label="Registered by" value={`${a.createdBy}, ${dateTime(a.createdAt)}`} />
          </dl>
          <h2 className="mb-2 text-sm font-semibold">History</h2>
          <QueryState query={history}>
            {(events) => (
              <Table
                dense
                rows={events}
                rowKey={(e) => e.id}
                empty="Nothing yet."
                columns={[
                  { header: "Date", cell: (e) => date(e.date) },
                  { header: "Event", cell: (e) => humanize(e.type) },
                  { header: "Cost", align: "right", cell: (e) => (e.costChange ? money(e.costChange) : "") },
                  { header: "Depreciation", align: "right", cell: (e) => (e.depreciationChange ? money(e.depreciationChange) : "") },
                  { header: "Impairment", align: "right", cell: (e) => (e.impairmentChange ? money(e.impairmentChange) : "") },
                  { header: "Surplus", align: "right", cell: (e) => (e.surplusChange ? money(e.surplusChange) : "") },
                  { header: "Notes", cell: (e) => e.notes },
                  {
                    header: "Journal",
                    cell: (e) =>
                      e.journalEntryId && (
                        <Link className="text-brand-700 hover:underline" to={`/c/${companyId}/journals/${e.journalEntryId}`}>
                          Open
                        </Link>
                      ),
                  },
                ]}
              />
            )}
          </QueryState>
          <div className="mt-6">
            <Attachments entityType="fixed-assets" entityId={a.id} title="Documents (invoice, logbook, valuation)" />
          </div>
        </>
      )}
    </QueryState>
  );
}

function AssetActionForm({ asset, action, onDone }: { asset: FixedAsset; action: AssetAction; onDone: () => void }) {
  const path = useCompanyPath();
  const branches = useBranches();
  const dimensions = useDimensionsEnabled();
  const [f, setF] = useState({
    date: today(),
    amount: "",
    remainingLifeMonths: "",
    residualValue: "",
    reason: "",
    accountId: "",
    branchId: asset.branchId ?? "",
    costCentreId: asset.costCentreId ?? "",
    departmentId: asset.departmentId ?? "",
    projectId: asset.projectId ?? "",
    location: asset.location ?? "",
    custodianUserId: asset.custodianUserId ?? "",
  });
  const set = (patch: Partial<typeof f>) => setF({ ...f, ...patch });
  const run = useAction(() => {
    switch (action) {
      case "capitalise":
        return api.post(path(`/fixed-assets/${asset.id}/capitalise`), { offsetAccountId: f.accountId || null });
      case "revalue":
        return api.post(path(`/fixed-assets/${asset.id}/revalue`), {
          date: f.date,
          fairValue: parseAmount(f.amount),
          remainingLifeMonths: f.remainingLifeMonths ? Number(f.remainingLifeMonths) : null,
          residualValue: f.residualValue ? parseAmount(f.residualValue) : null,
          notes: f.reason || null,
        });
      case "impair":
        return api.post(path(`/fixed-assets/${asset.id}/impair`), { date: f.date, recoverableAmount: parseAmount(f.amount), reason: f.reason });
      case "transfer":
        return api.post(path(`/fixed-assets/${asset.id}/transfer`), {
          date: f.date,
          branchId: f.branchId || null,
          costCentreId: f.costCentreId || null,
          departmentId: f.departmentId || null,
          projectId: f.projectId || null,
          location: f.location || null,
          custodianUserId: f.custodianUserId || null,
          notes: f.reason || null,
        });
      case "dispose":
        return api.post(path(`/fixed-assets/${asset.id}/dispose`), { date: f.date, proceeds: parseAmount(f.amount) || 0, proceedsAccountId: f.accountId || null, reason: f.reason });
    }
  }, onDone);
  const titles: Record<AssetAction, string> = {
    capitalise: "Capitalise",
    revalue: "Revalue to fair value (IAS 16)",
    impair: "Impair to recoverable amount (IAS 36)",
    transfer: "Transfer",
    dispose: "Dispose",
  };

  return (
    <Card title={titles[action]} className="mb-6">
      <form
        className="grid gap-4 sm:grid-cols-4"
        onSubmit={(e) => {
          e.preventDefault();
          run.mutate();
        }}
      >
        {action === "capitalise" ? (
          <Field label="Credit (offset) account" hint="Blank when the cost is already in the ledger, from a supplier bill or the opening balances" className="sm:col-span-2">
            {(id) => <AccountSelect id={id} value={f.accountId} onChange={(v) => set({ accountId: v })} placeholder="None: already in the ledger" />}
          </Field>
        ) : (
          <Field label="Date">{(id) => <Input id={id} type="date" value={f.date} onChange={(e) => set({ date: e.target.value })} required />}</Field>
        )}
        {(action === "revalue" || action === "impair" || action === "dispose") && (
          <Field label={action === "revalue" ? "Fair value" : action === "impair" ? "Recoverable amount" : "Proceeds"}>
            {(id) => <AmountInput id={id} value={f.amount} onChange={(e) => set({ amount: e.target.value })} required={action !== "dispose"} />}
          </Field>
        )}
        {action === "revalue" && (
          <>
            <Field label="Remaining life (months)" hint="Optional">
              {(id) => <Input id={id} type="number" value={f.remainingLifeMonths} onChange={(e) => set({ remainingLifeMonths: e.target.value })} />}
            </Field>
            <Field label="New residual value" hint="Optional">
              {(id) => <AmountInput id={id} value={f.residualValue} onChange={(e) => set({ residualValue: e.target.value })} />}
            </Field>
          </>
        )}
        {action === "dispose" && (
          <Field label="Proceeds received into" hint="Bank, cash or a receivable">
            {(id) => <AccountSelect id={id} value={f.accountId} onChange={(v) => set({ accountId: v })} placeholder="No proceeds (scrapped)" />}
          </Field>
        )}
        {action === "transfer" && (
          <>
            <Field label="Branch">
              {(id) => (
                <Select id={id} value={f.branchId} onChange={(e) => set({ branchId: e.target.value })}>
                  <option value="">None</option>
                  {(branches.data ?? []).map((b) => (
                    <option key={b.id} value={b.id}>
                      {b.code} {b.name}
                    </option>
                  ))}
                </Select>
              )}
            </Field>
            {dimensions &&
              dimensionTypes.map((t) => (
                <Field key={t.type} label={t.label}>
                  {() => <DimensionSelect type={t.type} label={t.label} value={f[t.key]} onChange={(v) => set({ [t.key]: v })} />}
                </Field>
              ))}
            <Field label="Location">{(id) => <Input id={id} value={f.location} onChange={(e) => set({ location: e.target.value })} />}</Field>
            <Field label="Custodian">{(id) => <Input id={id} value={f.custodianUserId} onChange={(e) => set({ custodianUserId: e.target.value })} />}</Field>
          </>
        )}
        {action !== "capitalise" && (
          <Field label={action === "impair" || action === "dispose" ? "Reason" : "Notes"} className="sm:col-span-2">
            {(id) => <Input id={id} value={f.reason} onChange={(e) => set({ reason: e.target.value })} required={action === "impair" || action === "dispose"} />}
          </Field>
        )}
        <div className="flex items-center justify-end gap-2 sm:col-span-4">
          <ErrorMessage error={run.error} />
          <p className="mr-auto text-xs text-slate-500">{action !== "capitalise" && "Depreciation not yet charged up to this date is posted in the same journal."}</p>
          <Button variant="secondary" onClick={onDone}>
            Cancel
          </Button>
          <Button type="submit" variant={action === "dispose" ? "danger" : "primary"} busy={run.isPending}>
            Post
          </Button>
        </div>
      </form>
    </Card>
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

// ---------------------------------------------------------------- Depreciation

interface DepreciationPreview {
  monthEnd: IsoDate;
  lines: { assetId: string; number: string; name: string; category: string; amount: number; months: number }[];
  total: number;
}

function lastMonthEnd(): IsoDate {
  const [y, m] = today().split("-").map(Number) as [number, number];
  return new Date(Date.UTC(y, m - 1, 0)).toISOString().slice(0, 10);
}

export function Depreciation() {
  const companyId = useCompanyId();
  const path = useCompanyPath();
  const { can } = useSession();
  const [monthEnd, setMonthEnd] = useState(lastMonthEnd);
  const preview = useCompanyQuery<DepreciationPreview>("depreciation-preview", "/fixed-assets/depreciation/preview", { monthEnd });
  const runs = useCompanyQuery<Journal[]>("depreciation-runs", "/fixed-assets/depreciation");
  const run = useAction(() => api.post<{ journalId: string; journalNumber: string; assets: number; total: number }>(path("/fixed-assets/depreciation"), { monthEnd }));

  return (
    <>
      <PageHeader
        title="Depreciation"
        description="Monthly depreciation for every active asset, as one journal. Months an asset missed are caught up. A month cannot be run twice."
        actions={
          <>
            <Field label="Month end">{(id) => <Input id={id} type="date" value={monthEnd} onChange={(e) => setMonthEnd(e.target.value)} />}</Field>
            {can(Permission.AssetsManage) && (
              <Button busy={run.isPending} disabled={!preview.data?.lines.length} onClick={() => run.mutate()}>
                Post depreciation
              </Button>
            )}
          </>
        }
      />
      <ErrorMessage error={run.error} />
      {run.data && (
        <p className="mb-3 text-sm text-emerald-700">
          Posted{" "}
          <Link className="underline" to={`/c/${companyId}/journals/${run.data.journalId}`}>
            {run.data.journalNumber}
          </Link>{" "}
          for {run.data.assets} assets, {money(run.data.total)}.
        </p>
      )}
      <QueryState query={preview}>
        {(p) => (
          <Table
            dense
            rows={p.lines}
            rowKey={(l) => l.assetId}
            empty="Nothing to depreciate for this month."
            columns={[
              { header: "Asset", cell: (l) => `${l.number} ${l.name}` },
              { header: "Category", cell: (l) => l.category },
              { header: "Months", align: "right", cell: (l) => l.months },
              { header: "Charge", align: "right", cell: (l) => money(l.amount), footer: money(p.total) },
            ]}
          />
        )}
      </QueryState>
      <h2 className="mt-8 mb-2 text-sm font-semibold">Depreciation journals</h2>
      <QueryState query={runs}>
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
              { header: "Amount", align: "right", cell: (j) => money(j.totalBaseDebit) },
            ]}
          />
        )}
      </QueryState>
    </>
  );
}

// ---------------------------------------------------------------- Reports

interface AssetRegisterRow {
  assetId: string;
  number: string;
  name: string;
  category: string;
  inServiceDate: IsoDate;
  location: string | null;
  cost: number;
  accumulatedDepreciation: number;
  accumulatedImpairment: number;
  carryingAmount: number;
  revaluationSurplus: number;
  disposed: boolean;
}

interface AssetRegister {
  currency: string;
  assets: AssetRegisterRow[];
  cost: number;
  accumulatedDepreciation: number;
  accumulatedImpairment: number;
  carryingAmount: number;
}

interface MovementRow {
  categoryId: string;
  code: string;
  name: string;
  openingCost: number;
  additions: number;
  revaluationOfCost: number;
  disposalsCost: number;
  closingCost: number;
  openingDepreciation: number;
  charge: number;
  impairment: number;
  revaluationOfDepreciation: number;
  disposalsDepreciation: number;
  closingDepreciation: number;
  openingCarrying: number;
  closingCarrying: number;
}

interface MovementSchedule {
  currency: string;
  categories: MovementRow[];
  total: MovementRow;
}

interface Reconciliation {
  accounts: { accountId: string; code: string; name: string; measure: string; register: number; ledger: number; difference: number }[];
  reconciled: boolean;
}

interface CapitalAllowances {
  yearStart: IsoDate;
  yearEnd: IsoDate;
  currency: string;
  assets: {
    assetId: string;
    number: string;
    name: string;
    category: string;
    ratePercent: number;
    openingValue: number;
    additions: number;
    allowance: number;
    disposalProceeds: number;
    balancingCharge: number;
    closingValue: number;
    carryingAmount: number;
    temporaryDifference: number;
  }[];
  allowances: number;
  balancingCharges: number;
  closingValue: number;
  carryingAmount: number;
  temporaryDifference: number;
  taxRatePercent: number;
  deferredTaxLiability: number;
}

type ReportTab = "register" | "movements" | "reconciliation" | "allowances" | "maintenance";

interface MaintenanceRow {
  assetId: string;
  number: string;
  name: string;
  category: string;
  tagNumber: string | null;
  maintenance: number;
  jobs: number;
  lastMaintained: IsoDate | null;
  depreciation: number;
  costOfOwnership: number;
  carryingAmount: number;
  maintenanceToCarryingPercent: number | null;
}

interface MaintenanceReport {
  currency: string;
  assets: MaintenanceRow[];
  maintenance: number;
  depreciation: number;
  costOfOwnership: number;
}

export function AssetReports() {
  const [tab, setTab] = useState<ReportTab>("register");
  const [asOf, setAsOf] = useState(today());
  const [range, setRange] = useState({ from: `${today().slice(0, 4)}-01-01`, to: today() });
  const years = useFiscalYears();
  const [yearId, setYearId] = useState("");
  const [taxRate, setTaxRate] = useState("30");
  const fiscalYearId = yearId || years.data?.[0]?.id || "";
  const register = useCompanyQuery<AssetRegister>("asset-register", "/reports/fixed-assets/register", { asOf }, tab === "register");
  const movements = useCompanyQuery<MovementSchedule>("asset-movements", "/reports/fixed-assets/movements", range, tab === "movements");
  const rec = useCompanyQuery<Reconciliation>("asset-reconciliation", "/reports/fixed-assets/reconciliation", { asOf }, tab === "reconciliation");
  const allowances = useCompanyQuery<CapitalAllowances>(
    "capital-allowances",
    "/reports/fixed-assets/capital-allowances",
    { fiscalYearId, taxRatePercent: parseAmount(taxRate) || undefined },
    tab === "allowances" && !!fiscalYearId,
  );
  const maintenance = useCompanyQuery<MaintenanceReport>("asset-maintenance", "/reports/fixed-assets/maintenance", range, tab === "maintenance");
  const tabs: [ReportTab, string][] = [
    ["register", "Register"],
    ["movements", "Movements (IAS 16.73)"],
    ["reconciliation", "Ledger check"],
    ["allowances", "Wear and tear"],
    ["maintenance", "Maintenance and cost of ownership"],
  ];
  const mv = (key: keyof MovementRow, label: string) => ({ header: label, align: "right" as const, cell: (r: MovementRow) => money(r[key] as number), footer: movements.data ? money(movements.data.total[key] as number) : "" });

  return (
    <>
      <PageHeader
        title="Asset reports"
        actions={
          <>
            {(tab === "register" || tab === "reconciliation") && <Field label="As at">{(id) => <Input id={id} type="date" value={asOf} onChange={(e) => setAsOf(e.target.value)} />}</Field>}
            {(tab === "movements" || tab === "maintenance") && (
              <>
                <Field label="From">{(id) => <Input id={id} type="date" value={range.from} onChange={(e) => setRange({ ...range, from: e.target.value })} />}</Field>
                <Field label="To">{(id) => <Input id={id} type="date" value={range.to} onChange={(e) => setRange({ ...range, to: e.target.value })} />}</Field>
              </>
            )}
            {tab === "allowances" && (
              <>
                <Field label="Year of income">
                  {(id) => (
                    <Select id={id} value={fiscalYearId} onChange={(e) => setYearId(e.target.value)}>
                      {(years.data ?? []).map((y) => (
                        <option key={y.id} value={y.id}>
                          {y.name}
                        </option>
                      ))}
                    </Select>
                  )}
                </Field>
                <Field label="Corporation tax %">{(id) => <AmountInput id={id} className="w-20" value={taxRate} onChange={(e) => setTaxRate(e.target.value)} />}</Field>
              </>
            )}
            <Button variant="secondary" onClick={() => window.print()} className="self-end">
              Print
            </Button>
          </>
        }
      />
      <div className="mb-4 flex gap-1 print:hidden">
        {tabs.map(([t, label]) => (
          <Button key={t} variant={tab === t ? "primary" : "secondary"} onClick={() => setTab(t)}>
            {label}
          </Button>
        ))}
      </div>
      {tab === "register" && (
        <QueryState query={register}>
          {(r) => (
            <Table
              dense
              rows={r.assets}
              rowKey={(a) => a.assetId}
              columns={[
                { header: "Number", cell: (a) => a.number, footer: `Total (${r.currency})` },
                { header: "Name", cell: (a) => a.name },
                { header: "Category", cell: (a) => a.category },
                { header: "In use from", cell: (a) => date(a.inServiceDate) },
                { header: "Location", cell: (a) => a.location },
                { header: "Cost", align: "right", cell: (a) => money(a.cost), footer: money(r.cost) },
                { header: "Depreciation", align: "right", cell: (a) => money(a.accumulatedDepreciation), footer: money(r.accumulatedDepreciation) },
                { header: "Impairment", align: "right", cell: (a) => money(a.accumulatedImpairment), footer: money(r.accumulatedImpairment) },
                { header: "Carrying amount", align: "right", cell: (a) => money(a.carryingAmount), footer: money(r.carryingAmount) },
              ]}
            />
          )}
        </QueryState>
      )}
      {tab === "movements" && (
        <QueryState query={movements}>
          {(m) => (
            <Table
              dense
              rows={m.categories}
              rowKey={(r) => r.categoryId}
              columns={[
                { header: "Category", cell: (r) => r.name, footer: "Total" },
                mv("openingCost", "Cost b/f"),
                mv("additions", "Additions"),
                mv("revaluationOfCost", "Revaluation"),
                mv("disposalsCost", "Disposals"),
                mv("closingCost", "Cost c/f"),
                mv("openingDepreciation", "Depn b/f"),
                mv("charge", "Charge"),
                mv("impairment", "Impairment"),
                mv("disposalsDepreciation", "On disposals"),
                mv("closingDepreciation", "Depn c/f"),
                mv("closingCarrying", "Carrying c/f"),
              ]}
            />
          )}
        </QueryState>
      )}
      {tab === "reconciliation" && (
        <QueryState query={rec}>
          {(r) => (
            <>
              <p className={`mb-3 text-sm font-medium ${r.reconciled ? "text-emerald-700" : "text-red-700"}`}>
                {r.reconciled ? "The register agrees with the ledger." : "The register and the ledger differ. Look for manual journals to asset accounts."}
              </p>
              <Table
                dense
                rows={r.accounts}
                rowKey={(a) => `${a.accountId}-${a.measure}`}
                columns={[
                  { header: "Account", cell: (a) => `${a.code} ${a.name}` },
                  { header: "Measure", cell: (a) => a.measure },
                  { header: "Register", align: "right", cell: (a) => money(a.register) },
                  { header: "Ledger", align: "right", cell: (a) => money(a.ledger) },
                  { header: "Difference", align: "right", cell: (a) => <span className={a.difference ? "text-red-700" : ""}>{money(a.difference)}</span> },
                ]}
              />
            </>
          )}
        </QueryState>
      )}
      {tab === "allowances" && (
        <QueryState query={allowances}>
          {(c) => (
            <>
              <div className="mb-4 grid gap-4 sm:grid-cols-4">
                <Stat label="Wear and tear allowances" value={money(c.allowances)} />
                <Stat label="Balancing charges" value={money(c.balancingCharges)} />
                <Stat label="Temporary difference" value={money(c.temporaryDifference)} />
                <Stat label={`Deferred tax at ${c.taxRatePercent}%`} value={money(c.deferredTaxLiability)} />
              </div>
              <Table
                dense
                rows={c.assets}
                rowKey={(a) => a.assetId}
                columns={[
                  { header: "Asset", cell: (a) => `${a.number} ${a.name}`, footer: `Total (${c.currency})` },
                  { header: "Rate", align: "right", cell: (a) => `${a.ratePercent}%` },
                  { header: "Tax value b/f", align: "right", cell: (a) => money(a.openingValue) },
                  { header: "Additions", align: "right", cell: (a) => money(a.additions) },
                  { header: "Allowance", align: "right", cell: (a) => money(a.allowance), footer: money(c.allowances) },
                  { header: "Proceeds", align: "right", cell: (a) => money(a.disposalProceeds) },
                  { header: "Balancing charge", align: "right", cell: (a) => money(a.balancingCharge), footer: money(c.balancingCharges) },
                  { header: "Tax value c/f", align: "right", cell: (a) => money(a.closingValue), footer: money(c.closingValue) },
                  { header: "Carrying amount", align: "right", cell: (a) => money(a.carryingAmount), footer: money(c.carryingAmount) },
                  { header: "Difference", align: "right", cell: (a) => money(a.temporaryDifference), footer: money(c.temporaryDifference) },
                ]}
              />
            </>
          )}
        </QueryState>
      )}
      {tab === "maintenance" && (
        <QueryState query={maintenance}>
          {(m) => (
            <Table
              dense
              rows={m.assets}
              rowKey={(a) => a.assetId}
              empty="No maintenance or depreciation in these dates. Maintenance arrives from CMMS through the integration inbox."
              columns={[
                { header: "Asset", cell: (a) => `${a.number} ${a.name}`, footer: `Total (${m.currency})` },
                { header: "Tag", cell: (a) => a.tagNumber ?? "" },
                { header: "Category", cell: (a) => a.category },
                { header: "Jobs", align: "right", cell: (a) => a.jobs || "" },
                { header: "Last maintained", cell: (a) => (a.lastMaintained ? date(a.lastMaintained) : "") },
                { header: "Maintenance", align: "right", cell: (a) => money(a.maintenance), footer: money(m.maintenance) },
                { header: "Depreciation", align: "right", cell: (a) => money(a.depreciation), footer: money(m.depreciation) },
                { header: "Cost of ownership", align: "right", cell: (a) => money(a.costOfOwnership), footer: money(m.costOfOwnership) },
                { header: "Carrying amount", align: "right", cell: (a) => money(a.carryingAmount) },
                {
                  header: "Maintenance / carrying",
                  align: "right",
                  cell: (a) => (a.maintenanceToCarryingPercent === null ? "" : `${a.maintenanceToCarryingPercent.toFixed(1)}%`),
                },
              ]}
            />
          )}
        </QueryState>
      )}
    </>
  );
}
