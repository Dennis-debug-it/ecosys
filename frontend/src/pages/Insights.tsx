import { useState } from "react";
import { Link, useSearchParams } from "react-router";
import { api } from "../api/client";
import {
  useAction,
  useCompanyId,
  useCompanyPath,
  useCompanyQuery,
} from "../api/hooks";
import type { Guid, IsoDate } from "../api/types";
import { useSession } from "../auth/session";
import { AccountSelect } from "../components/pickers";
import { Table } from "../components/Table";
import {
  Badge,
  Button,
  Card,
  ErrorMessage,
  Field,
  Input,
  PageHeader,
  QueryState,
} from "../components/ui";
import { date, dateTime, money, today } from "../lib/format";

// ---------------------------------------------------------------- Variance explanation

type DriverKind = "New" | "Increased" | "Decreased" | "Stopped" | "Unchanged";

interface VarianceDriver {
  label: string;
  actual: number;
  priorYear: number;
  change: number;
  kind: DriverKind;
}

interface VarianceExplanation {
  accountId: Guid;
  code: string;
  name: string;
  type: "Revenue" | "Expense";
  from: IsoDate;
  to: IsoDate;
  currency: string;
  actual: number;
  budget: number | null;
  priorYear: number;
  vsBudget: number | null;
  vsBudgetPercent: number | null;
  favourable: boolean | null;
  vsPriorYear: number;
  vsPriorYearPercent: number | null;
  drivers: VarianceDriver[];
  largestItems: {
    journalId: Guid;
    date: IsoDate;
    description: string;
    amount: number;
  }[];
  narrative: string[];
}

export interface VarianceComment {
  id: Guid;
  accountId: Guid;
  from: IsoDate;
  to: IsoDate;
  dimensionId: Guid | null;
  text: string;
  followUpBy: IsoDate | null;
  author: string;
  createdAt: string;
  updatedAt: string;
}

const driverTones: Record<
  DriverKind,
  "gray" | "green" | "red" | "blue" | "amber"
> = {
  New: "blue",
  Increased: "amber",
  Decreased: "green",
  Stopped: "gray",
  Unchanged: "gray",
};

const signed = (v: number) =>
  `${v > 0 ? "+" : v < 0 ? "−" : ""}${money(Math.abs(v))}`;

/** Why an income or expense account moved: against budget, against last year, and by customer, supplier or item. */
export function VarianceExplanationPage() {
  const companyId = useCompanyId();
  const [params, setParams] = useSearchParams();
  const t = today();
  const accountId = params.get("accountId") ?? "";
  const from = params.get("from") ?? `${t.slice(0, 8)}01`;
  const to = params.get("to") ?? t;
  const filter = {
    costCentreId: params.get("costCentreId") ?? undefined,
    departmentId: params.get("departmentId") ?? undefined,
    projectId: params.get("projectId") ?? undefined,
  };
  const set = (patch: Record<string, string>) =>
    setParams({ ...Object.fromEntries(params), ...patch });
  const report = useCompanyQuery<VarianceExplanation>(
    "variance-explanation",
    "/reports/variance-explanation",
    { accountId, from, to, ...filter },
    !!accountId,
  );

  return (
    <>
      <PageHeader
        title="Variance explanation"
        description="An income or expense account against its approved budget and the same period last year, with the customers, suppliers and items behind the change. The summary is worked out from the figures."
        actions={
          <>
            <Field label="Account" className="w-72">
              {(id) => (
                <AccountSelect
                  id={id}
                  value={accountId}
                  onChange={(v) => set({ accountId: v })}
                  filter={(a) => a.type === "Revenue" || a.type === "Expense"}
                />
              )}
            </Field>
            <Field label="From">
              {(id) => (
                <Input
                  id={id}
                  type="date"
                  value={from}
                  onChange={(e) => set({ from: e.target.value })}
                />
              )}
            </Field>
            <Field label="To">
              {(id) => (
                <Input
                  id={id}
                  type="date"
                  value={to}
                  onChange={(e) => set({ to: e.target.value })}
                />
              )}
            </Field>
          </>
        }
      />
      {!accountId ? (
        <p className="text-sm text-slate-500">
          Choose an account, or open one from Budget vs actual.
        </p>
      ) : (
        <QueryState query={report}>
          {(x) => (
            <div className="grid gap-4 lg:grid-cols-3">
              <div className="space-y-4 lg:col-span-2">
                <Card
                  title={`${x.code} ${x.name}, ${date(x.from)} to ${date(x.to)} (${x.currency})`}
                >
                  <dl className="mb-4 grid grid-cols-2 gap-4 text-sm sm:grid-cols-4">
                    <Figure label="Actual" value={money(x.actual)} />
                    <Figure
                      label="Budget"
                      value={x.budget == null ? "No budget" : money(x.budget)}
                    />
                    <Figure
                      label="Against budget"
                      value={
                        x.vsBudget == null
                          ? ""
                          : `${signed(x.vsBudget)}${x.vsBudgetPercent == null ? "" : ` (${x.vsBudgetPercent}%)`}`
                      }
                      tone={
                        x.favourable == null
                          ? undefined
                          : x.favourable
                            ? "text-emerald-700"
                            : "text-red-700"
                      }
                    />
                    <Figure
                      label="Against last year"
                      value={`${signed(x.vsPriorYear)}${x.vsPriorYearPercent == null ? "" : ` (${x.vsPriorYearPercent}%)`}`}
                    />
                  </dl>
                  <ul className="list-disc space-y-1 pl-5 text-sm text-slate-800">
                    {x.narrative.map((n) => (
                      <li key={n}>{n}</li>
                    ))}
                  </ul>
                </Card>
                <Card title="What changed against last year">
                  <Table
                    dense
                    rows={x.drivers}
                    rowKey={(d) => d.label}
                    empty="No change against the same period last year."
                    columns={[
                      {
                        header: "Customer, supplier or item",
                        cell: (d) => d.label,
                      },
                      {
                        header: "",
                        cell: (d) => (
                          <Badge tone={driverTones[d.kind]}>{d.kind}</Badge>
                        ),
                      },
                      {
                        header: "This period",
                        align: "right",
                        cell: (d) => money(d.actual),
                      },
                      {
                        header: "Last year",
                        align: "right",
                        cell: (d) => money(d.priorYear),
                      },
                      {
                        header: "Change",
                        align: "right",
                        cell: (d) => signed(d.change),
                      },
                    ]}
                  />
                </Card>
                <Card title="Largest postings">
                  <Table
                    dense
                    rows={x.largestItems}
                    rowKey={(i) => i.journalId}
                    columns={[
                      { header: "Date", cell: (i) => date(i.date) },
                      {
                        header: "Description",
                        cell: (i) => (
                          <Link
                            className="text-brand-700 hover:underline"
                            to={`/c/${companyId}/journals/${i.journalId}`}
                          >
                            {i.description}
                          </Link>
                        ),
                      },
                      {
                        header: "Amount",
                        align: "right",
                        cell: (i) => money(i.amount),
                      },
                    ]}
                  />
                </Card>
              </div>
              <VarianceComments
                accountId={x.accountId}
                from={x.from}
                to={x.to}
                dimensionId={
                  filter.costCentreId ??
                  filter.departmentId ??
                  filter.projectId ??
                  null
                }
              />
            </div>
          )}
        </QueryState>
      )}
    </>
  );
}

function Figure({
  label,
  value,
  tone,
}: {
  label: string;
  value: string;
  tone?: string;
}) {
  return (
    <div>
      <dt className="text-xs text-slate-500">{label}</dt>
      <dd className={`text-base font-semibold tabular-nums ${tone ?? ""}`}>
        {value}
      </dd>
    </div>
  );
}

/** Management's explanations for the account and period. Only the author can change or remove a comment. */
function VarianceComments({
  accountId,
  from,
  to,
  dimensionId,
}: {
  accountId: Guid;
  from: IsoDate;
  to: IsoDate;
  dimensionId: Guid | null;
}) {
  const path = useCompanyPath();
  const { session } = useSession();
  const comments = useCompanyQuery<VarianceComment[]>(
    "variance-comments",
    "/variance-comments",
    { from, to, accountId },
  );
  const [text, setText] = useState("");
  const [followUpBy, setFollowUpBy] = useState("");
  const add = useAction(
    () =>
      api.post(path("/variance-comments"), {
        accountId,
        from,
        to,
        dimensionId,
        text,
        followUpBy: followUpBy || null,
      }),
    () => {
      setText("");
      setFollowUpBy("");
    },
  );
  const remove = useAction((id: Guid) =>
    api.delete(path(`/variance-comments/${id}`)),
  );

  return (
    <Card title="Explanations">
      <QueryState query={comments}>
        {(items) => (
          <ul className="mb-4 space-y-3 text-sm">
            {items.length === 0 && (
              <li className="text-slate-500">No explanation yet.</li>
            )}
            {items.map((c) => (
              <li key={c.id} className="rounded-md bg-slate-50 p-3">
                <p className="whitespace-pre-wrap">{c.text}</p>
                <p className="mt-1 text-xs text-slate-500">
                  {c.author}, {dateTime(c.updatedAt)}
                  {c.from !== from || c.to !== to
                    ? ` · for ${date(c.from)} to ${date(c.to)}`
                    : ""}
                  {c.followUpBy && ` · follow up by ${date(c.followUpBy)}`}
                </p>
                {c.author.toLowerCase() === session?.userId.toLowerCase() && (
                  <Button
                    variant="ghost"
                    className="mt-1 text-xs"
                    onClick={() => remove.mutate(c.id)}
                  >
                    Remove
                  </Button>
                )}
              </li>
            ))}
          </ul>
        )}
      </QueryState>
      <form
        className="space-y-2"
        onSubmit={(e) => {
          e.preventDefault();
          add.mutate();
        }}
      >
        <Field label="Add an explanation">
          {(id) => (
            <textarea
              id={id}
              className="block w-full rounded-md border border-slate-300 px-3 py-2 text-sm shadow-sm focus:border-brand-600 focus:ring-brand-600"
              rows={3}
              maxLength={2000}
              value={text}
              onChange={(e) => setText(e.target.value)}
              required
            />
          )}
        </Field>
        <Field label="Follow up by" hint="Optional">
          {(id) => (
            <Input
              id={id}
              type="date"
              value={followUpBy}
              onChange={(e) => setFollowUpBy(e.target.value)}
            />
          )}
        </Field>
        <Button type="submit" busy={add.isPending}>
          Save explanation
        </Button>
        <ErrorMessage error={add.error ?? remove.error} />
      </form>
    </Card>
  );
}

// ---------------------------------------------------------------- Assistant

interface AssistantStatus {
  enabled: boolean;
  model: string | null;
}

interface AssistantAnswer {
  answer: string;
  toolsUsed: { tool: string; input: string }[];
  declined: boolean;
  model: string;
}

interface Turn {
  role: "user" | "assistant";
  text: string;
  tools?: string[];
}

const examples = [
  "What was our revenue last month compared with the month before?",
  "Which customers owe us the most, and how overdue are they?",
  "Why are utilities above budget this quarter?",
  "What is our cash position likely to be over the next eight weeks?",
];

const toolNames: Record<string, string> = {
  list_accounts: "Chart of accounts",
  trial_balance: "Trial balance",
  profit_and_loss: "Profit and loss",
  balance_sheet: "Balance sheet",
  ageing: "Ageing",
  account_ledger: "Account ledger",
  explain_variance: "Variance explanation",
  cash_forecast: "Cash forecast",
  key_indicators: "Key indicators",
};

/** Questions about the books, answered from the company's own reports. The assistant reads; it never posts or changes anything. */
export function AssistantPage() {
  const path = useCompanyPath();
  const status = useCompanyQuery<AssistantStatus>(
    "assistant-status",
    "/assistant/status",
  );
  const [turns, setTurns] = useState<Turn[]>([]);
  const [question, setQuestion] = useState("");
  const ask = useAction(
    (q: string) =>
      api.post<AssistantAnswer>(path("/assistant/ask"), {
        question: q,
        history: turns.slice(-20).map(({ role, text }) => ({ role, text })),
      }),
    (a) =>
      setTurns((t) => [
        ...t,
        {
          role: "assistant",
          text: a.answer,
          tools: [
            ...new Set(a.toolsUsed.map((u) => toolNames[u.tool] ?? u.tool)),
          ],
        },
      ]),
  );
  const send = (q: string) => {
    if (!q.trim() || ask.isPending) return;
    setTurns((t) => [...t, { role: "user", text: q.trim() }]);
    setQuestion("");
    ask.mutate(q.trim());
  };

  return (
    <>
      <PageHeader
        title="Ask about your books"
        description="Answers come from this company's reports, looked up when you ask. The assistant can only read: it cannot post, approve or change anything. Check important figures in the report it names."
      />
      <QueryState query={status}>
        {(s) =>
          !s.enabled ? (
            <Card>
              <p className="text-sm text-slate-700">
                The assistant is not switched on for this installation. Your
                administrator can enable it by configuring an Anthropic API key
                (setting <code>Assistant:ApiKey</code>). When it is on, report
                figures for the questions asked are sent to Anthropic to produce
                answers.
              </p>
            </Card>
          ) : (
            <div className="max-w-3xl">
              <div className="mb-4 space-y-3" aria-live="polite">
                {turns.length === 0 && (
                  <div className="flex flex-wrap gap-2">
                    {examples.map((e) => (
                      <button
                        key={e}
                        type="button"
                        className="rounded-full bg-white px-3 py-1 text-sm text-slate-700 ring-1 ring-slate-200 hover:bg-slate-50"
                        onClick={() => send(e)}
                      >
                        {e}
                      </button>
                    ))}
                  </div>
                )}
                {turns.map((t, i) => (
                  <div
                    key={i}
                    className={
                      t.role === "user"
                        ? "ml-12 rounded-lg bg-brand-50 p-3 text-sm"
                        : "mr-12 rounded-lg bg-white p-3 text-sm shadow-sm ring-1 ring-slate-200"
                    }
                  >
                    <p className="whitespace-pre-wrap">{t.text}</p>
                    {t.tools && t.tools.length > 0 && (
                      <p className="mt-2 text-xs text-slate-500">
                        Looked up: {t.tools.join(", ")}
                      </p>
                    )}
                  </div>
                ))}
                {ask.isPending && (
                  <p className="text-sm text-slate-500">Looking that up…</p>
                )}
                <ErrorMessage error={ask.error} />
              </div>
              <form
                className="flex gap-2"
                onSubmit={(e) => {
                  e.preventDefault();
                  send(question);
                }}
              >
                <Input
                  aria-label="Your question"
                  className="flex-1"
                  maxLength={2000}
                  value={question}
                  onChange={(e) => setQuestion(e.target.value)}
                  placeholder="Ask about revenue, costs, debtors, cash…"
                />
                <Button type="submit" busy={ask.isPending}>
                  Ask
                </Button>
                {turns.length > 0 && (
                  <Button variant="secondary" onClick={() => setTurns([])}>
                    New conversation
                  </Button>
                )}
              </form>
              <p className="mt-2 text-xs text-slate-500">
                Answered by {s.model}. Conversations are not stored.
              </p>
            </div>
          )
        }
      </QueryState>
    </>
  );
}
