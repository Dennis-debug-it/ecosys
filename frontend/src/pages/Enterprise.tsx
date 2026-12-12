import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { Link, useNavigate, useParams, useSearchParams } from "react-router";
import { api } from "../api/client";
import {
  accountLabel,
  byId,
  useAccounts,
  useAction,
  useCompany,
  useCompanyId,
  useCompanyPath,
  useCompanyQuery,
} from "../api/hooks";
import type { Account, Company, IsoDate } from "../api/types";
import { Permission, useSession } from "../auth/session";
import { AccountSelect } from "../components/pickers";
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
} from "../components/ui";
import {
  date,
  dateTime,
  humanize,
  money,
  parseAmount,
  sum,
  today,
} from "../lib/format";
import { Info } from "./Journals";

function useCompanies() {
  return useQuery({
    queryKey: ["companies"],
    queryFn: () => api.get<Company[]>("/api/v1/companies"),
    staleTime: 60_000,
  });
}

/** Another company's chart, for the counterparty side of an intercompany transaction. */
function useCompanyAccounts(companyId: string) {
  return useQuery({
    queryKey: ["accounts", companyId],
    queryFn: () =>
      api.get<Account[]>(`/api/v1/companies/${companyId}/accounts`),
    enabled: !!companyId,
    staleTime: 60_000,
  });
}

function Stat({
  label,
  value,
  tone,
}: {
  label: string;
  value: string;
  tone?: "red" | "green";
}) {
  return (
    <div className="rounded-lg bg-white p-4 shadow-sm ring-1 ring-slate-200">
      <p className="text-xs font-medium text-slate-500">{label}</p>
      <p
        className={`mt-1 text-lg font-semibold tabular-nums ${tone === "red" ? "text-red-700" : tone === "green" ? "text-emerald-700" : ""}`}
      >
        {value}
      </p>
    </div>
  );
}

function Tabs<T extends string>({
  value,
  onChange,
  tabs,
}: {
  value: T;
  onChange: (t: T) => void;
  tabs: [T, string][];
}) {
  return (
    <div className="mb-4 flex gap-1 print:hidden">
      {tabs.map(([t, label]) => (
        <Button
          key={t}
          variant={value === t ? "primary" : "secondary"}
          onClick={() => onChange(t)}
        >
          {label}
        </Button>
      ))}
    </div>
  );
}

const ratio = (v: number | null, digits = 2) =>
  v == null ? "n/a" : v.toFixed(digits);
const percent = (v: number | null) => (v == null ? "n/a" : `${v.toFixed(1)}%`);

// ================================================================ Integration inbox

type EventStatus = "Pending" | "Posted" | "Applied" | "Failed" | "Ignored";

interface IntegrationEvent {
  id: string;
  source: string;
  eventId: string;
  eventType: string;
  occurredAt: string | null;
  status: EventStatus;
  attempts: number;
  lastError: string | null;
  errorCode: string | null;
  receivedAt: string;
  nextAttemptAt: string | null;
  processedAt: string | null;
  journalEntryId: string | null;
  ignoredBy: string | null;
  ignoreReason: string | null;
  payload: unknown;
  targetType: string | null;
  targetId: string | null;
}

interface EventType {
  source: string;
  eventType: string;
  effect: string;
}

/** Where the record a typed event created or updated opens. */
const targetPaths: Record<string, (id: string) => string> = {
  Customer: (id) => `customers/${id}`,
  Supplier: (id) => `suppliers/${id}`,
  SalesInvoice: (id) => `sales-invoices/${id}`,
  PurchaseBill: (id) => `bills/${id}`,
  Project: () => "dimensions",
  GoodsReceived: (id) => `journals/${id}`,
  Payroll: (id) => `journals/${id}`,
};

interface InboxSummary {
  pending: number;
  failed: number;
  posted: number;
  ignored: number;
  oldestFailedAt: string | null;
  applied: number;
}

interface AccountMap {
  id: string;
  source: string;
  key: string;
  accountId: string;
}

const eventTones: Record<EventStatus, "gray" | "green" | "red" | "blue"> = {
  Pending: "gray",
  Posted: "green",
  Applied: "green",
  Failed: "red",
  Ignored: "blue",
};

export function IntegrationInbox() {
  const companyId = useCompanyId();
  const navigate = useNavigate();
  const [tab, setTab] = useState<"events" | "maps" | "types">("events");
  const [status, setStatus] = useState<EventStatus | "">("Failed");
  const [source, setSource] = useState("");
  const summary = useCompanyQuery<InboxSummary>(
    "integration-summary",
    "/integration/summary",
  );
  const events = useCompanyQuery<IntegrationEvent[]>(
    "integration-events",
    "/integration/events",
    { status: status || undefined, source: source || undefined },
    tab === "events",
  );

  return (
    <>
      <PageHeader
        title="Integration inbox"
        description="Business events from other systems (CRM, procurement, HRMIS payroll, projects, ServiceOps, CMMS, point of sale). Each posts at most one journal or updates one record; invoices and bills arrive as drafts for the normal approval. Failed events retry on their own; fix the cause (usually a missing account map or an unknown customer) and retry, or ignore them with a reason."
      />
      <QueryState query={summary}>
        {(s) => (
          <div className="mb-4 grid gap-4 sm:grid-cols-5">
            <Stat
              label="Failed"
              value={String(s.failed)}
              tone={s.failed ? "red" : undefined}
            />
            <Stat label="Pending" value={String(s.pending)} />
            <Stat label="Posted" value={String(s.posted)} tone="green" />
            <Stat label="Applied" value={String(s.applied)} tone="green" />
            <Stat label="Ignored" value={String(s.ignored)} />
            {s.oldestFailedAt && (
              <p className="text-sm text-red-700 sm:col-span-5">
                The oldest failure has waited since {dateTime(s.oldestFailedAt)}
                .
              </p>
            )}
          </div>
        )}
      </QueryState>
      <Tabs
        value={tab}
        onChange={setTab}
        tabs={[
          ["events", "Events"],
          ["maps", "Account maps"],
          ["types", "Event types"],
        ]}
      />
      {tab === "types" ? (
        <EventTypes />
      ) : tab === "events" ? (
        <>
          <div className="mb-3 flex gap-2">
            <Select
              aria-label="Status"
              className="w-40"
              value={status}
              onChange={(e) => setStatus(e.target.value as EventStatus | "")}
            >
              <option value="">All statuses</option>
              {(Object.keys(eventTones) as EventStatus[]).map((s) => (
                <option key={s}>{s}</option>
              ))}
            </Select>
            <Input
              aria-label="Source"
              placeholder="Source, e.g. pos"
              className="w-48"
              value={source}
              onChange={(e) => setSource(e.target.value)}
            />
          </div>
          <QueryState query={events}>
            {(items) => (
              <Table
                rows={items}
                rowKey={(e) => e.id}
                onRowClick={(e) =>
                  navigate(`/c/${companyId}/integration/events/${e.id}`)
                }
                empty="No events."
                columns={[
                  { header: "Received", cell: (e) => dateTime(e.receivedAt) },
                  { header: "Source", cell: (e) => e.source },
                  {
                    header: "Event",
                    cell: (e) => `${e.eventType} ${e.eventId}`,
                  },
                  {
                    header: "Status",
                    cell: (e) => (
                      <Badge tone={eventTones[e.status]}>{e.status}</Badge>
                    ),
                  },
                  {
                    header: "Attempts",
                    align: "right",
                    cell: (e) => e.attempts,
                  },
                  {
                    header: "Problem",
                    cell: (e) => (
                      <span className="text-red-700">
                        {e.status === "Failed" ? e.lastError : ""}
                      </span>
                    ),
                  },
                ]}
              />
            )}
          </QueryState>
        </>
      ) : (
        <AccountMaps />
      )}
    </>
  );
}

function EventTypes() {
  const types = useCompanyQuery<EventType[]>(
    "integration-event-types",
    "/integration/event-types",
  );
  return (
    <>
      <p className="mb-3 text-sm text-slate-600">
        Typed events from other Ecosys products. Any other event type posts its
        own <code>lines</code> (date, account code or mapped key, debit,
        credit). Default accounts can be remapped under Account maps:{" "}
        <code>grni</code> for procurement, <code>payroll.salaries</code>,{" "}
        <code>payroll.paye</code>, <code>payroll.net_pay</code> and others for
        HRMIS.
      </p>
      <QueryState query={types}>
        {(items) => (
          <Table
            dense
            rows={items}
            rowKey={(t) => `${t.source}/${t.eventType}`}
            columns={[
              { header: "Source", cell: (t) => <code>{t.source}</code> },
              { header: "Event type", cell: (t) => <code>{t.eventType}</code> },
              { header: "What happens", cell: (t) => t.effect },
            ]}
          />
        )}
      </QueryState>
    </>
  );
}

function AccountMaps() {
  const path = useCompanyPath();
  const { can } = useSession();
  const accounts = byId(useAccounts().data);
  const maps = useCompanyQuery<AccountMap[]>(
    "integration-maps",
    "/integration/account-maps",
  );
  const [f, setF] = useState({ source: "", key: "", accountId: "" });
  const save = useAction(
    () => api.put(path("/integration/account-maps"), f),
    () => setF({ ...f, key: "", accountId: "" }),
  );
  const remove = useAction((id: string) =>
    api.delete(path(`/integration/account-maps/${id}`)),
  );

  return (
    <>
      <p className="mb-3 text-sm text-slate-600">
        An event line names its account by chart code (<code>accountCode</code>)
        or by the source's own key (<code>account</code>, for example{" "}
        <code>pos.cash</code>). Map each key once per source.
      </p>
      {can(Permission.IntegrationManage) && (
        <form
          className="mb-4 flex flex-wrap items-end gap-2"
          onSubmit={(e) => {
            e.preventDefault();
            save.mutate();
          }}
        >
          <Field label="Source">
            {(id) => (
              <Input
                id={id}
                value={f.source}
                onChange={(e) => setF({ ...f, source: e.target.value })}
                required
              />
            )}
          </Field>
          <Field label="Key">
            {(id) => (
              <Input
                id={id}
                value={f.key}
                onChange={(e) => setF({ ...f, key: e.target.value })}
                required
              />
            )}
          </Field>
          <Field label="Account" className="w-72">
            {(id) => (
              <AccountSelect
                id={id}
                value={f.accountId}
                onChange={(v) => setF({ ...f, accountId: v })}
                required
              />
            )}
          </Field>
          <Button type="submit" busy={save.isPending}>
            Save map
          </Button>
          <ErrorMessage error={save.error ?? remove.error} />
        </form>
      )}
      <QueryState query={maps}>
        {(items) => (
          <Table
            dense
            rows={items}
            rowKey={(m) => m.id}
            empty="No maps yet."
            columns={[
              { header: "Source", cell: (m) => m.source },
              { header: "Key", cell: (m) => <code>{m.key}</code> },
              {
                header: "Account",
                cell: (m) => accountLabel(accounts.get(m.accountId)),
              },
              {
                header: "",
                align: "right",
                cell: (m) =>
                  can(Permission.IntegrationManage) && (
                    <Button variant="ghost" onClick={() => remove.mutate(m.id)}>
                      Remove
                    </Button>
                  ),
              },
            ]}
          />
        )}
      </QueryState>
    </>
  );
}

export function IntegrationEventDetail() {
  const { id } = useParams();
  const path = useCompanyPath();
  const companyId = useCompanyId();
  const event = useCompanyQuery<IntegrationEvent>(
    "integration-event",
    `/integration/events/${id}`,
  );
  const [reason, setReason] = useState<string | null>(null);
  const retry = useAction(() =>
    api.post(path(`/integration/events/${id}/retry`)),
  );
  const ignore = useAction(
    () => api.post(path(`/integration/events/${id}/ignore`), { reason }),
    () => setReason(null),
  );

  return (
    <QueryState query={event}>
      {(e) => (
        <>
          <PageHeader
            title={`${e.source} ${e.eventType} ${e.eventId}`}
            actions={
              e.status !== "Posted" &&
              e.status !== "Applied" && (
                <>
                  {e.status !== "Ignored" && (
                    <Button variant="secondary" onClick={() => setReason("")}>
                      Ignore…
                    </Button>
                  )}
                  <Button busy={retry.isPending} onClick={() => retry.mutate()}>
                    Retry now
                  </Button>
                </>
              )
            }
          />
          <ErrorMessage error={retry.error} />
          {reason !== null && (
            <form
              className="mb-4 flex items-end gap-2"
              onSubmit={(ev) => {
                ev.preventDefault();
                ignore.mutate();
              }}
            >
              <Field label="Why is it safe to ignore?" className="flex-1">
                {(fid) => (
                  <Input
                    id={fid}
                    value={reason}
                    onChange={(ev) => setReason(ev.target.value)}
                    required
                  />
                )}
              </Field>
              <Button variant="secondary" onClick={() => setReason(null)}>
                Cancel
              </Button>
              <Button type="submit" busy={ignore.isPending}>
                Ignore
              </Button>
              <ErrorMessage error={ignore.error} />
            </form>
          )}
          {e.status === "Failed" && (
            <p className="mb-4 rounded-md bg-red-50 p-3 text-sm text-red-800">
              {e.lastError} <span className="text-xs">({e.errorCode})</span>
            </p>
          )}
          <dl className="mb-6 grid grid-cols-2 gap-4 text-sm sm:grid-cols-4">
            <Info
              label="Status"
              value={<Badge tone={eventTones[e.status]}>{e.status}</Badge>}
            />
            <Info
              label="Occurred"
              value={e.occurredAt && dateTime(e.occurredAt)}
            />
            <Info label="Received" value={dateTime(e.receivedAt)} />
            <Info label="Attempts" value={String(e.attempts)} />
            <Info
              label="Next attempt"
              value={e.nextAttemptAt && dateTime(e.nextAttemptAt)}
            />
            <Info
              label="Processed"
              value={e.processedAt && dateTime(e.processedAt)}
            />
            <Info
              label="Journal"
              value={
                e.journalEntryId && (
                  <Link
                    className="text-brand-700 hover:underline"
                    to={`/c/${companyId}/journals/${e.journalEntryId}`}
                  >
                    Open
                  </Link>
                )
              }
            />
            <Info
              label="Record"
              value={
                e.targetType &&
                e.targetId && (
                  <Link
                    className="text-brand-700 hover:underline"
                    to={`/c/${companyId}/${targetPaths[e.targetType]?.(e.targetId) ?? ""}`}
                  >
                    {e.targetType}
                  </Link>
                )
              }
            />
            <Info
              label="Ignored"
              value={
                e.status === "Ignored" &&
                (e.ignoredBy
                  ? `${e.ignoredBy}: ${e.ignoreReason}`
                  : "Nothing to post")
              }
            />
          </dl>
          <Card title="Payload as received">
            <pre className="max-h-[32rem] overflow-auto text-xs">
              {JSON.stringify(e.payload, null, 2)}
            </pre>
          </Card>
        </>
      )}
    </QueryState>
  );
}

// ================================================================ Intercompany

interface IntercompanyLine {
  accountId: string;
  amount: number;
  description: string | null;
}

interface IntercompanyTransaction {
  id: string;
  number: string | null;
  sourceCompanyId: string;
  targetCompanyId: string;
  date: IsoDate;
  description: string;
  reference: string | null;
  sourceLines: IntercompanyLine[];
  targetLines: IntercompanyLine[];
  exchangeRate: number;
  sourceAmount: number;
  targetAmount: number;
  sourceJournalId: string | null;
  targetJournalId: string | null;
  createdBy: string;
  createdAt: string;
}

interface IntercompanyAccount {
  id: string;
  counterpartyCompanyId: string;
  accountId: string;
}

interface BalanceRow {
  companyId: string;
  companyCode: string;
  counterpartyId: string;
  counterpartyCode: string;
  currency: string;
  balance: number;
  counterpartyCurrency: string;
  counterpartyBalance: number;
  rate: number | null;
  counterpartyTranslated: number | null;
  difference: number | null;
  problem: string | null;
}

export function Intercompany() {
  const companyId = useCompanyId();
  const navigate = useNavigate();
  const { can } = useSession();
  const [tab, setTab] = useState<
    "transactions" | "accounts" | "reconciliation"
  >("transactions");
  const companies = byId(useCompanies().data);
  const list = useCompanyQuery<IntercompanyTransaction[]>(
    "intercompany",
    "/intercompany/transactions",
    undefined,
    tab === "transactions",
  );

  return (
    <>
      <PageHeader
        title="Intercompany"
        description="A transaction between two companies posts in both at once, through each side's intercompany account, so the balances always mirror each other."
        actions={
          can(Permission.IntercompanyManage) && (
            <Button
              onClick={() => navigate(`/c/${companyId}/intercompany/new`)}
            >
              New transaction
            </Button>
          )
        }
      />
      <Tabs
        value={tab}
        onChange={setTab}
        tabs={[
          ["transactions", "Transactions"],
          ["accounts", "Intercompany accounts"],
          ["reconciliation", "Reconciliation"],
        ]}
      />
      {tab === "transactions" && (
        <QueryState query={list}>
          {(items) => (
            <Table
              rows={items}
              rowKey={(t) => t.id}
              onRowClick={(t) =>
                navigate(`/c/${companyId}/intercompany/${t.id}`)
              }
              empty="No intercompany transactions."
              columns={[
                { header: "Number", cell: (t) => t.number },
                { header: "Date", cell: (t) => date(t.date) },
                {
                  header: "From",
                  cell: (t) => companies.get(t.sourceCompanyId)?.code,
                },
                {
                  header: "To",
                  cell: (t) => companies.get(t.targetCompanyId)?.code,
                },
                { header: "Description", cell: (t) => t.description },
                {
                  header: "Amount",
                  align: "right",
                  cell: (t) => money(Math.abs(t.sourceAmount)),
                },
              ]}
            />
          )}
        </QueryState>
      )}
      {tab === "accounts" && <IntercompanyAccounts />}
      {tab === "reconciliation" && <IntercompanyReconciliationView />}
    </>
  );
}

function IntercompanyAccounts() {
  const companyId = useCompanyId();
  const path = useCompanyPath();
  const { can } = useSession();
  const companies = useCompanies();
  const accounts = byId(useAccounts().data);
  const list = useCompanyQuery<IntercompanyAccount[]>(
    "intercompany-accounts",
    "/intercompany/accounts",
  );
  const [f, setF] = useState({ counterpartyCompanyId: "", accountId: "" });
  const save = useAction(
    () => api.put(path("/intercompany/accounts"), f),
    () => setF({ counterpartyCompanyId: "", accountId: "" }),
  );
  const others = (companies.data ?? []).filter((c) => c.id !== companyId);
  const companyMap = byId(companies.data);

  return (
    <>
      <p className="mb-3 text-sm text-slate-600">
        One account per counterparty: a postable asset or liability account that
        is not a control account, such as "Due from Savanna Uganda".
      </p>
      {can(Permission.IntercompanyManage) && (
        <form
          className="mb-4 flex flex-wrap items-end gap-2"
          onSubmit={(e) => {
            e.preventDefault();
            save.mutate();
          }}
        >
          <Field label="Counterparty">
            {(id) => (
              <Select
                id={id}
                value={f.counterpartyCompanyId}
                onChange={(e) =>
                  setF({ ...f, counterpartyCompanyId: e.target.value })
                }
                required
              >
                <option value="">Choose a company</option>
                {others.map((c) => (
                  <option key={c.id} value={c.id}>
                    {c.code} {c.name}
                  </option>
                ))}
              </Select>
            )}
          </Field>
          <Field label="Account" className="w-72">
            {(id) => (
              <AccountSelect
                id={id}
                value={f.accountId}
                onChange={(v) => setF({ ...f, accountId: v })}
                filter={(a) =>
                  (a.type === "Asset" || a.type === "Liability") &&
                  !a.isControlAccount
                }
                required
              />
            )}
          </Field>
          <Button type="submit" busy={save.isPending}>
            Save
          </Button>
          <ErrorMessage error={save.error} />
        </form>
      )}
      <QueryState query={list}>
        {(items) => (
          <Table
            dense
            rows={items}
            rowKey={(a) => a.id}
            empty="No intercompany accounts set."
            columns={[
              {
                header: "Counterparty",
                cell: (a) =>
                  `${companyMap.get(a.counterpartyCompanyId)?.code ?? ""} ${companyMap.get(a.counterpartyCompanyId)?.name ?? ""}`,
              },
              {
                header: "Account",
                cell: (a) => accountLabel(accounts.get(a.accountId)),
              },
            ]}
          />
        )}
      </QueryState>
    </>
  );
}

function IntercompanyReconciliationView() {
  const [asOf, setAsOf] = useState(today());
  const rec = useQuery({
    queryKey: ["intercompany-reconciliation", asOf],
    queryFn: () =>
      api.get<{ asOf: IsoDate; pairs: BalanceRow[]; reconciled: boolean }>(
        "/api/v1/intercompany/reconciliation",
        { asOf },
      ),
  });
  return (
    <>
      <div className="mb-3 flex items-end gap-4">
        <Field label="As at">
          {(id) => (
            <Input
              id={id}
              type="date"
              value={asOf}
              onChange={(e) => setAsOf(e.target.value)}
            />
          )}
        </Field>
      </div>
      <QueryState query={rec}>
        {(r) => (
          <>
            <p
              className={`mb-3 text-sm font-medium ${r.reconciled ? "text-emerald-700" : "text-red-700"}`}
            >
              {r.reconciled
                ? "Every pair of intercompany balances agrees."
                : "Some balances do not agree. A posting on one side only, or exchange movement on a foreign balance, is the usual cause."}
            </p>
            <Table
              dense
              rows={r.pairs}
              rowKey={(p) => `${p.companyId}-${p.counterpartyId}`}
              empty="No intercompany balances."
              columns={[
                { header: "Company", cell: (p) => p.companyCode },
                { header: "Counterparty", cell: (p) => p.counterpartyCode },
                {
                  header: "Balance",
                  align: "right",
                  cell: (p) => `${money(p.balance)} ${p.currency}`,
                },
                {
                  header: "Their balance",
                  align: "right",
                  cell: (p) =>
                    `${money(p.counterpartyBalance)} ${p.counterpartyCurrency}`,
                },
                { header: "Rate", align: "right", cell: (p) => p.rate ?? "" },
                {
                  header: "Translated",
                  align: "right",
                  cell: (p) =>
                    p.counterpartyTranslated == null
                      ? ""
                      : money(p.counterpartyTranslated),
                },
                {
                  header: "Difference",
                  align: "right",
                  cell: (p) => (
                    <span className={p.difference ? "text-red-700" : ""}>
                      {p.difference == null ? "" : money(p.difference)}
                    </span>
                  ),
                },
                {
                  header: "Problem",
                  cell: (p) => (
                    <span className="text-red-700">{p.problem}</span>
                  ),
                },
              ]}
            />
          </>
        )}
      </QueryState>
    </>
  );
}

interface DraftIcLine {
  key: number;
  accountId: string;
  debit: string;
  credit: string;
  description: string;
}

let icKey = 1;
const blankIc = (): DraftIcLine => ({
  key: icKey++,
  accountId: "",
  debit: "",
  credit: "",
  description: "",
});
const icAmount = (l: DraftIcLine) =>
  (parseAmount(l.debit) || 0) - (parseAmount(l.credit) || 0);

function IcLines({
  title,
  lines,
  setLines,
  accounts,
  currency,
}: {
  title: string;
  lines: DraftIcLine[];
  setLines: (l: DraftIcLine[]) => void;
  accounts: Account[];
  currency: string;
}) {
  const update = (key: number, patch: Partial<DraftIcLine>) =>
    setLines(lines.map((l) => (l.key === key ? { ...l, ...patch } : l)));
  const net = sum(lines.map(icAmount));
  const options = accounts.filter(
    (a) => a.isPostable && a.isActive && !a.isControlAccount,
  );
  return (
    <Card title={`${title} (${currency})`}>
      <table className="w-full text-sm">
        <thead>
          <tr className="text-left text-xs text-slate-500">
            <th className="pb-1">Account</th>
            <th className="pb-1">Description</th>
            <th className="pb-1 text-right">Debit</th>
            <th className="pb-1 text-right">Credit</th>
            <th />
          </tr>
        </thead>
        <tbody>
          {lines.map((l, i) => (
            <tr key={l.key}>
              <td className="pr-2 pb-1">
                <Select
                  aria-label={`Line ${i + 1} account`}
                  value={l.accountId}
                  onChange={(e) => update(l.key, { accountId: e.target.value })}
                  required
                >
                  <option value="">Choose an account</option>
                  {options.map((a) => (
                    <option key={a.id} value={a.id}>
                      {a.code} {a.name}
                    </option>
                  ))}
                </Select>
              </td>
              <td className="pr-2 pb-1">
                <Input
                  aria-label={`Line ${i + 1} description`}
                  value={l.description}
                  onChange={(e) =>
                    update(l.key, { description: e.target.value })
                  }
                />
              </td>
              <td className="w-32 pr-2 pb-1">
                <AmountInput
                  aria-label={`Line ${i + 1} debit`}
                  value={l.debit}
                  onChange={(e) =>
                    update(l.key, { debit: e.target.value, credit: "" })
                  }
                />
              </td>
              <td className="w-32 pr-2 pb-1">
                <AmountInput
                  aria-label={`Line ${i + 1} credit`}
                  value={l.credit}
                  onChange={(e) =>
                    update(l.key, { credit: e.target.value, debit: "" })
                  }
                />
              </td>
              <td className="pb-1">
                {lines.length > 1 && (
                  <Button
                    variant="ghost"
                    onClick={() =>
                      setLines(lines.filter((x) => x.key !== l.key))
                    }
                  >
                    Remove
                  </Button>
                )}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
      <div className="mt-2 flex items-center justify-between text-sm">
        <Button
          variant="secondary"
          onClick={() => setLines([...lines, blankIc()])}
        >
          Add line
        </Button>
        <span className="text-slate-600">
          Intercompany account line:{" "}
          {net === 0
            ? "nothing"
            : `${net > 0 ? "credit" : "debit"} ${money(Math.abs(net))}`}
        </span>
      </div>
    </Card>
  );
}

export function IntercompanyForm() {
  const companyId = useCompanyId();
  const path = useCompanyPath();
  const navigate = useNavigate();
  const company = useCompany();
  const companies = useCompanies();
  const own = useAccounts();
  const [targetId, setTargetId] = useState("");
  const target = useCompanyAccounts(targetId);
  const [f, setF] = useState({
    date: today(),
    description: "",
    reference: "",
    exchangeRate: "",
  });
  const [sourceLines, setSourceLines] = useState<DraftIcLine[]>([blankIc()]);
  const [targetLines, setTargetLines] = useState<DraftIcLine[]>([blankIc()]);
  const targetCompany = (companies.data ?? []).find((c) => c.id === targetId);
  const foreign =
    !!targetCompany &&
    targetCompany.baseCurrency !== company.data?.baseCurrency;
  const toLines = (ls: DraftIcLine[]) =>
    ls.map((l) => ({
      accountId: l.accountId,
      amount: icAmount(l),
      description: l.description || null,
    }));
  const save = useAction(
    () =>
      api.post<IntercompanyTransaction>(path("/intercompany/transactions"), {
        targetCompanyId: targetId,
        date: f.date,
        description: f.description,
        reference: f.reference || null,
        exchangeRate: f.exchangeRate ? parseAmount(f.exchangeRate) : null,
        sourceLines: toLines(sourceLines),
        targetLines: toLines(targetLines),
      }),
    (t) => navigate(`/c/${companyId}/intercompany/${t.id}`),
  );

  return (
    <>
      <PageHeader
        title="New intercompany transaction"
        description="Enter each company's own lines, for example a management fee as income here and as an expense there. The intercompany account lines are added for you, and the two must mirror each other."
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
            <Field label="Counterparty">
              {(id) => (
                <Select
                  id={id}
                  value={targetId}
                  onChange={(e) => setTargetId(e.target.value)}
                  required
                >
                  <option value="">Choose a company</option>
                  {(companies.data ?? [])
                    .filter((c) => c.id !== companyId)
                    .map((c) => (
                      <option key={c.id} value={c.id}>
                        {c.code} {c.name} ({c.baseCurrency})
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
                  value={f.date}
                  onChange={(e) => setF({ ...f, date: e.target.value })}
                  required
                />
              )}
            </Field>
            <Field label="Description">
              {(id) => (
                <Input
                  id={id}
                  value={f.description}
                  onChange={(e) => setF({ ...f, description: e.target.value })}
                  required
                />
              )}
            </Field>
            <Field label="Reference">
              {(id) => (
                <Input
                  id={id}
                  value={f.reference}
                  onChange={(e) => setF({ ...f, reference: e.target.value })}
                />
              )}
            </Field>
            {foreign && (
              <Field
                label={`Rate: ${targetCompany!.baseCurrency} per ${company.data?.baseCurrency}`}
                hint="Blank: the stored rate for the date"
              >
                {(id) => (
                  <AmountInput
                    id={id}
                    value={f.exchangeRate}
                    onChange={(e) =>
                      setF({ ...f, exchangeRate: e.target.value })
                    }
                  />
                )}
              </Field>
            )}
          </div>
        </Card>
        <IcLines
          title={`${company.data?.code ?? "This company"}`}
          lines={sourceLines}
          setLines={setSourceLines}
          accounts={own.data ?? []}
          currency={company.data?.baseCurrency ?? ""}
        />
        {targetId && (
          <IcLines
            title={targetCompany?.code ?? "Counterparty"}
            lines={targetLines}
            setLines={setTargetLines}
            accounts={target.data ?? []}
            currency={targetCompany?.baseCurrency ?? ""}
          />
        )}
        <ErrorMessage error={save.error} />
        <div className="flex justify-end gap-2">
          <Button variant="secondary" onClick={() => navigate(-1)}>
            Cancel
          </Button>
          <Button type="submit" busy={save.isPending} disabled={!targetId}>
            Post in both companies
          </Button>
        </div>
      </form>
    </>
  );
}

export function IntercompanyDetail() {
  const { id } = useParams();
  const companyId = useCompanyId();
  const companies = byId(useCompanies().data);
  const t = useCompanyQuery<IntercompanyTransaction>(
    "intercompany-transaction",
    `/intercompany/transactions/${id}`,
  );
  const sourceAccounts = byId(
    useCompanyAccounts(t.data?.sourceCompanyId ?? "").data,
  );
  const targetAccounts = byId(
    useCompanyAccounts(t.data?.targetCompanyId ?? "").data,
  );
  const side = (
    title: string,
    lines: IntercompanyLine[],
    accounts: Map<string, Account>,
    journalCompany: string,
    journalId: string | null,
  ) => (
    <Card
      title={title}
      actions={
        journalId && (
          <Link
            className="text-sm text-brand-700 hover:underline"
            to={`/c/${journalCompany}/journals/${journalId}`}
          >
            {journalCompany === companyId
              ? "Journal"
              : `Journal in ${companies.get(journalCompany)?.code ?? "the other company"}`}
          </Link>
        )
      }
    >
      <Table
        dense
        rows={lines}
        rowKey={(l) => String(lines.indexOf(l))}
        columns={[
          {
            header: "Account",
            cell: (l) => accountLabel(accounts.get(l.accountId)),
          },
          { header: "Description", cell: (l) => l.description },
          {
            header: "Debit",
            align: "right",
            cell: (l) => (l.amount > 0 ? money(l.amount) : ""),
          },
          {
            header: "Credit",
            align: "right",
            cell: (l) => (l.amount < 0 ? money(-l.amount) : ""),
          },
        ]}
      />
    </Card>
  );

  return (
    <QueryState query={t}>
      {(x) => (
        <>
          <PageHeader title={`${x.number ?? ""} ${x.description}`} />
          <dl className="mb-6 grid grid-cols-2 gap-4 text-sm sm:grid-cols-4">
            <Info label="Date" value={date(x.date)} />
            <Info label="From" value={companies.get(x.sourceCompanyId)?.name} />
            <Info label="To" value={companies.get(x.targetCompanyId)?.name} />
            <Info label="Reference" value={x.reference} />
            <Info
              label="Intercompany amount"
              value={`${money(x.sourceAmount)} / ${money(x.targetAmount)}`}
            />
            <Info label="Rate" value={String(x.exchangeRate)} />
            <Info
              label="Posted by"
              value={`${x.createdBy}, ${dateTime(x.createdAt)}`}
            />
          </dl>
          <div className="grid gap-4 lg:grid-cols-2">
            {side(
              companies.get(x.sourceCompanyId)?.code ?? "Source",
              x.sourceLines,
              sourceAccounts,
              x.sourceCompanyId,
              x.sourceJournalId,
            )}
            {side(
              companies.get(x.targetCompanyId)?.code ?? "Target",
              x.targetLines,
              targetAccounts,
              x.targetCompanyId,
              x.targetJournalId,
            )}
          </div>
        </>
      )}
    </QueryState>
  );
}

// ================================================================ Consolidation

interface GroupMember {
  companyId: string;
  ownershipPercent: number;
  historicalRate: number | null;
  investmentAccountCode: string | null;
}

interface ConsolidationGroup {
  id: string;
  name: string;
  parentCompanyId: string;
  currency: string;
  members: GroupMember[];
}

interface AdjustmentLine {
  accountCode: string;
  amount: number;
  description: string | null;
}

interface Adjustment {
  id: string;
  date: IsoDate;
  description: string;
  lines: AdjustmentLine[];
  createdBy: string;
  createdAt: string;
}

interface ConsolidationResult {
  groupName: string;
  currency: string;
  from: IsoDate;
  to: IsoDate;
  members: {
    companyId: string;
    code: string;
    name: string;
    currency: string;
    ownershipPercent: number;
    closingRate: number;
    averageRate: number;
    historicalRate: number;
  }[];
  rows: {
    code: string;
    name: string;
    type: string;
    members: number[];
    eliminations: number;
    adjustments: number;
    consolidated: number;
  }[];
  summary: {
    totalAssets: number;
    totalLiabilities: number;
    totalEquity: number;
    revenue: number;
    expenses: number;
    profit: number;
    profitAttributableToOwners: number;
    profitAttributableToNci: number;
    intercompanyDifference: number;
    check: number;
  };
  notes: string[];
}

export function ConsolidationGroups() {
  const companyId = useCompanyId();
  const navigate = useNavigate();
  const { can } = useSession();
  const companies = byId(useCompanies().data);
  const groups = useQuery({
    queryKey: ["consolidation-groups"],
    queryFn: () =>
      api.get<ConsolidationGroup[]>("/api/v1/consolidation-groups"),
  });
  const [creating, setCreating] = useState(false);

  return (
    <>
      <PageHeader
        title="Consolidation"
        description="Group accounts under IFRS 10 and IAS 21, worked out from the members' ledgers when you ask. Nothing is posted to any company."
        actions={
          can(Permission.ConsolidationManage) && (
            <Button onClick={() => setCreating(true)}>New group</Button>
          )
        }
      />
      {creating && <GroupEditor onDone={() => setCreating(false)} />}
      <QueryState query={groups}>
        {(items) => (
          <Table
            rows={items}
            rowKey={(g) => g.id}
            onRowClick={(g) =>
              navigate(`/c/${companyId}/consolidation/${g.id}`)
            }
            empty="No groups yet."
            columns={[
              { header: "Group", cell: (g) => g.name },
              {
                header: "Parent",
                cell: (g) => companies.get(g.parentCompanyId)?.name,
              },
              { header: "Currency", cell: (g) => g.currency },
              {
                header: "Members",
                cell: (g) =>
                  g.members
                    .filter((m) => m.companyId !== g.parentCompanyId)
                    .map(
                      (m) =>
                        `${companies.get(m.companyId)?.code ?? "?"} ${m.ownershipPercent}%`,
                    )
                    .join(", "),
              },
            ]}
          />
        )}
      </QueryState>
    </>
  );
}

interface DraftMember {
  companyId: string;
  ownershipPercent: string;
  historicalRate: string;
  investmentAccountCode: string;
}

function GroupEditor({
  group,
  onDone,
}: {
  group?: ConsolidationGroup;
  onDone: () => void;
}) {
  const companyId = useCompanyId();
  const companies = useCompanies();
  const [name, setName] = useState(group?.name ?? "");
  const [parentId, setParentId] = useState(group?.parentCompanyId ?? companyId);
  const [members, setMembers] = useState<DraftMember[]>(
    group?.members
      .filter((m) => m.companyId !== group.parentCompanyId)
      .map((m) => ({
        companyId: m.companyId,
        ownershipPercent: String(m.ownershipPercent),
        historicalRate:
          m.historicalRate == null ? "" : String(m.historicalRate),
        investmentAccountCode: m.investmentAccountCode ?? "",
      })) ?? [],
  );
  const update = (i: number, patch: Partial<DraftMember>) =>
    setMembers(members.map((m, j) => (j === i ? { ...m, ...patch } : m)));
  const save = useAction(() => {
    const body = {
      name,
      parentCompanyId: parentId,
      members: members.map((m) => ({
        companyId: m.companyId,
        ownershipPercent: parseAmount(m.ownershipPercent) || 100,
        historicalRate: m.historicalRate ? parseAmount(m.historicalRate) : null,
        investmentAccountCode: m.investmentAccountCode || null,
      })),
    };
    return group
      ? api.put(`/api/v1/consolidation-groups/${group.id}`, body)
      : api.post("/api/v1/consolidation-groups", body);
  }, onDone);
  const all = companies.data ?? [];

  return (
    <Card title={group ? "Edit group" : "New group"} className="mb-4">
      <form
        className="space-y-4"
        onSubmit={(e) => {
          e.preventDefault();
          save.mutate();
        }}
      >
        <div className="grid gap-4 sm:grid-cols-3">
          <Field label="Name">
            {(id) => (
              <Input
                id={id}
                value={name}
                onChange={(e) => setName(e.target.value)}
                required
              />
            )}
          </Field>
          <Field label="Parent" hint="Its base currency is the group's">
            {(id) => (
              <Select
                id={id}
                value={parentId}
                onChange={(e) => setParentId(e.target.value)}
                disabled={!!group}
                required
              >
                {all.map((c) => (
                  <option key={c.id} value={c.id}>
                    {c.code} {c.name} ({c.baseCurrency})
                  </option>
                ))}
              </Select>
            )}
          </Field>
        </div>
        <table className="w-full text-sm">
          <thead>
            <tr className="text-left text-xs text-slate-500">
              <th className="pb-1">Subsidiary</th>
              <th className="pb-1">Ownership %</th>
              <th className="pb-1">Historical rate</th>
              <th className="pb-1">Parent's investment account code</th>
              <th />
            </tr>
          </thead>
          <tbody>
            {members.map((m, i) => (
              <tr key={i}>
                <td className="pr-2 pb-1">
                  <Select
                    aria-label="Subsidiary"
                    value={m.companyId}
                    onChange={(e) => update(i, { companyId: e.target.value })}
                    required
                  >
                    <option value="">Choose</option>
                    {all
                      .filter((c) => c.id !== parentId)
                      .map((c) => (
                        <option key={c.id} value={c.id}>
                          {c.code} {c.name} ({c.baseCurrency})
                        </option>
                      ))}
                  </Select>
                </td>
                <td className="pr-2 pb-1">
                  <AmountInput
                    aria-label="Ownership percent"
                    value={m.ownershipPercent}
                    onChange={(e) =>
                      update(i, { ownershipPercent: e.target.value })
                    }
                  />
                </td>
                <td className="pr-2 pb-1">
                  <AmountInput
                    aria-label="Historical rate"
                    placeholder="Foreign only"
                    value={m.historicalRate}
                    onChange={(e) =>
                      update(i, { historicalRate: e.target.value })
                    }
                  />
                </td>
                <td className="pr-2 pb-1">
                  <Input
                    aria-label="Investment account code"
                    placeholder="e.g. 1600"
                    value={m.investmentAccountCode}
                    onChange={(e) =>
                      update(i, { investmentAccountCode: e.target.value })
                    }
                  />
                </td>
                <td className="pb-1">
                  <Button
                    variant="ghost"
                    onClick={() =>
                      setMembers(members.filter((_, j) => j !== i))
                    }
                  >
                    Remove
                  </Button>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
        <div className="flex items-center justify-between gap-2">
          <Button
            variant="secondary"
            onClick={() =>
              setMembers([
                ...members,
                {
                  companyId: "",
                  ownershipPercent: "100",
                  historicalRate: "",
                  investmentAccountCode: "",
                },
              ])
            }
          >
            Add subsidiary
          </Button>
          <div className="flex gap-2">
            <ErrorMessage error={save.error} />
            <Button variant="secondary" onClick={onDone}>
              Cancel
            </Button>
            <Button type="submit" busy={save.isPending}>
              Save
            </Button>
          </div>
        </div>
      </form>
    </Card>
  );
}

export function ConsolidationGroupDetail() {
  const { id } = useParams();
  const { can } = useSession();
  const [search, setSearch] = useSearchParams();
  const year = today().slice(0, 4);
  const from = search.get("from") ?? `${year}-01-01`;
  const to = search.get("to") ?? today();
  const [tab, setTab] = useState<"accounts" | "adjustments">("accounts");
  const [editing, setEditing] = useState(false);
  const group = useQuery({
    queryKey: ["consolidation-group", id],
    queryFn: () =>
      api.get<ConsolidationGroup>(`/api/v1/consolidation-groups/${id}`),
  });
  const result = useQuery({
    queryKey: ["consolidation", id, from, to],
    queryFn: () =>
      api.get<ConsolidationResult>(
        `/api/v1/consolidation-groups/${id}/consolidation`,
        { from, to },
      ),
    enabled: tab === "accounts",
  });

  return (
    <QueryState query={group}>
      {(g) => (
        <>
          <PageHeader
            title={g.name}
            description={`Presented in ${g.currency}. Balance sheet items at ${date(to)}; income and expenses for the period.`}
            actions={
              <>
                <Field label="From">
                  {(fid) => (
                    <Input
                      id={fid}
                      type="date"
                      value={from}
                      onChange={(e) => setSearch({ from: e.target.value, to })}
                    />
                  )}
                </Field>
                <Field label="To">
                  {(fid) => (
                    <Input
                      id={fid}
                      type="date"
                      value={to}
                      onChange={(e) => setSearch({ from, to: e.target.value })}
                    />
                  )}
                </Field>
                {can(Permission.ConsolidationManage) && (
                  <Button
                    variant="secondary"
                    className="self-end"
                    onClick={() => setEditing(!editing)}
                  >
                    Edit group
                  </Button>
                )}
                <Button
                  variant="secondary"
                  className="self-end"
                  onClick={() => window.print()}
                >
                  Print
                </Button>
              </>
            }
          />
          {editing && (
            <GroupEditor group={g} onDone={() => setEditing(false)} />
          )}
          <Tabs
            value={tab}
            onChange={setTab}
            tabs={[
              ["accounts", "Consolidated trial balance"],
              ["adjustments", "Group adjustments"],
            ]}
          />
          {tab === "accounts" ? (
            <QueryState query={result}>
              {(r) => <ConsolidationView result={r} />}
            </QueryState>
          ) : (
            <Adjustments groupId={g.id} />
          )}
        </>
      )}
    </QueryState>
  );
}

function ConsolidationView({ result: r }: { result: ConsolidationResult }) {
  const s = r.summary;
  return (
    <>
      <div className="mb-4 grid gap-4 sm:grid-cols-4">
        <Stat label="Total assets" value={money(s.totalAssets)} />
        <Stat label="Total liabilities" value={money(s.totalLiabilities)} />
        <Stat label="Total equity" value={money(s.totalEquity)} />
        <Stat label="Profit for the period" value={money(s.profit)} />
        <Stat
          label="Attributable to owners"
          value={money(s.profitAttributableToOwners)}
        />
        <Stat
          label="Non-controlling interests"
          value={money(s.profitAttributableToNci)}
        />
        <Stat
          label="Intercompany difference"
          value={money(s.intercompanyDifference)}
          tone={s.intercompanyDifference ? "red" : undefined}
        />
        <Stat
          label="Balance check"
          value={money(s.check)}
          tone={s.check ? "red" : "green"}
        />
      </div>
      <Table
        dense
        rows={r.rows}
        rowKey={(row) => row.code}
        columns={[
          { header: "Code", cell: (row) => row.code },
          { header: "Account", cell: (row) => row.name },
          ...r.members.map((m, i) => ({
            header: `${m.code} (${m.ownershipPercent}%)`,
            align: "right" as const,
            cell: (row: ConsolidationResult["rows"][number]) =>
              money(row.members[i] ?? 0),
          })),
          {
            header: "Eliminations",
            align: "right",
            cell: (row) => (row.eliminations ? money(row.eliminations) : ""),
          },
          {
            header: "Adjustments",
            align: "right",
            cell: (row) => (row.adjustments ? money(row.adjustments) : ""),
          },
          {
            header: "Group",
            align: "right",
            cell: (row) => <strong>{money(row.consolidated)}</strong>,
          },
        ]}
      />
      <p className="mt-2 text-xs text-slate-500">
        Debits positive, credits negative. Member columns are translated into{" "}
        {r.currency}.
      </p>
      <Card title="Translation rates" className="mt-6">
        <Table
          dense
          rows={r.members}
          rowKey={(m) => m.companyId}
          columns={[
            { header: "Company", cell: (m) => `${m.code} ${m.name}` },
            { header: "Currency", cell: (m) => m.currency },
            { header: "Closing", align: "right", cell: (m) => m.closingRate },
            { header: "Average", align: "right", cell: (m) => m.averageRate },
            {
              header: "Historical",
              align: "right",
              cell: (m) => m.historicalRate,
            },
          ]}
        />
      </Card>
      {r.notes.length > 0 && (
        <Card title="Notes" className="mt-4">
          <ul className="list-disc space-y-1 pl-5 text-sm text-slate-700">
            {r.notes.map((n) => (
              <li key={n}>{n}</li>
            ))}
          </ul>
        </Card>
      )}
    </>
  );
}

function Adjustments({ groupId }: { groupId: string }) {
  const { can } = useSession();
  const list = useQuery({
    queryKey: ["consolidation-adjustments", groupId],
    queryFn: () =>
      api.get<Adjustment[]>(
        `/api/v1/consolidation-groups/${groupId}/adjustments`,
      ),
  });
  const [f, setF] = useState({ date: today(), description: "" });
  const [lines, setLines] = useState([
    { accountCode: "", debit: "", credit: "" },
    { accountCode: "", debit: "", credit: "" },
  ]);
  const amount = (l: { debit: string; credit: string }) =>
    (parseAmount(l.debit) || 0) - (parseAmount(l.credit) || 0);
  const out = sum(lines.map(amount));
  const save = useAction(
    () =>
      api.post(`/api/v1/consolidation-groups/${groupId}/adjustments`, {
        ...f,
        lines: lines
          .filter((l) => l.accountCode)
          .map((l) => ({ accountCode: l.accountCode, amount: amount(l) })),
      }),
    () => {
      setF({ date: today(), description: "" });
      setLines([
        { accountCode: "", debit: "", credit: "" },
        { accountCode: "", debit: "", credit: "" },
      ]);
    },
  );
  const remove = useAction((adjId: string) =>
    api.delete(`/api/v1/consolidation-groups/${groupId}/adjustments/${adjId}`),
  );
  const manage = can(Permission.ConsolidationManage);

  return (
    <>
      <p className="mb-3 text-sm text-slate-600">
        Entries that exist only in the group accounts, such as unrealised profit
        in stock. They use the group chart codes and apply to every period
        containing their date.
      </p>
      {manage && (
        <Card title="New adjustment" className="mb-4">
          <form
            className="space-y-3"
            onSubmit={(e) => {
              e.preventDefault();
              save.mutate();
            }}
          >
            <div className="grid gap-4 sm:grid-cols-3">
              <Field label="Date">
                {(id) => (
                  <Input
                    id={id}
                    type="date"
                    value={f.date}
                    onChange={(e) => setF({ ...f, date: e.target.value })}
                    required
                  />
                )}
              </Field>
              <Field label="Description" className="sm:col-span-2">
                {(id) => (
                  <Input
                    id={id}
                    value={f.description}
                    onChange={(e) =>
                      setF({ ...f, description: e.target.value })
                    }
                    required
                  />
                )}
              </Field>
            </div>
            {lines.map((l, i) => (
              <div key={i} className="grid grid-cols-3 gap-2">
                <Input
                  aria-label={`Line ${i + 1} account code`}
                  placeholder="Account code"
                  value={l.accountCode}
                  onChange={(e) =>
                    setLines(
                      lines.map((x, j) =>
                        j === i ? { ...x, accountCode: e.target.value } : x,
                      ),
                    )
                  }
                />
                <AmountInput
                  aria-label={`Line ${i + 1} debit`}
                  placeholder="Debit"
                  value={l.debit}
                  onChange={(e) =>
                    setLines(
                      lines.map((x, j) =>
                        j === i
                          ? { ...x, debit: e.target.value, credit: "" }
                          : x,
                      ),
                    )
                  }
                />
                <AmountInput
                  aria-label={`Line ${i + 1} credit`}
                  placeholder="Credit"
                  value={l.credit}
                  onChange={(e) =>
                    setLines(
                      lines.map((x, j) =>
                        j === i
                          ? { ...x, credit: e.target.value, debit: "" }
                          : x,
                      ),
                    )
                  }
                />
              </div>
            ))}
            <div className="flex items-center justify-between">
              <Button
                variant="secondary"
                onClick={() =>
                  setLines([
                    ...lines,
                    { accountCode: "", debit: "", credit: "" },
                  ])
                }
              >
                Add line
              </Button>
              <div className="flex items-center gap-2">
                <span
                  className={`text-sm ${out ? "text-red-700" : "text-slate-500"}`}
                >
                  {out ? `Out of balance by ${money(out)}` : "Balanced"}
                </span>
                <ErrorMessage error={save.error} />
                <Button
                  type="submit"
                  busy={save.isPending}
                  disabled={out !== 0}
                >
                  Add adjustment
                </Button>
              </div>
            </div>
          </form>
        </Card>
      )}
      <ErrorMessage error={remove.error} />
      <QueryState query={list}>
        {(items) => (
          <Table
            dense
            rows={items}
            rowKey={(a) => a.id}
            empty="No group adjustments."
            columns={[
              { header: "Date", cell: (a) => date(a.date) },
              { header: "Description", cell: (a) => a.description },
              {
                header: "Lines",
                cell: (a) =>
                  a.lines
                    .map(
                      (l) =>
                        `${l.accountCode} ${l.amount > 0 ? "Dr" : "Cr"} ${money(Math.abs(l.amount))}`,
                    )
                    .join("; "),
              },
              { header: "By", cell: (a) => a.createdBy },
              {
                header: "",
                align: "right",
                cell: (a) =>
                  manage && (
                    <Button variant="ghost" onClick={() => remove.mutate(a.id)}>
                      Delete
                    </Button>
                  ),
              },
            ]}
          />
        )}
      </QueryState>
    </>
  );
}

// ================================================================ Financial intelligence

interface Finding {
  kind: string;
  severity: "Low" | "Medium" | "High";
  title: string;
  detail: string;
  date: IsoDate | null;
  amount: number | null;
  entityType: string | null;
  entityId: string | null;
}

interface AnomalyReport {
  findings: Finding[];
  benford: {
    count: number;
    observed: number[];
    expected: number[];
    mad: number | null;
    conformity: string;
  };
}

interface KeyIndicators {
  currency: string;
  cash: number;
  currentAssets: number;
  currentLiabilities: number;
  currentRatio: number | null;
  quickRatio: number | null;
  revenue: number;
  grossProfit: number;
  grossMarginPercent: number | null;
  netProfit: number;
  netMarginPercent: number | null;
  debtorDays: number | null;
  creditorDays: number | null;
  monthlyNetCashBurn: number | null;
  cashRunwayMonths: number | null;
}

interface CashForecast {
  currency: string;
  openingCash: number;
  weeks: {
    week: number;
    start: IsoDate;
    end: IsoDate;
    opening: number;
    receipts: number;
    payments: number;
    closing: number;
  }[];
  receivablesAtRisk: number;
  lowestBalance: number;
  firstShortfallWeek: IsoDate | null;
}

const severityTone = { High: "red", Medium: "amber", Low: "gray" } as const;
const entityRoutes: Record<string, string> = {
  journals: "journals",
  documents: "bills",
  accounts: "accounts",
};

export function Intelligence() {
  const companyId = useCompanyId();
  const [asOf, setAsOf] = useState(today());
  const [range, setRange] = useState({
    from: `${today().slice(0, 4)}-01-01`,
    to: today(),
  });
  const [severity, setSeverity] = useState<Finding["severity"] | "">("");
  const kpis = useCompanyQuery<KeyIndicators>(
    "indicators",
    "/intelligence/indicators",
    { asOf },
  );
  const anomalies = useCompanyQuery<AnomalyReport>(
    "anomalies",
    "/intelligence/anomalies",
    range,
  );

  return (
    <>
      <PageHeader
        title="Insights"
        description="Key ratios, and entries worth a second look: possible duplicate bills, journals at odd hours, round sums, outliers, dormant accounts and a first-digit (Benford) test."
      />
      <div className="mb-3 flex items-end gap-4">
        <Field label="Ratios as at">
          {(id) => (
            <Input
              id={id}
              type="date"
              value={asOf}
              onChange={(e) => setAsOf(e.target.value)}
            />
          )}
        </Field>
        <Link
          className="pb-2 text-sm text-brand-700 hover:underline"
          to={`/c/${companyId}/intelligence/cash-forecast`}
        >
          13-week cash forecast
        </Link>
      </div>
      <QueryState query={kpis}>
        {(k) => (
          <div className="mb-8 grid gap-4 sm:grid-cols-4">
            <Stat label={`Cash (${k.currency})`} value={money(k.cash)} />
            <Stat
              label="Current ratio"
              value={ratio(k.currentRatio)}
              tone={
                k.currentRatio != null && k.currentRatio < 1 ? "red" : undefined
              }
            />
            <Stat label="Quick ratio" value={ratio(k.quickRatio)} />
            <Stat label="Revenue, last 12 months" value={money(k.revenue)} />
            <Stat label="Gross margin" value={percent(k.grossMarginPercent)} />
            <Stat
              label="Net margin"
              value={percent(k.netMarginPercent)}
              tone={
                k.netMarginPercent != null && k.netMarginPercent < 0
                  ? "red"
                  : undefined
              }
            />
            <Stat label="Debtor days" value={ratio(k.debtorDays, 0)} />
            <Stat label="Creditor days" value={ratio(k.creditorDays, 0)} />
            <Stat
              label="Monthly net cash burn"
              value={
                k.monthlyNetCashBurn == null
                  ? "None"
                  : money(k.monthlyNetCashBurn)
              }
            />
            <Stat
              label="Cash runway"
              value={
                k.cashRunwayMonths == null
                  ? "Not burning cash"
                  : `${k.cashRunwayMonths.toFixed(1)} months`
              }
              tone={
                k.cashRunwayMonths != null && k.cashRunwayMonths < 6
                  ? "red"
                  : undefined
              }
            />
          </div>
        )}
      </QueryState>
      <div className="mb-3 flex flex-wrap items-end gap-4">
        <h2 className="mr-auto text-sm font-semibold">Findings</h2>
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
        <Field label="Severity">
          {(id) => (
            <Select
              id={id}
              value={severity}
              onChange={(e) =>
                setSeverity(e.target.value as Finding["severity"] | "")
              }
            >
              <option value="">All</option>
              <option>High</option>
              <option>Medium</option>
              <option>Low</option>
            </Select>
          )}
        </Field>
      </div>
      <QueryState query={anomalies}>
        {(a) => (
          <>
            <Table
              dense
              rows={a.findings.filter(
                (f) => !severity || f.severity === severity,
              )}
              rowKey={(f) => `${f.kind}-${f.entityId ?? ""}-${f.title}`}
              empty="Nothing unusual in this period."
              columns={[
                {
                  header: "Severity",
                  cell: (f) => (
                    <Badge tone={severityTone[f.severity]}>{f.severity}</Badge>
                  ),
                },
                {
                  header: "Kind",
                  cell: (f) => humanize(f.kind.replace(/-/g, " ")),
                },
                {
                  header: "Finding",
                  cell: (f) => (
                    <div>
                      <p className="font-medium">
                        {f.entityType &&
                        f.entityId &&
                        entityRoutes[f.entityType] ? (
                          <Link
                            className="text-brand-700 hover:underline"
                            to={`/c/${companyId}/${entityRoutes[f.entityType]}/${f.entityId}`}
                          >
                            {f.title}
                          </Link>
                        ) : (
                          f.title
                        )}
                      </p>
                      <p className="text-xs text-slate-500">{f.detail}</p>
                    </div>
                  ),
                },
                { header: "Date", cell: (f) => (f.date ? date(f.date) : "") },
                {
                  header: "Amount",
                  align: "right",
                  cell: (f) => (f.amount == null ? "" : money(f.amount)),
                },
              ]}
            />
            <Card title="First-digit test on expenses" className="mt-6">
              <p className="mb-3 text-sm text-slate-600">
                {a.benford.count} postings. {a.benford.conformity}
                {a.benford.mad != null &&
                  ` (mean absolute deviation ${a.benford.mad.toFixed(4)}; under 0.006 is close conformity, above 0.015 nonconformity).`}
              </p>
              {a.benford.count > 0 && (
                <table className="text-sm tabular-nums">
                  <thead>
                    <tr className="text-left text-xs text-slate-500">
                      <th className="pr-6">First digit</th>
                      {a.benford.expected.map((_, i) => (
                        <th key={i} className="pr-4 text-right">
                          {i + 1}
                        </th>
                      ))}
                    </tr>
                  </thead>
                  <tbody>
                    <tr>
                      <td className="pr-6 text-slate-500">Observed</td>
                      {a.benford.observed.map((v, i) => (
                        <td
                          key={i}
                          className={`pr-4 text-right ${a.benford.mad != null && Math.abs(v - a.benford.expected[i]!) > 0.02 ? "font-semibold text-red-700" : ""}`}
                        >
                          {(v * 100).toFixed(1)}%
                        </td>
                      ))}
                    </tr>
                    <tr>
                      <td className="pr-6 text-slate-500">Expected</td>
                      {a.benford.expected.map((v, i) => (
                        <td key={i} className="pr-4 text-right">
                          {(v * 100).toFixed(1)}%
                        </td>
                      ))}
                    </tr>
                  </tbody>
                </table>
              )}
            </Card>
          </>
        )}
      </QueryState>
    </>
  );
}

export function CashForecastPage() {
  const [asOf, setAsOf] = useState(today());
  const [weeks, setWeeks] = useState("13");
  const forecast = useCompanyQuery<CashForecast>(
    "cash-forecast",
    "/intelligence/cash-forecast",
    { asOf, weeks: Number(weeks) || 13 },
  );

  return (
    <>
      <PageHeader
        title="Cash forecast"
        description="Week by week from what is already known: open invoices and bills by due date, approved expense claims not yet paid, and invoices recurring templates will raise. Overdue items fall in the first week; invoices more than 90 days overdue are shown as at risk and not counted."
        actions={
          <>
            <Field label="From">
              {(id) => (
                <Input
                  id={id}
                  type="date"
                  value={asOf}
                  onChange={(e) => setAsOf(e.target.value)}
                />
              )}
            </Field>
            <Field label="Weeks">
              {(id) => (
                <Input
                  id={id}
                  type="number"
                  min={1}
                  max={52}
                  className="w-20"
                  value={weeks}
                  onChange={(e) => setWeeks(e.target.value)}
                />
              )}
            </Field>
          </>
        }
      />
      <QueryState query={forecast}>
        {(f) => (
          <>
            <div className="mb-4 grid gap-4 sm:grid-cols-4">
              <Stat
                label={`Cash now (${f.currency})`}
                value={money(f.openingCash)}
              />
              <Stat
                label="Lowest balance"
                value={money(f.lowestBalance)}
                tone={f.lowestBalance < 0 ? "red" : undefined}
              />
              <Stat
                label="First shortfall"
                value={
                  f.firstShortfallWeek
                    ? `Week of ${date(f.firstShortfallWeek)}`
                    : "None"
                }
                tone={f.firstShortfallWeek ? "red" : "green"}
              />
              <Stat
                label="Receivables at risk"
                value={money(f.receivablesAtRisk)}
              />
            </div>
            <Table
              dense
              rows={f.weeks}
              rowKey={(w) => String(w.week)}
              columns={[
                { header: "Week", cell: (w) => w.week },
                { header: "From", cell: (w) => date(w.start) },
                { header: "To", cell: (w) => date(w.end) },
                {
                  header: "Opening",
                  align: "right",
                  cell: (w) => money(w.opening),
                },
                {
                  header: "Receipts",
                  align: "right",
                  cell: (w) => money(w.receipts),
                  footer: money(sum(f.weeks.map((w) => w.receipts))),
                },
                {
                  header: "Payments",
                  align: "right",
                  cell: (w) => money(w.payments),
                  footer: money(sum(f.weeks.map((w) => w.payments))),
                },
                {
                  header: "Closing",
                  align: "right",
                  cell: (w) => (
                    <span
                      className={
                        w.closing < 0 ? "font-semibold text-red-700" : ""
                      }
                    >
                      {money(w.closing)}
                    </span>
                  ),
                },
              ]}
            />
          </>
        )}
      </QueryState>
    </>
  );
}

type CommitmentKind = "SalesOrder" | "PurchaseOrder";

interface CommitmentRow {
  id: string;
  kind: CommitmentKind;
  source: string;
  number: string;
  partyCode: string;
  partyName: string;
  date: IsoDate;
  currency: string;
  status: "Open" | "Closed" | "Cancelled";
  statusReason: string | null;
  revision: number;
  description: string | null;
  total: number;
  used: number;
  open: number;
  openBase: number;
}

interface CommitmentSummary {
  currency: string;
  commitments: CommitmentRow[];
  openSalesOrders: number;
  openPurchaseOrders: number;
}

/** Accepted quotations from CRM and approved purchase orders from Procurement: the order book and committed cost. */
export function Commitments() {
  const [kind, setKind] = useState<CommitmentKind | "">("");
  const [asOf, setAsOf] = useState(today());
  const [openOnly, setOpenOnly] = useState(true);
  const report = useCompanyQuery<CommitmentSummary>(
    "commitments",
    "/commitments",
    { kind: kind || undefined, asOf, openOnly: openOnly ? "true" : undefined },
  );
  return (
    <>
      <PageHeader
        title="Orders and purchase orders"
        description="Quotations customers accepted in CRM and purchase orders approved in Procurement. They post nothing: invoices, bills and goods received notes that name them use them up, and project profitability shows what is left as backlog and committed cost."
        actions={
          <>
            <Field label="Kind">
              {(id) => (
                <Select
                  id={id}
                  value={kind}
                  onChange={(e) =>
                    setKind(e.target.value as CommitmentKind | "")
                  }
                >
                  <option value="">All</option>
                  <option value="SalesOrder">Accepted quotations</option>
                  <option value="PurchaseOrder">Purchase orders</option>
                </Select>
              )}
            </Field>
            <Field label="As at">
              {(id) => (
                <Input
                  id={id}
                  type="date"
                  value={asOf}
                  onChange={(e) => setAsOf(e.target.value)}
                />
              )}
            </Field>
            <Field label="Show">
              {(id) => (
                <Select
                  id={id}
                  value={openOnly ? "open" : "all"}
                  onChange={(e) => setOpenOnly(e.target.value === "open")}
                >
                  <option value="open">With an open amount</option>
                  <option value="all">All</option>
                </Select>
              )}
            </Field>
          </>
        }
      />
      <QueryState query={report}>
        {(r) => (
          <>
            <div className="mb-4 grid gap-4 sm:grid-cols-2">
              <Card>
                <div className="text-sm text-gray-500">
                  Order book ({r.currency})
                </div>
                <div className="text-xl font-semibold">
                  {money(r.openSalesOrders)}
                </div>
              </Card>
              <Card>
                <div className="text-sm text-gray-500">
                  Committed on purchase orders ({r.currency})
                </div>
                <div className="text-xl font-semibold">
                  {money(r.openPurchaseOrders)}
                </div>
              </Card>
            </div>
            <Table
              dense
              rows={r.commitments}
              rowKey={(c) => c.id}
              empty="None. They arrive from CRM and Procurement through the integration inbox."
              columns={[
                {
                  header: "Number",
                  cell: (c) => (
                    <>
                      {c.number}
                      {c.revision > 1 && (
                        <span className="text-gray-500"> rev {c.revision}</span>
                      )}
                    </>
                  ),
                },
                {
                  header: "Kind",
                  cell: (c) =>
                    c.kind === "SalesOrder" ? "Quotation" : "Purchase order",
                },
                { header: "Date", cell: (c) => date(c.date) },
                {
                  header: "Customer or supplier",
                  cell: (c) => `${c.partyCode} ${c.partyName}`,
                },
                {
                  header: "Status",
                  cell: (c) => (
                    <span title={c.statusReason ?? undefined}>
                      <Badge
                        tone={
                          c.status === "Open"
                            ? "green"
                            : c.status === "Cancelled"
                              ? "red"
                              : "gray"
                        }
                      >
                        {c.status}
                      </Badge>
                    </span>
                  ),
                },
                { header: "Currency", cell: (c) => c.currency },
                {
                  header: "Total",
                  align: "right",
                  cell: (c) => money(c.total),
                },
                {
                  header: "Used",
                  align: "right",
                  cell: (c) => (
                    <span className={c.used > c.total ? "text-red-700" : ""}>
                      {money(c.used)}
                    </span>
                  ),
                },
                {
                  header: "Open",
                  align: "right",
                  cell: (c) => money(c.open),
                },
                {
                  header: `Open (${r.currency})`,
                  align: "right",
                  cell: (c) => money(c.openBase),
                  footer: money(sum(r.commitments.map((c) => c.openBase))),
                },
              ]}
            />
          </>
        )}
      </QueryState>
    </>
  );
}
