import { useState } from "react";
import { useNavigate, useParams } from "react-router";
import { api } from "../api/client";
import { useAction, useCompany, useCompanyId, useCompanyPath, useCompanyQuery, useParties } from "../api/hooks";
import type { Party, PartyStatement, TradeLedger } from "../api/types";
import { Permission, useSession } from "../auth/session";
import { Attachments } from "../components/Attachments";
import { TaxSelect } from "../components/pickers";
import { Table } from "../components/Table";
import { AmountInput, Badge, Button, Card, ErrorMessage, Field, Input, PageHeader, QueryState } from "../components/ui";
import { date, money, moneyOrBlank, parseAmount, startOfYear, today } from "../lib/format";
import { Info } from "./Journals";
import { partyResource } from "./trade";

export function Parties({ ledger }: { ledger: TradeLedger }) {
  const companyId = useCompanyId();
  const navigate = useNavigate();
  const parties = useParties(ledger);
  const { can } = useSession();
  const [adding, setAdding] = useState(false);
  const [search, setSearch] = useState("");
  const customers = ledger === "Receivables";
  const manage = can(customers ? Permission.ReceivablesManage : Permission.PayablesManage);
  const rows = (parties.data ?? []).filter((p) => `${p.code} ${p.name} ${p.taxPin ?? ""}`.toLowerCase().includes(search.toLowerCase()));

  return (
    <>
      <PageHeader
        title={customers ? "Customers" : "Suppliers"}
        actions={
          <>
            <Input aria-label="Search" placeholder="Search code, name or PIN" value={search} onChange={(e) => setSearch(e.target.value)} className="w-64" />
            {manage && <Button onClick={() => setAdding(!adding)}>{customers ? "New customer" : "New supplier"}</Button>}
          </>
        }
      />
      {adding && <NewParty ledger={ledger} onDone={() => setAdding(false)} />}
      <QueryState query={parties}>
        {() => (
          <Table
            rows={rows}
            rowKey={(p) => p.id}
            onRowClick={(p) => navigate(`/c/${companyId}/${partyResource(ledger)}/${p.id}`)}
            columns={[
              { header: "Code", cell: (p) => <span className="font-medium">{p.code}</span> },
              { header: "Name", cell: (p) => p.name },
              { header: "KRA PIN", cell: (p) => p.taxPin },
              { header: "Currency", cell: (p) => p.currencyCode },
              { header: "Terms", align: "right", cell: (p) => `${p.paymentTermsDays} days` },
              ...(customers ? [{ header: "Credit limit", align: "right" as const, cell: (p: Party) => moneyOrBlank(p.creditLimit) }] : []),
              { header: "", cell: (p) => !p.isActive && <Badge>Inactive</Badge> },
            ]}
          />
        )}
      </QueryState>
    </>
  );
}

function NewParty({ ledger, onDone }: { ledger: TradeLedger; onDone: () => void }) {
  const path = useCompanyPath();
  const company = useCompany();
  const customers = ledger === "Receivables";
  const [form, setForm] = useState({ code: "", name: "", currencyCode: "", paymentTermsDays: "30", taxPin: "", email: "", phone: "", creditLimit: "", withholding: "" });
  const set = (key: keyof typeof form) => (e: { target: { value: string } }) => setForm({ ...form, [key]: e.target.value });
  const save = useAction(
    () =>
      api.post<Party>(path(`/${partyResource(ledger)}`), {
        code: form.code,
        name: form.name,
        currencyCode: form.currencyCode || null,
        paymentTermsDays: Number(form.paymentTermsDays),
        taxPin: form.taxPin || null,
        email: form.email || null,
        phone: form.phone || null,
        creditLimit: form.creditLimit ? parseAmount(form.creditLimit) : null,
        withholdingVatTaxCodeId: customers && form.withholding ? form.withholding : null,
        withholdingIncomeTaxCodeId: !customers && form.withholding ? form.withholding : null,
      }),
    onDone,
  );

  return (
    <Card title={customers ? "New customer" : "New supplier"} className="mb-6">
      <form
        className="grid grid-cols-1 gap-4 sm:grid-cols-4"
        onSubmit={(e) => {
          e.preventDefault();
          save.mutate();
        }}
      >
        <Field label="Code">{(id) => <Input id={id} value={form.code} onChange={set("code")} required />}</Field>
        <Field label="Name" className="sm:col-span-2">{(id) => <Input id={id} value={form.name} onChange={set("name")} required />}</Field>
        <Field label="Currency" hint={`Blank for ${company.data?.baseCurrency ?? "base currency"}`}>
          {(id) => <Input id={id} value={form.currencyCode} maxLength={3} onChange={(e) => setForm({ ...form, currencyCode: e.target.value.toUpperCase() })} />}
        </Field>
        <Field label="KRA PIN">{(id) => <Input id={id} value={form.taxPin} onChange={set("taxPin")} />}</Field>
        <Field label="Email">{(id) => <Input id={id} type="email" value={form.email} onChange={set("email")} />}</Field>
        <Field label="Phone">{(id) => <Input id={id} value={form.phone} onChange={set("phone")} />}</Field>
        <Field label="Payment terms (days)">{(id) => <Input id={id} type="number" min={0} value={form.paymentTermsDays} onChange={set("paymentTermsDays")} required />}</Field>
        {customers && <Field label="Credit limit">{(id) => <AmountInput id={id} value={form.creditLimit} onChange={set("creditLimit")} />}</Field>}
        <Field label={customers ? "Withholds VAT (agent)" : "Withholding income tax"} hint={customers ? "Customer deducts withholding VAT when paying." : "Deducted when you pay."}>
          {(id) => (
            <TaxSelect id={id} value={form.withholding} onChange={(v) => setForm({ ...form, withholding: v })} kinds={customers ? ["WithholdingVat"] : ["WithholdingIncomeTax"]} />
          )}
        </Field>
        <div className="flex items-end justify-end gap-2 sm:col-span-4">
          <Button variant="secondary" onClick={onDone}>
            Cancel
          </Button>
          <Button type="submit" busy={save.isPending}>
            Save
          </Button>
        </div>
        <div className="sm:col-span-4">
          <ErrorMessage error={save.error} />
        </div>
      </form>
    </Card>
  );
}

export function PartyDetail({ ledger }: { ledger: TradeLedger }) {
  const { partyId } = useParams();
  const [range, setRange] = useState({ from: startOfYear(today()), to: today() });
  const party = useCompanyQuery<Party>("party", `/${partyResource(ledger)}/${partyId}`);
  const statement = useCompanyQuery<PartyStatement>("statement", `/${partyResource(ledger)}/${partyId}/statement`, range);
  const path = useCompanyPath();
  const { can } = useSession();
  const email = useAction(() => api.post<{ to: string }>(path(`/customers/${partyId}/send-statement`), { from: range.from, to: range.to, email: null }));

  return (
    <QueryState query={party}>
      {(p) => (
        <>
          <PageHeader
            title={`${p.code} ${p.name}`}
            actions={
              <div className="flex items-end gap-2">
                <Field label="From">{(id) => <Input id={id} type="date" value={range.from} onChange={(e) => setRange({ ...range, from: e.target.value })} />}</Field>
                <Field label="To">{(id) => <Input id={id} type="date" value={range.to} onChange={(e) => setRange({ ...range, to: e.target.value })} />}</Field>
                <Button variant="secondary" onClick={() => window.print()}>
                  Print statement
                </Button>
                {ledger === "Receivables" && can(Permission.ReceivablesManage) && (
                  <Button variant="secondary" busy={email.isPending} onClick={() => email.mutate()}>
                    Email statement
                  </Button>
                )}
              </div>
            }
          />
          <dl className="mb-6 grid grid-cols-2 gap-4 text-sm sm:grid-cols-5">
            <Info label="KRA PIN" value={p.taxPin} />
            <Info label="Currency" value={p.currencyCode} />
            <Info label="Terms" value={`${p.paymentTermsDays} days`} />
            <Info label="Email" value={p.email} />
            {ledger === "Receivables" ? <Info label="Credit limit" value={moneyOrBlank(p.creditLimit)} /> : <Info label="Bank" value={p.bankName ? `${p.bankName} ${p.bankAccountNumber ?? ""}` : null} />}
          </dl>
          <ErrorMessage error={email.error} />
          {email.data && <p className="mb-3 text-sm text-emerald-700">Statement queued for {email.data.to}.</p>}
          <h2 className="mb-2 text-sm font-semibold">Statement</h2>
          <QueryState query={statement}>
            {(s) => (
              <Table
                dense
                rows={[{ kind: "opening" as const }, ...s.lines.map((line, i) => ({ kind: "line" as const, line, i }))]}
                rowKey={(r) => (r.kind === "opening" ? "opening" : String(r.i))}
                columns={[
                  { header: "Date", cell: (r) => date(r.kind === "opening" ? s.from : r.line.date) },
                  { header: "Type", cell: (r) => (r.kind === "opening" ? <em>Balance brought forward</em> : r.line.type) },
                  { header: "Number", cell: (r) => (r.kind === "opening" ? "" : r.line.number) },
                  { header: "Reference", cell: (r) => (r.kind === "opening" ? "" : r.line.reference) },
                  { header: "Debit", align: "right", cell: (r) => (r.kind === "opening" ? "" : moneyOrBlank(r.line.debit)) },
                  { header: "Credit", align: "right", cell: (r) => (r.kind === "opening" ? "" : moneyOrBlank(r.line.credit)) },
                  {
                    header: `Balance (${s.currencyCode})`,
                    align: "right",
                    cell: (r) => money(r.kind === "opening" ? s.openingBalance : r.line.balance),
                    footer: money(s.closingBalance),
                  },
                ]}
              />
            )}
          </QueryState>
          <div className="mt-6">
            <Attachments entityType="parties" entityId={p.id} title="Documents on file" />
          </div>
        </>
      )}
    </QueryState>
  );
}
