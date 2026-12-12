import { useState } from "react";
import { download } from "../api/client";
import { useCompanyPath } from "../api/hooks";
import { Button, ErrorMessage } from "./ui";

export type ExportReport =
  | "trial-balance"
  | "profit-and-loss"
  | "balance-sheet"
  | "cash-flow"
  | "ageing"
  | "vat-return"
  | "withholdings"
  | "account-ledger";

/** PDF and Excel downloads of a report, with the same dates as on screen. */
export function ExportButtons({ report, query }: { report: ExportReport; query: Record<string, string | undefined> }) {
  const path = useCompanyPath();
  const [busy, setBusy] = useState<string | null>(null);
  const [error, setError] = useState<unknown>(null);
  const run = async (format: "pdf" | "xlsx") => {
    setBusy(format);
    setError(null);
    try {
      await download(path(`/exports/${report}.${format}`), query, `${report}.${format}`);
    } catch (e) {
      setError(e);
    } finally {
      setBusy(null);
    }
  };
  return (
    <div className="flex flex-col items-end gap-1 self-end">
      <div className="flex gap-2">
        <Button variant="secondary" busy={busy === "pdf"} onClick={() => void run("pdf")}>
          PDF
        </Button>
        <Button variant="secondary" busy={busy === "xlsx"} onClick={() => void run("xlsx")}>
          Excel
        </Button>
      </div>
      {error ? <ErrorMessage error={error} /> : null}
    </div>
  );
}
