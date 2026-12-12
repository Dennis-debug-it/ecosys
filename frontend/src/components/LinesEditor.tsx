import type { ReactNode } from "react";
import { Button } from "./ui";

/** An editable list of lines with add and remove; the caller renders each line's fields. */
export function LinesEditor<T>({
  lines,
  onChange,
  blank,
  headers,
  renderLine,
  footer,
}: {
  lines: T[];
  onChange: (lines: T[]) => void;
  blank: () => T;
  headers: { label: string; className?: string }[];
  renderLine: (line: T, update: (patch: Partial<T>) => void, index: number) => ReactNode[];
  footer?: ReactNode;
}) {
  return (
    <div className="overflow-x-auto rounded-lg ring-1 ring-slate-200">
      <table className="min-w-full text-sm">
        <thead className="bg-slate-50">
          <tr>
            {headers.map((h) => (
              <th key={h.label} className={`px-2 py-2 text-left font-medium text-slate-600 ${h.className ?? ""}`}>
                {h.label}
              </th>
            ))}
            <th className="w-10" />
          </tr>
        </thead>
        <tbody>
          {lines.map((line, index) => (
            <tr key={index} className="border-t border-slate-100 align-top">
              {renderLine(line, (patch) => onChange(lines.map((l, i) => (i === index ? { ...l, ...patch } : l))), index).map((cell, i) => (
                <td key={i} className="px-2 py-1.5">
                  {cell}
                </td>
              ))}
              <td className="px-1 py-1.5">
                <button
                  type="button"
                  aria-label={`Remove line ${index + 1}`}
                  className="rounded p-1 text-slate-400 hover:bg-slate-100 hover:text-red-600 disabled:opacity-30"
                  disabled={lines.length === 1}
                  onClick={() => onChange(lines.filter((_, i) => i !== index))}
                >
                  ✕
                </button>
              </td>
            </tr>
          ))}
        </tbody>
        {footer}
      </table>
      <div className="border-t border-slate-100 bg-white px-2 py-2">
        <Button variant="ghost" onClick={() => onChange([...lines, blank()])}>
          + Add line
        </Button>
      </div>
    </div>
  );
}
