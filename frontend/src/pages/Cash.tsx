import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { Link, useNavigate, useParams } from "react-router";
import { api } from "../api/client";
import {
  accountLabel,
  byId,
  useAccounts,
  useAction,
  useBankAccounts,
  useCompanyId,
  useCompanyPath,
  useCompanyQuery,
  useParties,
  useTaxCodes,
} from "../api/hooks";
import type { Guid, IsoDate, PaymentMethod, Settlement } from "../api/types";
import { Permission, useSession } from "../auth/session";
import {
  LineDimensionPickers,
  useDimensionsEnabled,
} from "../components/Dimensions";
import { AccountSelect, TaxSelect } from "../components/pickers";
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
  Empty,
  ErrorMessage,
  Field,
  Input,
  PageHeader,
  QueryState,
  Select,
  StatusBadge,
} from "../components/ui";
import { date, dateTime, money, parseAmount, sum, today } from "../lib/format";

// ---------------------------------------------------------------- Audit trail

interface AuditEntry {
  id: Guid;
  entityType: string;
  entityId: string;
  action: string;
  changes: string;
  userId: string;
  occurredAt: string;
}

const auditTypes = [
  "JournalEntry",
  "Account",
  "TradeDocument",
  "Settlement",
  "Party",
  "BankAccount",
  "BankTransfer",
  "CashbookEntry",
  "FixedAsset",
  "ExpenseClaim",
  "FiscalPeriod",
  "TaxCode",
  "Budget",
];

/** Who changed what and when, read-only. Entries are written by the database context on every save and cannot be edited. */
export function AuditTrail() {
  const [filter, setFilter] = useState({
    entityType: "",
    entityId: "",
    from: "",
    to: "",
    take: "200",
  });
  const [applied, setApplied] = useState(filter);
  const query = {
    entityType: applied.entityType || undefined,
    entityId: applied.entityId || undefined,
    from: applied.from ? `${applied.from}T00:00:00Z` : undefined,
    to: applied.to ? `${applied.to}T23:59:59Z` : undefined,
    take: applied.take,
  };
  const entries = useQuery({
    queryKey: ["audit", query],
    queryFn: () => api.get<AuditEntry[]>("/api/v1/audit", query),
  });
  const [open, setOpen] = useState<string | null>(null);

  return (
    <>
      <PageHeader
        title="Audit trail"
        description="Every change to financial records, newest first. The trail is append-only and cannot be edited."
      />
      <Card className="mb-4">
        <form
          className="grid gap-4 sm:grid-cols-6"
          onSubmit={(e) => {
            e.preventDefault();
            setApplied(filter);
          }}
        >
          <Field label="Record type">
            {(id) => (
              <Select
                id={id}
                value={filter.entityType}
                onChange={(e) =>
                  setFilter({ ...filter, entityType: e.target.value })
                }
              >
                <option value="">All</option>
                {auditTypes.map((t) => (
                  <option key={t} value={t}>
                    {t}
                  </option>
                ))}
              </Select>
            )}
          </Field>
          <Field label="Record id" className="sm:col-span-2">
            {(id) => (
              <Input
                id={id}
                value={filter.entityId}
                onChange={(e) =>
                  setFilter({ ...filter, entityId: e.target.value.trim() })
                }
              />
            )}
          </Field>
          <Field label="From">
            {(id) => (
              <Input
                id={id}
                type="date"
                value={filter.from}
                onChange={(e) => setFilter({ ...filter, from: e.target.value })}
              />
            )}
          </Field>
          <Field label="To">
            {(id) => (
              <Input
                id={id}
                type="date"
                value={filter.to}
                onChange={(e) => setFilter({ ...filter, to: e.target.value })}
              />
            )}
          </Field>
          <div className="flex items-end gap-2">
            <Select
              aria-label="Rows"
              value={filter.take}
              onChange={(e) => setFilter({ ...filter, take: e.target.value })}
            >
              <option value="100">100</option>
              <option value="200">200</option>
              <option value="1000">1000</option>
            </Select>
            <Button type="submit">Show</Button>
          </div>
        </form>
      </Card>
      <QueryState query={entries}>
        {(rows) => (
          <Table
            dense
            rows={rows}
            rowKey={(a) => a.id}
            onRowClick={(a) => setOpen(open === a.id ? null : a.id)}
            empty="No changes match."
            columns={[
              { header: "When", cell: (a) => dateTime(a.occurredAt) },
              {
                header: "User",
                cell: (a) => (
                  <span className="font-mono text-xs">{a.userId}</span>
                ),
              },
              {
                header: "Action",
                cell: (a) => (
                  <Badge
                    tone={
                      a.action === "Deleted"
                        ? "red"
                        : a.action === "Added"
                          ? "green"
                          : "blue"
                    }
                  >
                    {a.action}
                  </Badge>
                ),
              },
              { header: "Record", cell: (a) => a.entityType },
              {
                header: "Id",
                cell: (a) => (
                  <span className="font-mono text-xs">{a.entityId}</span>
                ),
              },
              {
                header: "Changes",
                cell: (a) =>
                  open === a.id ? (
                    <pre className="max-w-xl overflow-x-auto text-xs whitespace-pre-wrap">
                      {pretty(a.changes)}
                    </pre>
                  ) : (
                    <span className="block max-w-md truncate text-xs text-slate-500">
                      {a.changes}
                    </span>
                  ),
              },
            ]}
          />
        )}
      </QueryState>
    </>
  );
}

function pretty(json: string): string {
  try {
    return JSON.stringify(JSON.parse(json), null, 2);
  } catch {
    return json;
  }
}

// ---------------------------------------------------------------- Payment run

/** Drafts one payment per supplier for bills due by a date. Each draft then goes through the usual maker-checker approval. */
export function PaymentRun() {
  const path = useCompanyPath();
  const companyId = useCompanyId();
  const banks = useBankAccounts();
  const suppliers = useParties("Payables");
  const [form, setForm] = useState({
    bankAccountId: "",
    paymentDate: today(),
    dueOnOrBefore: today(),
    method: "BankTransfer" as PaymentMethod,
  });
  const [chosen, setChosen] = useState<Set<Guid>>(new Set());
  const [drafted, setDrafted] = useState<Settlement[] | null>(null);
  const run = useAction(
    () =>
      api.post<Settlement[]>(path("/payment-runs"), {
        ...form,
        supplierIds: chosen.size ? [...chosen] : null,
      }),
    setDrafted,
  );
  const supplierNames = byId(suppliers.data);

  return (
    <>
      <PageHeader
        title="Payment run"
        description="Draft payments for every posted bill due on or before a date, one per supplier, net of withholding VAT. Submit and approve each draft as usual."
      />
      <Card className="mb-6">
        <form
          className="grid gap-4 sm:grid-cols-4"
          onSubmit={(e) => {
            e.preventDefault();
            run.mutate();
          }}
        >
          <Field label="Pay from">
            {(id) => (
              <Select
                id={id}
                value={form.bankAccountId}
                onChange={(e) =>
                  setForm({ ...form, bankAccountId: e.target.value })
                }
                required
              >
                <option value="">Choose an account</option>
                {(banks.data ?? [])
                  .filter((b) => b.isActive)
                  .map((b) => (
                    <option key={b.id} value={b.id}>
                      {b.code} {b.name} ({b.currencyCode})
                    </option>
                  ))}
              </Select>
            )}
          </Field>
          <Field label="Payment date">
            {(id) => (
              <Input
                id={id}
                type="date"
                value={form.paymentDate}
                onChange={(e) =>
                  setForm({ ...form, paymentDate: e.target.value })
                }
                required
              />
            )}
          </Field>
          <Field label="Bills due on or before">
            {(id) => (
              <Input
                id={id}
                type="date"
                value={form.dueOnOrBefore}
                onChange={(e) =>
                  setForm({ ...form, dueOnOrBefore: e.target.value })
                }
                required
              />
            )}
          </Field>
          <Field label="Method">
            {(id) => (
              <Select
                id={id}
                value={form.method}
                onChange={(e) =>
                  setForm({ ...form, method: e.target.value as PaymentMethod })
                }
              >
                <option value="BankTransfer">Bank transfer</option>
                <option value="MPesa">M-Pesa</option>
                <option value="Cheque">Cheque</option>
                <option value="Cash">Cash</option>
                <option value="Other">Other</option>
              </Select>
            )}
          </Field>
          <fieldset className="sm:col-span-4">
            <legend className="mb-2 text-sm font-medium text-slate-700">
              Suppliers{" "}
              {chosen.size ? `(${chosen.size} chosen)` : "(all with bills due)"}
            </legend>
            <div className="flex max-h-48 flex-wrap gap-x-6 gap-y-1 overflow-y-auto">
              {(suppliers.data ?? [])
                .filter((s) => s.isActive)
                .map((s) => (
                  <label key={s.id} className="flex items-center gap-2 text-sm">
                    <input
                      type="checkbox"
                      checked={chosen.has(s.id)}
                      onChange={(e) => {
                        const next = new Set(chosen);
                        if (e.target.checked) next.add(s.id);
                        else next.delete(s.id);
                        setChosen(next);
                      }}
                    />
                    {s.code} {s.name}
                  </label>
                ))}
            </div>
          </fieldset>
          <div className="sm:col-span-4">
            <ErrorMessage error={run.error} />
            <Button type="submit" busy={run.isPending}>
              Draft payments
            </Button>
          </div>
        </form>
      </Card>
      {drafted && (
        <Card
          title={`${drafted.length} payment${drafted.length === 1 ? "" : "s"} drafted`}
        >
          {drafted.length === 0 ? (
            <Empty>
              No posted bills are due by that date for the suppliers chosen.
            </Empty>
          ) : (
            <Table
              rows={drafted}
              rowKey={(s) => s.id}
              columns={[
                {
                  header: "Supplier",
                  cell: (s) => (
                    <Link
                      className="text-emerald-700 hover:underline"
                      to={`/c/${companyId}/payments/${s.id}`}
                    >
                      {supplierNames.get(s.partyId)?.name ?? s.partyId}
                    </Link>
                  ),
                },
                {
                  header: "Status",
                  cell: (s) => <StatusBadge status={s.status} />,
                },
                {
                  header: "Cash",
                  align: "right",
                  cell: (s) => money(s.cashAmount),
                  footer: money(sum(drafted.map((s) => s.cashAmount))),
                },
                {
                  header: "Withholding",
                  align: "right",
                  cell: (s) => money(s.withholdingAmount),
                  footer: money(sum(drafted.map((s) => s.withholdingAmount))),
                },
                {
                  header: "Settles",
                  align: "right",
                  cell: (s) => money(s.total),
                  footer: money(sum(drafted.map((s) => s.total))),
                },
              ]}
            />
          )}
        </Card>
      )}
    </>
  );
}

// ---------------------------------------------------------------- Bank transfers

interface Transfer {
  id: Guid;
  number: string | null;
  fromBankAccountId: Guid;
  toBankAccountId: Guid;
  date: IsoDate;
  amount: number;
  toAmount: number;
  fromRate: number;
  toRate: number;
  reference: string | null;
  description: string | null;
  journalId: Guid | null;
  voidDate: IsoDate | null;
  voidReason: string | null;
}

/** Money moved between the company's own bank, M-Pesa and cash accounts. Posts at once; a mistake is voided, never edited. */
export function BankTransfers() {
  const companyId = useCompanyId();
  const path = useCompanyPath();
  const { can } = useSession();
  const banks = useBankAccounts();
  const bankNames = byId(banks.data);
  const [range, setRange] = useState({ from: "", to: "" });
  const transfers = useCompanyQuery<Transfer[]>("transfers", "/transfers", {
    from: range.from || undefined,
    to: range.to || undefined,
  });
  const [adding, setAdding] = useState(false);
  const [voiding, setVoiding] = useState<{
    id: Guid;
    reason: string;
    date: IsoDate;
  } | null>(null);
  const doVoid = useAction(
    () =>
      api.post<Transfer>(path(`/transfers/${voiding!.id}/void`), {
        reason: voiding!.reason,
        date: voiding!.date,
      }),
    () => setVoiding(null),
  );
  const bankLabel = (id: Guid) => {
    const b = bankNames.get(id);
    return b ? `${b.code} ${b.name}` : id;
  };

  return (
    <>
      <PageHeader
        title="Bank transfers"
        description="Moves between your own bank, M-Pesa, cash and petty cash accounts. Between currencies, enter the amount received."
        actions={
          can(Permission.CashManage) && (
            <Button onClick={() => setAdding(!adding)}>New transfer</Button>
          )
        }
      />
      {adding && <TransferForm onDone={() => setAdding(false)} />}
      <div className="mb-4 flex items-end gap-3">
        <Field label="From">
          {(id) => (
            <Input
              id={id}
              type="date"
              value={range.from}
              onChange={(e) => setRange({ ...range, from: e.target.value })}
            />
          )}
        </Field>
        <Field label="To">
          {(id) => (
            <Input
              id={id}
              type="date"
              value={range.to}
              onChange={(e) => setRange({ ...range, to: e.target.value })}
            />
          )}
        </Field>
      </div>
      {voiding && (
        <Card title="Void transfer" className="mb-4">
          <form
            className="grid gap-4 sm:grid-cols-3"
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
            <Field label="Reason">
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
            <div className="flex items-end gap-2">
              <Button type="submit" variant="danger" busy={doVoid.isPending}>
                Void
              </Button>
              <Button variant="secondary" onClick={() => setVoiding(null)}>
                Cancel
              </Button>
            </div>
            <div className="sm:col-span-3">
              <ErrorMessage error={doVoid.error} />
            </div>
          </form>
        </Card>
      )}
      <QueryState query={transfers}>
        {(rows) => (
          <Table
            rows={rows}
            rowKey={(t) => t.id}
            empty="No transfers in this period."
            columns={[
              {
                header: "Number",
                cell: (t) => <span className="font-medium">{t.number}</span>,
              },
              { header: "Date", cell: (t) => date(t.date) },
              { header: "From", cell: (t) => bankLabel(t.fromBankAccountId) },
              { header: "To", cell: (t) => bankLabel(t.toBankAccountId) },
              {
                header: "Amount",
                align: "right",
                cell: (t) => money(t.amount),
              },
              {
                header: "Received",
                align: "right",
                cell: (t) => (t.toAmount !== t.amount ? money(t.toAmount) : ""),
              },
              {
                header: "Reference",
                cell: (t) => t.reference ?? t.description,
              },
              {
                header: "",
                cell: (t) => (
                  <div className="flex items-center justify-end gap-2">
                    {t.journalId && (
                      <Link
                        className="text-emerald-700 hover:underline"
                        to={`/c/${companyId}/journals/${t.journalId}`}
                      >
                        Journal
                      </Link>
                    )}
                    {t.voidDate ? (
                      <Badge tone="red">Voided {date(t.voidDate)}</Badge>
                    ) : (
                      can(Permission.CashManage) && (
                        <Button
                          variant="ghost"
                          onClick={() =>
                            setVoiding({ id: t.id, reason: "", date: t.date })
                          }
                        >
                          Void…
                        </Button>
                      )
                    )}
                  </div>
                ),
              },
            ]}
          />
        )}
      </QueryState>
    </>
  );
}

function TransferForm({ onDone }: { onDone: () => void }) {
  const path = useCompanyPath();
  const banks = useBankAccounts();
  const bankNames = byId(banks.data);
  const [form, setForm] = useState({
    fromBankAccountId: "",
    toBankAccountId: "",
    date: today(),
    amount: "",
    toAmount: "",
    reference: "",
    description: "",
  });
  const from = bankNames.get(form.fromBankAccountId);
  const to = bankNames.get(form.toBankAccountId);
  const crossCurrency = !!from && !!to && from.currencyCode !== to.currencyCode;
  const save = useAction(
    () =>
      api.post<Transfer>(path("/transfers"), {
        fromBankAccountId: form.fromBankAccountId,
        toBankAccountId: form.toBankAccountId,
        date: form.date,
        amount: parseAmount(form.amount),
        toAmount:
          crossCurrency && form.toAmount ? parseAmount(form.toAmount) : null,
        reference: form.reference || null,
        description: form.description || null,
      }),
    onDone,
  );
  const options = (banks.data ?? []).filter((b) => b.isActive);

  return (
    <Card title="New transfer" className="mb-6">
      <form
        className="grid gap-4 sm:grid-cols-4"
        onSubmit={(e) => {
          e.preventDefault();
          save.mutate();
        }}
      >
        <Field label="From account">
          {(id) => (
            <Select
              id={id}
              value={form.fromBankAccountId}
              onChange={(e) =>
                setForm({ ...form, fromBankAccountId: e.target.value })
              }
              required
            >
              <option value="">Choose</option>
              {options.map((b) => (
                <option key={b.id} value={b.id}>
                  {b.code} {b.name} ({b.currencyCode})
                </option>
              ))}
            </Select>
          )}
        </Field>
        <Field label="To account">
          {(id) => (
            <Select
              id={id}
              value={form.toBankAccountId}
              onChange={(e) =>
                setForm({ ...form, toBankAccountId: e.target.value })
              }
              required
            >
              <option value="">Choose</option>
              {options
                .filter((b) => b.id !== form.fromBankAccountId)
                .map((b) => (
                  <option key={b.id} value={b.id}>
                    {b.code} {b.name} ({b.currencyCode})
                  </option>
                ))}
            </Select>
          )}
        </Field>
        <Field label="Date">
          {(id) => (
            <Input
              id={id}
              type="date"
              value={form.date}
              onChange={(e) => setForm({ ...form, date: e.target.value })}
              required
            />
          )}
        </Field>
        <Field label={`Amount sent${from ? ` (${from.currencyCode})` : ""}`}>
          {(id) => (
            <AmountInput
              id={id}
              value={form.amount}
              onChange={(e) => setForm({ ...form, amount: e.target.value })}
              required
            />
          )}
        </Field>
        {crossCurrency && (
          <Field
            label={`Amount received (${to!.currencyCode})`}
            hint="Leave blank to convert at the stored rates for the date"
          >
            {(id) => (
              <AmountInput
                id={id}
                value={form.toAmount}
                onChange={(e) => setForm({ ...form, toAmount: e.target.value })}
              />
            )}
          </Field>
        )}
        <Field label="Reference">
          {(id) => (
            <Input
              id={id}
              value={form.reference}
              onChange={(e) => setForm({ ...form, reference: e.target.value })}
            />
          )}
        </Field>
        <Field label="Description" className="sm:col-span-2">
          {(id) => (
            <Input
              id={id}
              value={form.description}
              onChange={(e) =>
                setForm({ ...form, description: e.target.value })
              }
            />
          )}
        </Field>
        <div className="sm:col-span-4">
          <ErrorMessage error={save.error} />
          <div className="flex gap-2">
            <Button type="submit" busy={save.isPending}>
              Post transfer
            </Button>
            <Button variant="secondary" onClick={onDone}>
              Cancel
            </Button>
          </div>
        </div>
      </form>
    </Card>
  );
}

// ---------------------------------------------------------------- Cashbook entries

type CashDirection = "Payment" | "Receipt";

interface CashbookLine {
  lineNumber: number;
  accountId: Guid;
  description: string;
  amount: number;
  taxCodeId: Guid | null;
  taxAmount: number;
  branchId: Guid | null;
  costCentreId: Guid | null;
  departmentId: Guid | null;
  projectId: Guid | null;
}

interface CashbookEntry {
  id: Guid;
  number: string | null;
  bankAccountId: Guid;
  direction: CashDirection;
  date: IsoDate;
  currencyCode: string;
  exchangeRate: number;
  reference: string | null;
  description: string;
  total: number;
  journalId: Guid | null;
  voidDate: IsoDate | null;
  voidReason: string | null;
  lines: CashbookLine[];
}

/** Bank charges, interest, petty cash spending: money in or out with no invoice or bill behind it. */
export function CashbookEntries() {
  const companyId = useCompanyId();
  const navigate = useNavigate();
  const { can } = useSession();
  const banks = useBankAccounts();
  const bankNames = byId(banks.data);
  const [filter, setFilter] = useState({ bankAccountId: "", from: "", to: "" });
  const entries = useCompanyQuery<CashbookEntry[]>(
    "cashbook-entries",
    "/cashbook-entries",
    {
      bankAccountId: filter.bankAccountId || undefined,
      from: filter.from || undefined,
      to: filter.to || undefined,
    },
  );

  return (
    <>
      <PageHeader
        title="Cashbook entries"
        description="Direct receipts and payments with no invoice or bill: bank charges, interest, petty cash spending. They post at once."
        actions={
          can(Permission.CashManage) && (
            <Button onClick={() => navigate(`/c/${companyId}/cashbook/new`)}>
              New entry
            </Button>
          )
        }
      />
      <div className="mb-4 flex flex-wrap items-end gap-3">
        <Field label="Account">
          {(id) => (
            <Select
              id={id}
              value={filter.bankAccountId}
              onChange={(e) =>
                setFilter({ ...filter, bankAccountId: e.target.value })
              }
            >
              <option value="">All</option>
              {(banks.data ?? []).map((b) => (
                <option key={b.id} value={b.id}>
                  {b.code} {b.name}
                </option>
              ))}
            </Select>
          )}
        </Field>
        <Field label="From">
          {(id) => (
            <Input
              id={id}
              type="date"
              value={filter.from}
              onChange={(e) => setFilter({ ...filter, from: e.target.value })}
            />
          )}
        </Field>
        <Field label="To">
          {(id) => (
            <Input
              id={id}
              type="date"
              value={filter.to}
              onChange={(e) => setFilter({ ...filter, to: e.target.value })}
            />
          )}
        </Field>
      </div>
      <QueryState query={entries}>
        {(rows) => (
          <Table
            rows={rows}
            rowKey={(e) => e.id}
            onRowClick={(e) => navigate(`/c/${companyId}/cashbook/${e.id}`)}
            empty="No entries."
            columns={[
              {
                header: "Number",
                cell: (e) => <span className="font-medium">{e.number}</span>,
              },
              { header: "Date", cell: (e) => date(e.date) },
              {
                header: "Account",
                cell: (e) => bankNames.get(e.bankAccountId)?.name ?? "",
              },
              {
                header: "Direction",
                cell: (e) => (
                  <Badge tone={e.direction === "Receipt" ? "green" : "amber"}>
                    {e.direction === "Receipt" ? "Money in" : "Money out"}
                  </Badge>
                ),
              },
              { header: "Description", cell: (e) => e.description },
              {
                header: "Total",
                align: "right",
                cell: (e) => `${e.currencyCode} ${money(e.total)}`,
              },
              {
                header: "",
                cell: (e) => e.voidDate && <Badge tone="red">Voided</Badge>,
              },
            ]}
          />
        )}
      </QueryState>
    </>
  );
}

interface DraftCashLine {
  key: number;
  accountId: string;
  description: string;
  amount: string;
  taxCodeId: string;
  costCentreId: string;
  departmentId: string;
  projectId: string;
}

let nextKey = 1;
const blankLine = (): DraftCashLine => ({
  key: nextKey++,
  accountId: "",
  description: "",
  amount: "",
  taxCodeId: "",
  costCentreId: "",
  departmentId: "",
  projectId: "",
});

export function CashbookEntryForm() {
  const path = useCompanyPath();
  const companyId = useCompanyId();
  const navigate = useNavigate();
  const banks = useBankAccounts();
  const taxes = byId(useTaxCodes().data);
  const dimensions = useDimensionsEnabled();
  const [head, setHead] = useState({
    bankAccountId: "",
    direction: "Payment" as CashDirection,
    date: today(),
    description: "",
    reference: "",
    exchangeRate: "",
  });
  const [lines, setLines] = useState<DraftCashLine[]>([blankLine()]);
  const bank = byId(banks.data).get(head.bankAccountId);
  const update = (key: number, patch: Partial<DraftCashLine>) =>
    setLines(lines.map((l) => (l.key === key ? { ...l, ...patch } : l)));
  const taxOf = (l: DraftCashLine) => {
    const rates = (
      l.taxCodeId ? (taxes.get(l.taxCodeId)?.rates ?? []) : []
    ).filter((r) => r.effectiveFrom <= head.date);
    const rate = rates.length
      ? rates.reduce((a, b) => (a.effectiveFrom > b.effectiveFrom ? a : b))
          .ratePercent
      : 0;
    return Math.round((parseAmount(l.amount) || 0) * rate) / 100;
  };
  const net = sum(lines.map((l) => parseAmount(l.amount) || 0));
  const tax = sum(lines.map(taxOf));
  const save = useAction(
    () =>
      api.post<CashbookEntry>(path("/cashbook-entries"), {
        bankAccountId: head.bankAccountId,
        direction: head.direction,
        date: head.date,
        description: head.description,
        reference: head.reference || null,
        exchangeRate: head.exchangeRate ? parseAmount(head.exchangeRate) : null,
        lines: lines.map((l) => ({
          accountId: l.accountId,
          description: l.description || head.description,
          amount: parseAmount(l.amount),
          taxCodeId: l.taxCodeId || null,
          costCentreId: l.costCentreId || null,
          departmentId: l.departmentId || null,
          projectId: l.projectId || null,
        })),
      }),
    (e) => navigate(`/c/${companyId}/cashbook/${e.id}`),
  );

  return (
    <>
      <PageHeader
        title="New cashbook entry"
        description="Line amounts exclude VAT; VAT is added from each line's tax code. The entry posts when saved."
      />
      <form
        className="space-y-4"
        onSubmit={(e) => {
          e.preventDefault();
          save.mutate();
        }}
      >
        <Card>
          <div className="grid gap-4 sm:grid-cols-4">
            <Field label="Bank or cash account">
              {(id) => (
                <Select
                  id={id}
                  value={head.bankAccountId}
                  onChange={(e) =>
                    setHead({ ...head, bankAccountId: e.target.value })
                  }
                  required
                >
                  <option value="">Choose</option>
                  {(banks.data ?? [])
                    .filter((b) => b.isActive)
                    .map((b) => (
                      <option key={b.id} value={b.id}>
                        {b.code} {b.name} ({b.currencyCode})
                      </option>
                    ))}
                </Select>
              )}
            </Field>
            <Field label="Direction">
              {(id) => (
                <Select
                  id={id}
                  value={head.direction}
                  onChange={(e) =>
                    setHead({
                      ...head,
                      direction: e.target.value as CashDirection,
                    })
                  }
                >
                  <option value="Payment">Money out</option>
                  <option value="Receipt">Money in</option>
                </Select>
              )}
            </Field>
            <Field label="Date">
              {(id) => (
                <Input
                  id={id}
                  type="date"
                  value={head.date}
                  onChange={(e) => setHead({ ...head, date: e.target.value })}
                  required
                />
              )}
            </Field>
            <Field label="Reference">
              {(id) => (
                <Input
                  id={id}
                  value={head.reference}
                  onChange={(e) =>
                    setHead({ ...head, reference: e.target.value })
                  }
                />
              )}
            </Field>
            <Field label="Description" className="sm:col-span-3">
              {(id) => (
                <Input
                  id={id}
                  value={head.description}
                  onChange={(e) =>
                    setHead({ ...head, description: e.target.value })
                  }
                  placeholder="Bank charges for March"
                  required
                />
              )}
            </Field>
            {bank && bank.currencyCode !== "KES" && (
              <Field
                label="Exchange rate"
                hint="Blank uses the stored rate for the date"
              >
                {(id) => (
                  <AmountInput
                    id={id}
                    value={head.exchangeRate}
                    onChange={(e) =>
                      setHead({ ...head, exchangeRate: e.target.value })
                    }
                  />
                )}
              </Field>
            )}
          </div>
        </Card>
        <Card title="Lines">
          <div className="space-y-3">
            {lines.map((l, i) => (
              <div
                key={l.key}
                className="grid gap-3 border-b border-slate-100 pb-3 sm:grid-cols-12"
              >
                <Field label={`Account ${i + 1}`} className="sm:col-span-4">
                  {(id) => (
                    <>
                      <AccountSelect
                        id={id}
                        value={l.accountId}
                        onChange={(v) => update(l.key, { accountId: v })}
                        filter={(a) =>
                          !a.isControlAccount && a.category !== "CashAndBank"
                        }
                        required
                      />
                      <AccountSuggestions
                        context="Cashbook"
                        description={l.description || head.description}
                        active={!l.accountId}
                        onPick={(s) => update(l.key, applySuggestion(l, s))}
                      />
                    </>
                  )}
                </Field>
                <Field label="Description" className="sm:col-span-3">
                  {(id) => (
                    <Input
                      id={id}
                      value={l.description}
                      onChange={(e) =>
                        update(l.key, { description: e.target.value })
                      }
                    />
                  )}
                </Field>
                <Field label="Amount excl. VAT" className="sm:col-span-2">
                  {(id) => (
                    <AmountInput
                      id={id}
                      value={l.amount}
                      onChange={(e) =>
                        update(l.key, { amount: e.target.value })
                      }
                      required
                    />
                  )}
                </Field>
                <Field label="VAT" className="sm:col-span-2">
                  {(id) => (
                    <TaxSelect
                      id={id}
                      value={l.taxCodeId}
                      onChange={(v) => update(l.key, { taxCodeId: v })}
                    />
                  )}
                </Field>
                <div className="flex items-end sm:col-span-1">
                  <Button
                    variant="ghost"
                    aria-label={`Remove line ${i + 1}`}
                    disabled={lines.length === 1}
                    onClick={() =>
                      setLines(lines.filter((x) => x.key !== l.key))
                    }
                  >
                    ✕
                  </Button>
                </div>
                {dimensions && (
                  <div className="sm:col-span-12">
                    <LineDimensionPickers
                      value={l}
                      line={i + 1}
                      onChange={(patch) =>
                        update(
                          l.key,
                          Object.fromEntries(
                            Object.entries(patch).map(([k, v]) => [k, v ?? ""]),
                          ),
                        )
                      }
                    />
                  </div>
                )}
              </div>
            ))}
          </div>
          <div className="mt-3 flex items-center justify-between">
            <Button
              variant="secondary"
              onClick={() => setLines([...lines, blankLine()])}
            >
              Add line
            </Button>
            <dl className="grid grid-cols-2 gap-x-6 text-right text-sm">
              <dt className="text-slate-500">Net</dt>
              <dd>{money(net)}</dd>
              <dt className="text-slate-500">VAT</dt>
              <dd>{money(tax)}</dd>
              <dt className="font-semibold">Total</dt>
              <dd className="font-semibold">
                {bank?.currencyCode} {money(net + tax)}
              </dd>
            </dl>
          </div>
        </Card>
        <ErrorMessage error={save.error} />
        <div className="flex justify-end gap-2">
          <Button variant="secondary" onClick={() => navigate(-1)}>
            Cancel
          </Button>
          <Button type="submit" busy={save.isPending}>
            Post entry
          </Button>
        </div>
      </form>
    </>
  );
}

export function CashbookEntryDetail() {
  const { id } = useParams();
  const companyId = useCompanyId();
  const path = useCompanyPath();
  const { can } = useSession();
  const entry = useCompanyQuery<CashbookEntry>(
    "cashbook-entry",
    `/cashbook-entries/${id}`,
  );
  const accounts = byId(useAccounts().data);
  const banks = byId(useBankAccounts().data);
  const taxes = byId(useTaxCodes().data);
  const [voiding, setVoiding] = useState({
    open: false,
    reason: "",
    date: today(),
  });
  const doVoid = useAction(
    () =>
      api.post<CashbookEntry>(path(`/cashbook-entries/${id}/void`), {
        reason: voiding.reason,
        date: voiding.date,
      }),
    () => setVoiding({ ...voiding, open: false }),
  );

  return (
    <QueryState query={entry}>
      {(e) => (
        <>
          <PageHeader
            title={`${e.direction === "Receipt" ? "Money in" : "Money out"} ${e.number ?? ""}`}
            description={e.description}
            actions={
              <div className="flex gap-2">
                {e.journalId && (
                  <Link to={`/c/${companyId}/journals/${e.journalId}`}>
                    <Button variant="secondary">Journal</Button>
                  </Link>
                )}
                {!e.voidDate && can(Permission.CashManage) && (
                  <Button
                    variant="danger"
                    onClick={() =>
                      setVoiding({ ...voiding, open: !voiding.open })
                    }
                  >
                    Void…
                  </Button>
                )}
              </div>
            }
          />
          {voiding.open && (
            <Card title="Void" className="mb-4">
              <form
                className="grid gap-4 sm:grid-cols-3"
                onSubmit={(ev) => {
                  ev.preventDefault();
                  doVoid.mutate();
                }}
              >
                <Field label="Reversal date">
                  {(fid) => (
                    <Input
                      id={fid}
                      type="date"
                      value={voiding.date}
                      onChange={(ev) =>
                        setVoiding({ ...voiding, date: ev.target.value })
                      }
                      required
                    />
                  )}
                </Field>
                <Field label="Reason">
                  {(fid) => (
                    <Input
                      id={fid}
                      value={voiding.reason}
                      onChange={(ev) =>
                        setVoiding({ ...voiding, reason: ev.target.value })
                      }
                      required
                    />
                  )}
                </Field>
                <div className="flex items-end">
                  <Button
                    type="submit"
                    variant="danger"
                    busy={doVoid.isPending}
                  >
                    Void entry
                  </Button>
                </div>
              </form>
              <ErrorMessage error={doVoid.error} />
            </Card>
          )}
          <Card className="mb-4">
            <dl className="grid gap-4 text-sm sm:grid-cols-4">
              <div>
                <dt className="text-slate-500">Account</dt>
                <dd>{banks.get(e.bankAccountId)?.name}</dd>
              </div>
              <div>
                <dt className="text-slate-500">Date</dt>
                <dd>{date(e.date)}</dd>
              </div>
              <div>
                <dt className="text-slate-500">Reference</dt>
                <dd>{e.reference ?? "—"}</dd>
              </div>
              <div>
                <dt className="text-slate-500">Status</dt>
                <dd>
                  {e.voidDate ? (
                    <Badge tone="red">
                      Voided {date(e.voidDate)}: {e.voidReason}
                    </Badge>
                  ) : (
                    <Badge tone="green">Posted</Badge>
                  )}
                </dd>
              </div>
              {e.exchangeRate !== 1 && (
                <div>
                  <dt className="text-slate-500">Exchange rate</dt>
                  <dd>{e.exchangeRate}</dd>
                </div>
              )}
            </dl>
          </Card>
          <Table
            rows={e.lines}
            rowKey={(l) => String(l.lineNumber)}
            columns={[
              { header: "#", cell: (l) => l.lineNumber },
              {
                header: "Account",
                cell: (l) => accountLabel(accounts.get(l.accountId)),
              },
              { header: "Description", cell: (l) => l.description },
              {
                header: "VAT",
                cell: (l) => (l.taxCodeId ? taxes.get(l.taxCodeId)?.code : ""),
              },
              { header: "Net", align: "right", cell: (l) => money(l.amount) },
              {
                header: "Tax",
                align: "right",
                cell: (l) => money(l.taxAmount),
              },
              {
                header: "Total",
                align: "right",
                cell: (l) => money(l.amount + l.taxAmount),
                footer: `${e.currencyCode} ${money(e.total)}`,
              },
            ]}
          />
        </>
      )}
    </QueryState>
  );
}
