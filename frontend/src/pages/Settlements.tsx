import { useState } from "react";
import { Link, useNavigate, useParams, useSearchParams } from "react-router";
import { api } from "../api/client";
import { accountLabel, byId, useAccounts, useAction, useCompanyId, useCompanyPath, useCompanyQuery, useParties } from "../api/hooks";
import type { Paged, PaymentMethod, Settlement, TradeDocument, TradeLedger } from "../api/types";
import { Permission, useSession } from "../auth/session";
import { AccountSelect, PartySelect } from "../components/pickers";
import { Attachments } from "../components/Attachments";
import { Table } from "../components/Table";
import { AmountInput, Button, Card, ErrorMessage, Field, Input, PageHeader, QueryState, Select, StatusBadge } from "../components/ui";
import { date, humanize, money, parseAmount, sum, today } from "../lib/format";
import { Info, Pager } from "./Journals";
import { documentType, settlementResource } from "./trade";

const methods: PaymentMethod[] = ["BankTransfer", "MPesa", "Cheque", "Cash", "Card", "Other"];

export function Settlements({ ledger }: { ledger: TradeLedger }) {
  const companyId = useCompanyId();
  const navigate = useNavigate();
  const { can } = useSession();
  const [params, setParams] = useSearchParams();
  const page = Number(params.get("page") ?? 1);
  const status = params.get("status") ?? "";
  const resource = settlementResource(ledger);
  const parties = useParties(ledger);
  const accounts = useAccounts();
  const list = useCompanyQuery<Paged<Settlement>>("settlements", `/${resource}`, { status: status || undefined, page, pageSize: 50 });
  const partyMap = byId(parties.data);
  const accountMap = byId(accounts.data);
  const receipts = ledger === "Receivables";

  return (
    <>
      <PageHeader
        title={receipts ? "Receipts" : "Payments"}
        description={receipts ? "Money received from customers, allocated to their invoices." : "Payments to suppliers are prepared, submitted, and approved by someone else before they post."}
        actions={
          <>
            <Select aria-label="Status" value={status} onChange={(e) => setParams(e.target.value ? { status: e.target.value } : {})} className="w-40">
              <option value="">All statuses</option>
              {!receipts && <option>Draft</option>}
              {!receipts && <option>Submitted</option>}
              <option>Posted</option>
              <option>Voided</option>
            </Select>
            {can(receipts ? Permission.ReceivablesManage : Permission.PayablesManage) && (
              <Button onClick={() => navigate(`/c/${companyId}/${resource}/new`)}>{receipts ? "New receipt" : "New payment"}</Button>
            )}
          </>
        }
      />
      <QueryState query={list}>
        {(data) => (
          <>
            <Table
              rows={data.items}
              rowKey={(s) => s.id}
              onRowClick={(s) => navigate(`/c/${companyId}/${resource}/${s.id}`)}
              columns={[
                { header: "Number", cell: (s) => s.number ?? <span className="text-slate-400">Draft</span> },
                { header: "Date", cell: (s) => date(s.date) },
                { header: receipts ? "Customer" : "Supplier", cell: (s) => partyMap.get(s.partyId)?.name },
                { header: "Account", cell: (s) => accountMap.get(s.bankAccountId)?.name },
                { header: "Method", cell: (s) => humanize(s.method) },
                { header: "Amount", align: "right", cell: (s) => `${s.currencyCode} ${money(s.total)}` },
                { header: "Unallocated", align: "right", cell: (s) => (s.unallocated ? money(s.unallocated) : "") },
                { header: "Status", cell: (s) => <StatusBadge status={s.status} /> },
              ]}
            />
            <Pager page={data.page} pageSize={data.pageSize} total={data.total} onPage={(p) => setParams({ page: String(p) })} />
          </>
        )}
      </QueryState>
    </>
  );
}

export function SettlementForm({ ledger }: { ledger: TradeLedger }) {
  const path = useCompanyPath();
  const companyId = useCompanyId();
  const navigate = useNavigate();
  const [params] = useSearchParams();
  const resource = settlementResource(ledger);
  const receipts = ledger === "Receivables";
  const [header, setHeader] = useState({
    partyId: params.get("partyId") ?? "",
    date: today(),
    bankAccountId: "",
    method: (receipts ? "MPesa" : "BankTransfer") as PaymentMethod,
    cashAmount: "",
    reference: "",
  });
  const [allocations, setAllocations] = useState<Record<string, string>>({});
  const open = useCompanyQuery<Paged<TradeDocument>>(
    "open-documents",
    `/${documentType(ledger, "Invoice").resource}`,
    { partyId: header.partyId, outstandingOnly: true, pageSize: 200 },
    !!header.partyId,
  );
  const allocated = sum(Object.values(allocations).map((v) => parseAmount(v) || 0));
  const openDocs = (open.data?.items ?? []).slice().sort((a, b) => a.dueDate.localeCompare(b.dueDate));

  const save = useAction(
    () =>
      api.post<Settlement>(path(`/${resource}`), {
        partyId: header.partyId,
        date: header.date,
        bankAccountId: header.bankAccountId,
        method: header.method,
        cashAmount: header.cashAmount ? parseAmount(header.cashAmount) : null,
        reference: header.reference || null,
        allocations: Object.entries(allocations)
          .map(([documentId, amount]) => ({ documentId, amount: parseAmount(amount) }))
          .filter((a) => a.amount > 0),
      }),
    (s) => navigate(`/c/${companyId}/${resource}/${s.id}`),
  );

  return (
    <>
      <PageHeader
        title={receipts ? "New receipt" : "New payment"}
        description={
          receipts
            ? "Posts at once. Withholding VAT deducted by an agent customer is recorded automatically; leave the amount blank to receive the allocations in full."
            : "Saved as a draft for approval. Withholding tax is deducted automatically from the supplier's settings."
        }
      />
      <form
        className="space-y-4"
        onSubmit={(e) => {
          e.preventDefault();
          save.mutate();
        }}
      >
        <Card>
          <div className="grid grid-cols-1 gap-4 sm:grid-cols-3">
            <Field label={receipts ? "Customer" : "Supplier"}>
              {(id) => (
                <PartySelect
                  id={id}
                  ledger={ledger}
                  value={header.partyId}
                  onChange={(v) => {
                    setHeader({ ...header, partyId: v });
                    setAllocations({});
                  }}
                  required
                />
              )}
            </Field>
            <Field label="Date">{(id) => <Input id={id} type="date" value={header.date} onChange={(e) => setHeader({ ...header, date: e.target.value })} required />}</Field>
            <Field label={receipts ? "Received into" : "Paid from"}>
              {(id) => (
                <AccountSelect
                  id={id}
                  value={header.bankAccountId}
                  onChange={(v) => setHeader({ ...header, bankAccountId: v })}
                  filter={(a) => a.category === "CashAndBank"}
                  placeholder="Choose a bank, M-Pesa or cash account"
                  required
                />
              )}
            </Field>
            <Field label="Method">
              {(id) => (
                <Select id={id} value={header.method} onChange={(e) => setHeader({ ...header, method: e.target.value as PaymentMethod })}>
                  {methods.map((m) => (
                    <option key={m} value={m}>
                      {m === "MPesa" ? "M-Pesa" : humanize(m)}
                    </option>
                  ))}
                </Select>
              )}
            </Field>
            <Field label={receipts ? "Amount received" : "Amount paid"} hint="Blank: the allocations less withholding">
              {(id) => <AmountInput id={id} value={header.cashAmount} onChange={(e) => setHeader({ ...header, cashAmount: e.target.value })} />}
            </Field>
            <Field label="Reference" hint={receipts ? "M-Pesa code, cheque or bank reference" : "Bank or cheque reference"}>
              {(id) => <Input id={id} value={header.reference} onChange={(e) => setHeader({ ...header, reference: e.target.value })} />}
            </Field>
          </div>
        </Card>
        {header.partyId && (
          <Card
            title={receipts ? "Allocate to invoices" : "Allocate to bills"}
            actions={
              <Button
                variant="ghost"
                onClick={() => setAllocations(Object.fromEntries(openDocs.map((d) => [d.id, String(d.outstanding)])))}
              >
                Settle all in full
              </Button>
            }
          >
            <QueryState query={open}>
              {() => (
                <Table
                  dense
                  rows={openDocs}
                  rowKey={(d) => d.id}
                  empty="Nothing outstanding. The whole amount will be held on account."
                  columns={[
                    { header: "Number", cell: (d) => d.number },
                    { header: "Date", cell: (d) => date(d.date) },
                    { header: "Due", cell: (d) => date(d.dueDate) },
                    { header: "Reference", cell: (d) => d.reference },
                    { header: "Outstanding", align: "right", cell: (d) => money(d.outstanding) },
                    {
                      header: "Allocate",
                      align: "right",
                      cell: (d) => (
                        <AmountInput
                          aria-label={`Allocate to ${d.number}`}
                          className="w-36"
                          value={allocations[d.id] ?? ""}
                          onChange={(e) => setAllocations({ ...allocations, [d.id]: e.target.value })}
                        />
                      ),
                      footer: money(allocated),
                    },
                  ]}
                />
              )}
            </QueryState>
          </Card>
        )}
        <ErrorMessage error={save.error} />
        <div className="flex justify-end gap-2">
          <Button variant="secondary" onClick={() => navigate(-1)}>
            Cancel
          </Button>
          <Button type="submit" busy={save.isPending}>
            {receipts ? "Post receipt" : "Save draft"}
          </Button>
        </div>
      </form>
    </>
  );
}

export function SettlementDetail({ ledger }: { ledger: TradeLedger }) {
  const { settlementId } = useParams();
  const path = useCompanyPath();
  const companyId = useCompanyId();
  const navigate = useNavigate();
  const { can } = useSession();
  const resource = settlementResource(ledger);
  const parties = useParties(ledger);
  const accounts = useAccounts();
  const settlement = useCompanyQuery<Settlement>("settlement", `/${resource}/${settlementId}`);
  const allocations = useCompanyQuery<{ id: string; targetDocumentId: string; date: string; amount: number; exchangeDifference: number; reversedDate: string | null }[]>(
    "settlement-allocations",
    `/${resource}/${settlementId}/allocations`,
  );
  const [voiding, setVoiding] = useState({ open: false, reason: "", date: today() });
  const act = useAction((action: string) => api.post<Settlement>(path(`/${resource}/${settlementId}/${action}`)));
  const remove = useAction(() => api.delete(path(`/${resource}/${settlementId}`)), () => navigate(`/c/${companyId}/${resource}`));
  const doVoid = useAction(() => api.post<Settlement>(path(`/${resource}/${settlementId}/void`), { reason: voiding.reason, date: voiding.date }));
  const receipts = ledger === "Receivables";
  const docResource = documentType(ledger, "Invoice").resource;

  return (
    <QueryState query={settlement}>
      {(s) => (
        <>
          <PageHeader
            title={`${receipts ? "Receipt" : "Payment"} ${s.number ?? "(draft)"}`}
            description={byId(parties.data).get(s.partyId)?.name}
            actions={
              <>
                {s.status === "Draft" && (
                  <>
                    <Button variant="danger" busy={remove.isPending} onClick={() => remove.mutate()}>
                      Delete draft
                    </Button>
                    <Button busy={act.isPending} onClick={() => act.mutate("submit")}>
                      Submit for approval
                    </Button>
                  </>
                )}
                {s.status === "Submitted" && (
                  <>
                    <Button variant="secondary" busy={act.isPending} onClick={() => act.mutate("return")}>
                      Return to draft
                    </Button>
                    {can(Permission.PayablesApprove) && (
                      <Button busy={act.isPending} onClick={() => act.mutate("post")}>
                        Approve and post
                      </Button>
                    )}
                  </>
                )}
                {s.status === "Posted" && (
                  <Button variant="danger" onClick={() => setVoiding({ ...voiding, open: !voiding.open })}>
                    Void…
                  </Button>
                )}
              </>
            }
          />
          <ErrorMessage error={act.error ?? remove.error ?? doVoid.error} />
          {voiding.open && (
            <Card title="Void" className="my-4">
              <form
                className="flex flex-wrap items-end gap-3"
                onSubmit={(e) => {
                  e.preventDefault();
                  doVoid.mutate();
                }}
              >
                <Field label="Reversal date">{(id) => <Input id={id} type="date" value={voiding.date} onChange={(e) => setVoiding({ ...voiding, date: e.target.value })} required />}</Field>
                <Field label="Reason" className="min-w-80 flex-1">
                  {(id) => <Input id={id} value={voiding.reason} onChange={(e) => setVoiding({ ...voiding, reason: e.target.value })} required />}
                </Field>
                <Button type="submit" variant="danger" busy={doVoid.isPending}>
                  Void
                </Button>
              </form>
            </Card>
          )}
          <dl className="my-4 grid grid-cols-2 gap-4 text-sm sm:grid-cols-5">
            <Info label="Status" value={<StatusBadge status={s.status} />} />
            <Info label="Date" value={date(s.date)} />
            <Info label={receipts ? "Received into" : "Paid from"} value={accountLabel(byId(accounts.data).get(s.bankAccountId))} />
            <Info label="Method" value={humanize(s.method)} />
            <Info label="Reference" value={s.reference} />
            <Info label={receipts ? "Cash received" : "Cash paid"} value={`${s.currencyCode} ${money(s.cashAmount)}`} />
            <Info label="Withholding" value={s.withholdingAmount ? money(s.withholdingAmount) : null} />
            <Info label="Total settled" value={money(s.total)} />
            <Info label="Unallocated" value={money(s.unallocated)} />
            <Info label="Entered by" value={s.createdBy} />
          </dl>
          <h2 className="mb-2 text-sm font-semibold">Allocations</h2>
          <QueryState query={allocations}>
            {(rows) => (
              <Table
                dense
                rows={rows}
                rowKey={(a) => a.id}
                empty="Not allocated yet."
                columns={[
                  { header: "Date", cell: (a) => date(a.date) },
                  {
                    header: "Document",
                    cell: (a) => (
                      <Link className="text-brand-700 hover:underline" to={`/c/${companyId}/${docResource}/${a.targetDocumentId}`}>
                        Open
                      </Link>
                    ),
                  },
                  { header: "Amount", align: "right", cell: (a) => money(a.amount) },
                  { header: "Exchange difference", align: "right", cell: (a) => (a.exchangeDifference ? money(a.exchangeDifference) : "") },
                  { header: "", cell: (a) => (a.reversedDate ? `Reversed ${date(a.reversedDate)}` : "") },
                ]}
              />
            )}
          </QueryState>
          <div className="mt-6">
            <Attachments entityType="settlements" entityId={s.id} />
          </div>
        </>
      )}
    </QueryState>
  );
}
