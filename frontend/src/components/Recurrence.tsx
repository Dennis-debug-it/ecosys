import type { IsoDate } from "../api/types";
import { humanize } from "../lib/format";
import { Field, Input, Select } from "./ui";

export type RecurrenceFrequency = "Weekly" | "Monthly" | "Quarterly" | "Yearly";
export type RecurringStatus = "Draft" | "Active" | "Paused" | "Completed";

export interface Schedule {
  frequency: RecurrenceFrequency;
  interval: number;
  startDate: IsoDate;
  endDate: IsoDate | null;
  occurrences: number | null;
}

const units: Record<RecurrenceFrequency, [string, string]> = {
  Weekly: ["week", "weeks"],
  Monthly: ["month", "months"],
  Quarterly: ["quarter", "quarters"],
  Yearly: ["year", "years"],
};

export function describeSchedule(s: Schedule): string {
  const [one, many] = units[s.frequency];
  const every = s.interval === 1 ? `Every ${one}` : `Every ${s.interval} ${many}`;
  const until = s.occurrences ? `, ${s.occurrences} times` : s.endDate ? `, until ${s.endDate}` : "";
  return `${every} from ${s.startDate}${until}`;
}

/** Frequency, interval, start and an optional end (a date or a number of occurrences). */
export function ScheduleFields({ value, onChange }: { value: Schedule; onChange: (value: Schedule) => void }) {
  const set = (patch: Partial<Schedule>) => onChange({ ...value, ...patch });
  return (
    <div className="grid grid-cols-2 gap-4 sm:grid-cols-5">
      <Field label="Repeats">
        {(id) => (
          <Select id={id} value={value.frequency} onChange={(e) => set({ frequency: e.target.value as RecurrenceFrequency })}>
            {(Object.keys(units) as RecurrenceFrequency[]).map((f) => (
              <option key={f} value={f}>
                {humanize(f)}
              </option>
            ))}
          </Select>
        )}
      </Field>
      <Field label="Every" hint={units[value.frequency][1]}>
        {(id) => <Input id={id} type="number" min={1} max={52} value={value.interval} onChange={(e) => set({ interval: Number(e.target.value) || 1 })} />}
      </Field>
      <Field label="First date">{(id) => <Input id={id} type="date" value={value.startDate} onChange={(e) => set({ startDate: e.target.value })} required />}</Field>
      <Field label="End date" hint="Optional">
        {(id) => <Input id={id} type="date" value={value.endDate ?? ""} onChange={(e) => set({ endDate: e.target.value || null, occurrences: null })} />}
      </Field>
      <Field label="Or number of times" hint="Optional">
        {(id) => (
          <Input
            id={id}
            type="number"
            min={1}
            value={value.occurrences ?? ""}
            onChange={(e) => set({ occurrences: e.target.value ? Number(e.target.value) : null, endDate: null })}
          />
        )}
      </Field>
    </div>
  );
}
