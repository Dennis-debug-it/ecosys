import { Feature, useEntitlements } from "../api/entitlements";
import { useCompanyQuery } from "../api/hooks";
import type { IsoDate } from "../api/types";
import { Select } from "./ui";

export type DimensionType = "CostCentre" | "Department" | "Project";
export type ProjectStatus = "Planned" | "Active" | "Completed" | "Closed";
export type ProjectKind = "Project" | "Contract" | "WorkOrder";

export interface Dimension {
  id: string;
  type: DimensionType;
  code: string;
  name: string;
  parentId: string | null;
  managerUserId: string | null;
  isActive: boolean;
  customerId: string | null;
  startDate: IsoDate | null;
  endDate: IsoDate | null;
  contractValue: number | null;
  projectStatus: ProjectStatus | null;
  projectKind?: ProjectKind | null;
  estimatedTotalCost?: number | null;
}

export const dimensionTypes: { type: DimensionType; label: string; key: "costCentreId" | "departmentId" | "projectId" }[] = [
  { type: "CostCentre", label: "Cost centre", key: "costCentreId" },
  { type: "Department", label: "Department", key: "departmentId" },
  { type: "Project", label: "Project", key: "projectId" },
];

export interface LineDimensions {
  costCentreId?: string | null;
  departmentId?: string | null;
  projectId?: string | null;
}

export function useDimensions() {
  return useCompanyQuery<Dimension[]>("dimensions", "/dimensions");
}

/** Whether the company's edition tags lines with cost centres, departments and projects. */
export function useDimensionsEnabled(): boolean {
  return useEntitlements().has(Feature.Dimensions);
}

export function DimensionSelect({
  type,
  value,
  onChange,
  label,
  emptyLabel = "None",
}: {
  type: DimensionType;
  value: string;
  onChange: (value: string) => void;
  label?: string;
  emptyLabel?: string;
}) {
  const dims = useDimensions();
  const options = (dims.data ?? []).filter((d) => d.type === type && (d.isActive || d.id === value));
  return (
    <Select aria-label={label ?? type} value={value} onChange={(e) => onChange(e.target.value)}>
      <option value="">{emptyLabel}</option>
      {options.map((d) => (
        <option key={d.id} value={d.id}>
          {d.code} {d.name}
        </option>
      ))}
    </Select>
  );
}

/** Three compact pickers for a line, shown only where the edition includes dimensions. */
export function LineDimensionPickers({ value, onChange, line }: { value: LineDimensions; onChange: (patch: LineDimensions) => void; line?: number }) {
  const dims = useDimensions();
  const types = dimensionTypes.filter((t) => (dims.data ?? []).some((d) => d.type === t.type && d.isActive));
  if (types.length === 0) return null;
  return (
    <div className="mt-1 grid gap-1" style={{ gridTemplateColumns: `repeat(${types.length}, minmax(0, 1fr))` }}>
      {types.map((t) => (
        <DimensionSelect
          key={t.type}
          type={t.type}
          label={`${t.label}${line !== undefined ? `, line ${line + 1}` : ""}`}
          emptyLabel={t.label}
          value={value[t.key] ?? ""}
          onChange={(v) => onChange({ [t.key]: v || null })}
        />
      ))}
    </div>
  );
}

export function dimensionLabel(dims: Dimension[] | undefined, id: string | null | undefined): string {
  if (!id) return "";
  const d = dims?.find((x) => x.id === id);
  return d ? `${d.code} ${d.name}` : "";
}
