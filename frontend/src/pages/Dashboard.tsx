import { Link } from "react-router";
import { useCompany, useCompanyId, useCompanyQuery } from "../api/hooks";
import type { AgeingReport, CashPosition, EtimsQueueStatus, Journal, Paged, TradeDocument } from "../api/types";
import { Card, ErrorMessage, Loading } from "../components/ui";
import { money, today } from "../lib/format";

function Stat({ label, value, to, note }: { label: string; value: string; to: string; note?: string }) {
  return (
    <Link to={to} className="block rounded-lg bg-white p-4 shadow-sm ring-1 ring-slate-200 hover:ring-brand-600">
      <p className="text-xs font-medium text-slate-500">{label}</p>
      <p className="mt-1 text-2xl font-semibold tabular-nums">{value}</p>
      {note && <p className="mt-1 text-xs text-slate-500">{note}</p>}
    </Link>
  );
}

export function Dashboard() {
  const companyId = useCompanyId();
  const company = useCompany();
  const asOf = today();
  const base = company.data?.baseCurrency ?? "";
  const q = useCompanyQuery;

  const cash = q<CashPosition>("cash-position", "/bank-accounts/position", { asOf });
  const ar = q<AgeingReport>("ageing", "/receivables/ageing", { asOf });
  const ap = q<AgeingReport>("ageing-ap", "/payables/ageing", { asOf });
  const etims = q<EtimsQueueStatus>("etims-status", "/etims/status");
  const journals = q<Paged<Journal>>("journals", "/journals", { status: "Submitted" });
  const bills = q<Paged<TradeDocument>>("bills", "/bills", { status: "Submitted" });

  const overdue = (r?: AgeingReport) =>
    r ? r.baseTotals.days1To30 + r.baseTotals.days31To60 + r.baseTotals.days61To90 + r.baseTotals.over90 : 0;
  const error = cash.error ?? ar.error ?? ap.error;

  return (
    <div className="space-y-6">
      <div>
        <h1 className="text-xl font-semibold">Overview</h1>
        <p className="text-sm text-slate-600">As at today, in {base}.</p>
      </div>
      <ErrorMessage error={error} />
      {cash.isPending || ar.isPending || ap.isPending ? (
        <Loading />
      ) : (
        <div className="grid grid-cols-1 gap-4 sm:grid-cols-2 xl:grid-cols-4">
          <Stat label="Cash and bank" value={money(cash.data?.totalBase)} to={`/c/${companyId}/bank-accounts`} note={`${cash.data?.accounts.length ?? 0} account${cash.data?.accounts.length === 1 ? "" : "s"}`} />
          <Stat label="Customers owe" value={money(ar.data?.baseTotals.balance)} to={`/c/${companyId}/receivables/ageing`} note={`${money(overdue(ar.data))} overdue`} />
          <Stat label="Owed to suppliers" value={money(ap.data?.baseTotals.balance)} to={`/c/${companyId}/payables/ageing`} note={`${money(overdue(ap.data))} overdue`} />
          <Stat
            label="eTIMS queue"
            value={String(etims.data?.pending ?? 0)}
            to={`/c/${companyId}/etims`}
            note={etims.data?.needsAttention ? `${etims.data.needsAttention} need attention` : "invoices awaiting signature"}
          />
        </div>
      )}
      <div className="grid grid-cols-1 gap-4 lg:grid-cols-2">
        <Card title="Waiting for approval">
          <ul className="divide-y divide-slate-100 text-sm">
            <li className="flex justify-between py-2">
              <Link className="text-brand-700 hover:underline" to={`/c/${companyId}/journals?status=Submitted`}>
                Manual journals
              </Link>
              <span className="tabular-nums">{journals.data?.total ?? "…"}</span>
            </li>
            <li className="flex justify-between py-2">
              <Link className="text-brand-700 hover:underline" to={`/c/${companyId}/bills?status=Submitted`}>
                Supplier bills
              </Link>
              <span className="tabular-nums">{bills.data?.total ?? "…"}</span>
            </li>
          </ul>
        </Card>
        <Card title="Cash position">
          <ul className="divide-y divide-slate-100 text-sm">
            {(cash.data?.accounts ?? []).map((a) => (
              <li key={a.bankAccountId} className="flex justify-between py-2">
                <span>
                  {a.code} {a.name}
                </span>
                <span className="tabular-nums">
                  {a.currencyCode} {money(a.balance)}
                </span>
              </li>
            ))}
            {cash.data?.accounts.length === 0 && <li className="py-2 text-slate-500">No bank accounts yet.</li>}
          </ul>
        </Card>
      </div>
    </div>
  );
}
