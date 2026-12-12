import type { ReactNode } from "react";
import { cx } from "./ui";

export interface Column<T> {
  header: string;
  cell: (row: T) => ReactNode;
  align?: "left" | "right" | "center";
  className?: string;
  footer?: ReactNode;
}

export function Table<T>({
  columns,
  rows,
  rowKey,
  onRowClick,
  empty = "Nothing to show.",
  dense,
}: {
  columns: Column<T>[];
  rows: T[];
  rowKey: (row: T) => string;
  onRowClick?: (row: T) => void;
  empty?: ReactNode;
  dense?: boolean;
}) {
  const hasFooter = columns.some((c) => c.footer !== undefined);
  const pad = dense ? "px-3 py-1.5" : "px-3 py-2";
  const align = (a?: string) => (a === "right" ? "text-right" : a === "center" ? "text-center" : "text-left");
  return (
    <div className="overflow-x-auto rounded-lg bg-white shadow-sm ring-1 ring-slate-200">
      <table className="min-w-full divide-y divide-slate-200 text-sm">
        <thead className="bg-slate-50">
          <tr>
            {columns.map((c) => (
              <th key={c.header} scope="col" className={cx(pad, "font-medium whitespace-nowrap text-slate-600", align(c.align))}>
                {c.header}
              </th>
            ))}
          </tr>
        </thead>
        <tbody className="divide-y divide-slate-100">
          {rows.length === 0 ? (
            <tr>
              <td colSpan={columns.length} className="px-3 py-8 text-center text-slate-500">
                {empty}
              </td>
            </tr>
          ) : (
            rows.map((row) => (
              <tr
                key={rowKey(row)}
                onClick={onRowClick ? () => onRowClick(row) : undefined}
                className={cx(onRowClick && "cursor-pointer hover:bg-slate-50")}
              >
                {columns.map((c) => (
                  <td key={c.header} className={cx(pad, align(c.align), c.align === "right" && "tabular-nums whitespace-nowrap", c.className)}>
                    {c.cell(row)}
                  </td>
                ))}
              </tr>
            ))
          )}
        </tbody>
        {hasFooter && rows.length > 0 && (
          <tfoot className="border-t-2 border-slate-300 bg-slate-50 font-semibold">
            <tr>
              {columns.map((c) => (
                <td key={c.header} className={cx(pad, align(c.align), "tabular-nums whitespace-nowrap")}>
                  {c.footer}
                </td>
              ))}
            </tr>
          </tfoot>
        )}
      </table>
    </div>
  );
}
