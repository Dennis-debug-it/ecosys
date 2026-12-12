import { useState } from "react";
import { Link, useNavigate, useParams, useSearchParams } from "react-router";
import { api } from "../api/client";
import {
  accountLabel,
  byId,
  useAccounts,
  useAction,
  useCompanyId,
  useCompanyPath,
  useCompanyQuery,
  useParties,
  useTaxCodes,
} from "../api/hooks";
import type {
  Paged,
  TaxCode,
  TradeDocument,
  TradeDocumentRequest,
} from "../api/types";
import { Permission, useSession } from "../auth/session";
import { Attachments } from "../components/Attachments";
import {
  type LineDimensions,
  LineDimensionPickers,
  useDimensionsEnabled,
} from "../components/Dimensions";
import { LinesEditor } from "../components/LinesEditor";
import { AccountSelect, PartySelect, TaxSelect } from "../components/pickers";
import {
  AccountSuggestions,
  applySuggestion,
} from "../components/AccountSuggestions";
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
  StatusBadge,
} from "../components/ui";
import { date, money, parseAmount, sum, today } from "../lib/format";
import { Info, Pager } from "./Journals";
import {
  type DocumentType,
  documentType,
  isCharge,
  partyResource,
} from "./trade";

export function Documents({ type }: { type: DocumentType }) {
  const companyId = useCompanyId();
  const navigate = useNavigate();
  const { can } = useSession();
  const [params, setParams] = useSearchParams();
  const status = params.get("status") ?? "";
  const outstandingOnly = params.get("outstanding") === "1";
  const page = Number(params.get("page") ?? 1);
  const parties = useParties(type.ledger);
  const docs = useCompanyQuery<Paged<TradeDocument>>(
    "documents",
    `/${type.resource}`,
    { status: status || undefined, outstandingOnly, page, pageSize: 50 },
  );
  const partyMap = byId(parties.data);
  const manage = can(
    type.ledger === "Receivables"
      ? Permission.ReceivablesManage
      : Permission.PayablesManage,
  );
  const setParam = (key: string, value: string) => {
    const next = new URLSearchParams(params);
    if (value) next.set(key, value);
    else next.delete(key);
    next.delete("page");
    setParams(next);
  };

  return (
    <>
      <PageHeader
        title={type.title}
        actions={
          <>
            <label className="flex items-center gap-2 text-sm text-slate-700">
              <input
                type="checkbox"
                checked={outstandingOnly}
                onChange={(e) =>
                  setParam("outstanding", e.target.checked ? "1" : "")
                }
              />
              Outstanding only
            </label>
            <Select
              aria-label="Status"
              value={status}
              onChange={(e) => setParam("status", e.target.value)}
              className="w-40"
            >
              <option value="">All statuses</option>
              <option>Draft</option>
              {type.ledger === "Payables" && <option>Submitted</option>}
              <option>Posted</option>
              <option>Voided</option>
            </Select>
            {manage && (
              <Button
                onClick={() => navigate(`/c/${companyId}/${type.resource}/new`)}
              >
                New {type.single.toLowerCase()}
              </Button>
            )}
          </>
        }
      />
      <QueryState query={docs}>
        {(data) => (
          <>
            <Table
              rows={data.items}
              rowKey={(d) => d.id}
              onRowClick={(d) =>
                navigate(`/c/${companyId}/${type.resource}/${d.id}`)
              }
              columns={[
                {
                  header: "Number",
                  cell: (d) =>
                    d.number ?? <span className="text-slate-400">Draft</span>,
                },
                { header: "Date", cell: (d) => date(d.date) },
                {
                  header:
                    type.ledger === "Receivables" ? "Customer" : "Supplier",
                  cell: (d) => partyMap.get(d.partyId)?.name,
                },
                { header: "Reference", cell: (d) => d.reference },
                {
                  header: "Due",
                  cell: (d) => (isCharge(type.kind) ? date(d.dueDate) : ""),
                },
                {
                  header: "Total",
                  align: "right",
                  cell: (d) => `${d.currencyCode} ${money(d.total)}`,
                },
                {
                  header: "Outstanding",
                  align: "right",
                  cell: (d) =>
                    d.status === "Posted" ? money(d.outstanding) : "",
                },
                {
                  header: "Status",
                  cell: (d) => (
                    <span className="flex gap-1">
                      <StatusBadge status={d.status} />
                      {d.ledger === "Receivables" &&
                        d.etimsStatus !== "NotRequired" && (
                          <Badge
                            tone={
                              d.etimsStatus === "Signed"
                                ? "green"
                                : d.etimsStatus === "Rejected"
                                  ? "red"
                                  : "amber"
                            }
                          >
                            eTIMS {d.etimsStatus.toLowerCase()}
                          </Badge>
                        )}
                      {d.importBatchId && <Badge tone="blue">Migrated</Badge>}
                    </span>
                  ),
                },
              ]}
            />
            <Pager
              page={data.page}
              pageSize={data.pageSize}
              total={data.total}
              onPage={(p) => setParam("page", String(p))}
            />
          </>
        )}
      </QueryState>
    </>
  );
}

export interface DraftLine extends LineDimensions {
  accountId: string;
  description: string;
  quantity: string;
  unitPrice: string;
  discountPercent: string;
  taxCodeId: string;
}

export const blankLine = (): DraftLine => ({
  accountId: "",
  description: "",
  quantity: "1",
  unitPrice: "",
  discountPercent: "",
  taxCodeId: "",
});

/** The rate in force on a date, as the API applies it. */
export function rateOn(tax: TaxCode | undefined, on: string): number {
  if (!tax) return 0;
  const rates = tax.rates
    .filter((r) => r.effectiveFrom <= on)
    .sort((a, b) => b.effectiveFrom.localeCompare(a.effectiveFrom));
  return rates[0]?.ratePercent ?? 0;
}

const round2 = (v: number) =>
  (Math.sign(v) * Math.round(Math.abs(v) * 100)) / 100;

/** Line net and VAT, rounded per line half away from zero, as the API and eTIMS calculate them. */
export function lineAmounts(
  line: { quantity: string; unitPrice: string; discountPercent: string },
  rate: number,
) {
  const qty = parseAmount(line.quantity) || 0;
  const price = parseAmount(line.unitPrice) || 0;
  const discount = parseAmount(line.discountPercent) || 0;
  const net = round2(qty * price * (1 - discount / 100));
  return { net, tax: round2((net * rate) / 100) };
}

export function DocumentForm({ type }: { type: DocumentType }) {
  const path = useCompanyPath();
  const companyId = useCompanyId();
  const navigate = useNavigate();
  const taxes = useTaxCodes();
  const [params] = useSearchParams();
  const [header, setHeader] = useState({
    partyId: params.get("partyId") ?? "",
    date: today(),
    dueDate: "",
    reference: "",
    description: "",
    originalDocumentId: params.get("original") ?? "",
  });
  const [lines, setLines] = useState<DraftLine[]>([blankLine()]);
  const dimensions = useDimensionsEnabled();
  const originals = useCompanyQuery<Paged<TradeDocument>>(
    "originals",
    `/${documentType(type.ledger, "Invoice").resource}`,
    { partyId: header.partyId, status: "Posted", pageSize: 200 },
    type.kind !== "Invoice" && !!header.partyId,
  );
  const taxMap = byId(taxes.data);
  const amounts = lines.map((l) =>
    lineAmounts(l, rateOn(taxMap.get(l.taxCodeId), header.date)),
  );
  const net = sum(amounts.map((a) => a.net));
  const tax = sum(amounts.map((a) => a.tax));

  const save = useAction(
    () => {
      const body: TradeDocumentRequest = {
        partyId: header.partyId,
        date: header.date,
        dueDate: header.dueDate || null,
        reference: header.reference || null,
        description: header.description || null,
        originalDocumentId: header.originalDocumentId || null,
        lines: lines.map((l) => ({
          accountId: l.accountId,
          description: l.description,
          quantity: parseAmount(l.quantity),
          unitPrice: parseAmount(l.unitPrice),
          discountPercent: parseAmount(l.discountPercent) || 0,
          taxCodeId: l.taxCodeId || null,
          costCentreId: l.costCentreId || null,
          departmentId: l.departmentId || null,
          projectId: l.projectId || null,
        })),
      };
      return api.post<TradeDocument>(path(`/${type.resource}`), body);
    },
    (doc) => navigate(`/c/${companyId}/${type.resource}/${doc.id}`),
  );
  const revenue = type.ledger === "Receivables";

  return (
    <>
      <PageHeader
        title={`New ${type.single.toLowerCase()}`}
        description="Saved as a draft. Its number is assigned when it is posted."
      />
      <form
        className="space-y-4"
        onSubmit={(e) => {
          e.preventDefault();
          save.mutate();
        }}
      >
        <Card>
          <div className="grid grid-cols-1 gap-4 sm:grid-cols-4">
            <Field
              label={revenue ? "Customer" : "Supplier"}
              className="sm:col-span-2"
            >
              {(id) => (
                <PartySelect
                  id={id}
                  ledger={type.ledger}
                  value={header.partyId}
                  onChange={(v) =>
                    setHeader({ ...header, partyId: v, originalDocumentId: "" })
                  }
                  required
                />
              )}
            </Field>
            <Field label="Date">
              {(id) => (
                <Input
                  id={id}
                  type="date"
                  value={header.date}
                  onChange={(e) =>
                    setHeader({ ...header, date: e.target.value })
                  }
                  required
                />
              )}
            </Field>
            {isCharge(type.kind) && (
              <Field label="Due date" hint="Blank for the payment terms">
                {(id) => (
                  <Input
                    id={id}
                    type="date"
                    value={header.dueDate}
                    onChange={(e) =>
                      setHeader({ ...header, dueDate: e.target.value })
                    }
                  />
                )}
              </Field>
            )}
            {type.kind !== "Invoice" && (
              <Field
                label={
                  type.kind === "DebitNote"
                    ? revenue
                      ? "Invoice added to"
                      : "Bill added to"
                    : revenue
                      ? "Invoice corrected"
                      : "Bill corrected"
                }
              >
                {(id) => (
                  <Select
                    id={id}
                    value={header.originalDocumentId}
                    onChange={(e) =>
                      setHeader({
                        ...header,
                        originalDocumentId: e.target.value,
                      })
                    }
                    required={revenue}
                  >
                    <option value="">
                      {revenue ? "Choose the invoice" : "None"}
                    </option>
                    {(originals.data?.items ?? []).map((d) => (
                      <option key={d.id} value={d.id}>
                        {d.number} · {date(d.date)} · {money(d.total)}
                      </option>
                    ))}
                  </Select>
                )}
              </Field>
            )}
            <Field
              label={
                revenue
                  ? "Customer reference (order number)"
                  : "Supplier's invoice number"
              }
              className="sm:col-span-2"
            >
              {(id) => (
                <Input
                  id={id}
                  value={header.reference}
                  onChange={(e) =>
                    setHeader({ ...header, reference: e.target.value })
                  }
                  required={!revenue && isCharge(type.kind)}
                />
              )}
            </Field>
            <Field label="Description" className="sm:col-span-2">
              {(id) => (
                <Input
                  id={id}
                  value={header.description}
                  onChange={(e) =>
                    setHeader({ ...header, description: e.target.value })
                  }
                />
              )}
            </Field>
          </div>
        </Card>
        <LinesEditor
          lines={lines}
          onChange={setLines}
          blank={blankLine}
          headers={[
            {
              label: revenue ? "Income account" : "Expense account",
              className: "w-64",
            },
            { label: "Description" },
            { label: "Qty", className: "w-20 text-right" },
            { label: "Unit price", className: "w-32 text-right" },
            { label: "Disc %", className: "w-20 text-right" },
            { label: "VAT", className: "w-28" },
            { label: "Net", className: "w-32 text-right" },
          ]}
          renderLine={(line, update, i) => [
            <div key="a">
              <AccountSelect
                aria-label={`Account, line ${i + 1}`}
                value={line.accountId}
                onChange={(v) => update({ accountId: v })}
                filter={(a) => !a.isControlAccount}
                required
              />
              <AccountSuggestions
                context={type.ledger === "Receivables" ? "Sales" : "Purchases"}
                description={line.description}
                partyId={header.partyId}
                active={!line.accountId}
                onPick={(s) => update(applySuggestion(line, s))}
              />
              {dimensions && (
                <LineDimensionPickers value={line} onChange={update} line={i} />
              )}
            </div>,
            <Input
              key="d"
              aria-label={`Description, line ${i + 1}`}
              value={line.description}
              onChange={(e) => update({ description: e.target.value })}
              required
            />,
            <AmountInput
              key="q"
              aria-label={`Quantity, line ${i + 1}`}
              value={line.quantity}
              onChange={(e) => update({ quantity: e.target.value })}
              required
            />,
            <AmountInput
              key="p"
              aria-label={`Unit price, line ${i + 1}`}
              value={line.unitPrice}
              onChange={(e) => update({ unitPrice: e.target.value })}
              required
            />,
            <AmountInput
              key="disc"
              aria-label={`Discount, line ${i + 1}`}
              value={line.discountPercent}
              onChange={(e) => update({ discountPercent: e.target.value })}
            />,
            <TaxSelect
              key="t"
              aria-label={`VAT, line ${i + 1}`}
              value={line.taxCodeId}
              onChange={(v) => update({ taxCodeId: v })}
            />,
            <div key="n" className="py-1.5 text-right tabular-nums">
              {money(amounts[i]?.net ?? 0)}
            </div>,
          ]}
          footer={
            <tfoot className="border-t-2 border-slate-300 bg-slate-50 tabular-nums">
              {[
                ["Net", net],
                ["VAT", tax],
                ["Total", sum([net, tax])],
              ].map(([label, value]) => (
                <tr key={label}>
                  <td colSpan={6} className="px-2 py-1 text-right font-medium">
                    {label}
                  </td>
                  <td className="px-2 py-1 text-right font-semibold">
                    {money(value as number)}
                  </td>
                  <td />
                </tr>
              ))}
            </tfoot>
          }
        />
        <ErrorMessage error={save.error} />
        <div className="flex justify-end gap-2">
          <Button variant="secondary" onClick={() => navigate(-1)}>
            Cancel
          </Button>
          <Button type="submit" busy={save.isPending}>
            Save draft
          </Button>
        </div>
      </form>
    </>
  );
}

export function DocumentDetail({ type }: { type: DocumentType }) {
  const { documentId } = useParams();
  const path = useCompanyPath();
  const companyId = useCompanyId();
  const navigate = useNavigate();
  const { can, session } = useSession();
  const accounts = useAccounts();
  const taxes = useTaxCodes();
  const parties = useParties(type.ledger);
  const doc = useCompanyQuery<TradeDocument>(
    "document",
    `/${type.resource}/${documentId}`,
  );
  const [voiding, setVoiding] = useState({
    open: false,
    reason: "",
    date: today(),
  });
  const [override, setOverride] = useState(false);
  const act = useAction(
    ({ action, query }: { action: string; query?: Record<string, boolean> }) =>
      api.post<TradeDocument>(
        path(`/${type.resource}/${documentId}/${action}`),
        undefined,
        query,
      ),
  );
  const remove = useAction(
    () => api.delete(path(`/${type.resource}/${documentId}`)),
    () => navigate(`/c/${companyId}/${type.resource}`),
  );
  const doVoid = useAction(() =>
    api.post<TradeDocument>(path(`/${type.resource}/${documentId}/void`), {
      reason: voiding.reason,
      date: voiding.date,
    }),
  );
  const send = useAction(() =>
    api.post<{ id: string; to: string }>(
      path(`/${type.resource}/${documentId}/send`),
      { to: null },
    ),
  );
  const accountMap = byId(accounts.data);
  const taxMap = byId(taxes.data);
  const payables = type.ledger === "Payables";
  const approve = can(Permission.PayablesApprove);
  const manage = can(
    payables ? Permission.PayablesManage : Permission.ReceivablesManage,
  );

  return (
    <QueryState query={doc}>
      {(d) => {
        const party = byId(parties.data).get(d.partyId);
        const mine =
          d.createdBy.toLowerCase() === session?.userId.toLowerCase();
        return (
          <>
            <PageHeader
              title={`${type.single} ${d.number ?? "(draft)"}`}
              description={party ? `${party.code} ${party.name}` : undefined}
              actions={
                <>
                  {d.status === "Draft" && manage && (
                    <Button
                      variant="danger"
                      busy={remove.isPending}
                      onClick={() => remove.mutate()}
                    >
                      Delete draft
                    </Button>
                  )}
                  {d.status === "Draft" && !payables && manage && (
                    <>
                      {can(Permission.ReceivablesManage) &&
                        isCharge(type.kind) && (
                          <label className="flex items-center gap-1 text-xs text-slate-600">
                            <input
                              type="checkbox"
                              checked={override}
                              onChange={(e) => setOverride(e.target.checked)}
                            />
                            Override credit limit
                          </label>
                        )}
                      <Button
                        busy={act.isPending}
                        onClick={() =>
                          act.mutate({
                            action: "post",
                            query: override
                              ? { overrideCreditLimit: true }
                              : undefined,
                          })
                        }
                      >
                        Post
                      </Button>
                    </>
                  )}
                  {d.status === "Draft" && payables && manage && (
                    <Button
                      busy={act.isPending}
                      onClick={() => act.mutate({ action: "submit" })}
                    >
                      Submit for approval
                    </Button>
                  )}
                  {d.status === "Submitted" && (
                    <>
                      <Button
                        variant="secondary"
                        busy={act.isPending}
                        onClick={() => act.mutate({ action: "return" })}
                      >
                        Return to draft
                      </Button>
                      {approve && (
                        <Button
                          busy={act.isPending}
                          onClick={() => act.mutate({ action: "post" })}
                          title={
                            mine
                              ? "You entered this document; another person must approve it."
                              : undefined
                          }
                        >
                          Approve and post
                        </Button>
                      )}
                    </>
                  )}
                  {d.status === "Posted" &&
                    isCharge(type.kind) &&
                    d.outstanding > 0 && (
                      <Button
                        variant="secondary"
                        onClick={() =>
                          navigate(
                            `/c/${companyId}/${payables ? "payments" : "receipts"}/new?partyId=${d.partyId}`,
                          )
                        }
                      >
                        {payables ? "Pay" : "Receive payment"}
                      </Button>
                    )}
                  {d.status === "Posted" && type.kind === "Invoice" && (
                    <Button
                      variant="secondary"
                      onClick={() =>
                        navigate(
                          `/c/${companyId}/${documentType(type.ledger, "CreditNote").resource}/new?partyId=${d.partyId}&original=${d.id}`,
                        )
                      }
                    >
                      Credit note
                    </Button>
                  )}
                  {d.status === "Posted" && type.kind === "Invoice" && (
                    <Button
                      variant="secondary"
                      onClick={() =>
                        navigate(
                          `/c/${companyId}/${documentType(type.ledger, "DebitNote").resource}/new?partyId=${d.partyId}&original=${d.id}`,
                        )
                      }
                    >
                      Debit note
                    </Button>
                  )}
                  {d.status === "Posted" && !payables && manage && (
                    <Button
                      variant="secondary"
                      busy={send.isPending}
                      onClick={() => send.mutate()}
                    >
                      Email to customer
                    </Button>
                  )}
                  {d.status === "Posted" && manage && (
                    <Button
                      variant="danger"
                      onClick={() =>
                        setVoiding({ ...voiding, open: !voiding.open })
                      }
                    >
                      Void…
                    </Button>
                  )}
                </>
              }
            />
            <ErrorMessage
              error={act.error ?? remove.error ?? doVoid.error ?? send.error}
            />
            {send.data && (
              <p className="mb-3 text-sm text-emerald-700">
                Queued for {send.data.to}. Follow it in the email outbox.
              </p>
            )}
            {voiding.open && (
              <Card title="Void this document" className="my-4">
                <p className="mb-3 text-sm text-slate-600">
                  A reversing journal cancels it. Reverse its allocations first.
                  A sales invoice already sent to eTIMS is corrected with a
                  credit note instead.
                </p>
                <form
                  className="flex flex-wrap items-end gap-3"
                  onSubmit={(e) => {
                    e.preventDefault();
                    doVoid.mutate();
                  }}
                >
                  <Field label="Reversal date">
                    {(id) => (
                      <Input
                        id={id}
                        type="date"
                        value={voiding.date}
                        onChange={(e) =>
                          setVoiding({ ...voiding, date: e.target.value })
                        }
                        required
                      />
                    )}
                  </Field>
                  <Field label="Reason" className="min-w-80 flex-1">
                    {(id) => (
                      <Input
                        id={id}
                        value={voiding.reason}
                        onChange={(e) =>
                          setVoiding({ ...voiding, reason: e.target.value })
                        }
                        required
                      />
                    )}
                  </Field>
                  <Button
                    type="submit"
                    variant="danger"
                    busy={doVoid.isPending}
                  >
                    Void
                  </Button>
                </form>
              </Card>
            )}
            <dl className="my-4 grid grid-cols-2 gap-4 text-sm sm:grid-cols-5">
              <Info label="Status" value={<StatusBadge status={d.status} />} />
              <Info label="Date" value={date(d.date)} />
              {isCharge(type.kind) && (
                <Info label="Due" value={date(d.dueDate)} />
              )}
              <Info label="Reference" value={d.reference} />
              <Info
                label="Currency"
                value={
                  d.exchangeRate === 1
                    ? d.currencyCode
                    : `${d.currencyCode} @ ${d.exchangeRate}`
                }
              />
              <Info label="Entered by" value={d.createdBy} />
              {payables && <Info label="Submitted by" value={d.submittedBy} />}
              <Info label="Posted by" value={d.postedBy} />
              {d.journalId && (
                <Info
                  label="Journal"
                  value={
                    <Link
                      className="text-brand-700 hover:underline"
                      to={`/c/${companyId}/journals/${d.journalId}`}
                    >
                      View posting
                    </Link>
                  }
                />
              )}
              {d.ledger === "Receivables" &&
                d.etimsStatus !== "NotRequired" && (
                  <Info
                    label="KRA eTIMS"
                    value={
                      <span>
                        <StatusBadge status={d.etimsStatus} />{" "}
                        {d.etimsReceiptNumber}
                      </span>
                    }
                  />
                )}
              {d.importBatchId && (
                <Info
                  label="Origin"
                  value="Migrated from the previous system"
                />
              )}
              {d.voidReason && (
                <Info label="Void reason" value={d.voidReason} />
              )}
              {party && (
                <Info
                  label={payables ? "Supplier" : "Customer"}
                  value={
                    <Link
                      className="text-brand-700 hover:underline"
                      to={`/c/${companyId}/${partyResource(type.ledger)}/${party.id}`}
                    >
                      Statement
                    </Link>
                  }
                />
              )}
            </dl>
            <Table
              dense
              rows={d.lines}
              rowKey={(l) => l.id}
              columns={[
                {
                  header: "Account",
                  cell: (l) => accountLabel(accountMap.get(l.accountId)),
                },
                { header: "Description", cell: (l) => l.description },
                { header: "Qty", align: "right", cell: (l) => l.quantity },
                {
                  header: "Unit price",
                  align: "right",
                  cell: (l) => money(l.unitPrice),
                },
                {
                  header: "VAT",
                  cell: (l) =>
                    l.taxCodeId ? taxMap.get(l.taxCodeId)?.code : "",
                },
                {
                  header: "Net",
                  align: "right",
                  cell: (l) => money(l.netAmount),
                  footer: money(d.netAmount),
                },
                {
                  header: "VAT amount",
                  align: "right",
                  cell: (l) => money(l.taxAmount),
                  footer: money(d.taxAmount),
                },
                {
                  header: "Total",
                  align: "right",
                  cell: (l) => money(l.lineTotal),
                  footer: money(d.total),
                },
              ]}
            />
            {d.status === "Posted" && (
              <p className="mt-3 text-right text-sm">
                Settled {money(d.allocatedAmount)} ·{" "}
                <span className="font-semibold">
                  Outstanding {d.currencyCode} {money(d.outstanding)}
                </span>
              </p>
            )}
            <div className="mt-6">
              <Attachments entityType="documents" entityId={d.id} />
            </div>
          </>
        );
      }}
    </QueryState>
  );
}
