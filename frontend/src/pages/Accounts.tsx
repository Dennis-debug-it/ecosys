import { useInfiniteQuery, useMutation, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { Link, useParams } from "react-router";
import { api } from "../api/client";
import { accountLabel, byId, useAccounts, useCompanyId, useCompanyPath } from "../api/hooks";
import type { Account, AccountLedger, AccountType, CostType } from "../api/types";
import { Permission, useSession } from "../auth/session";
import { ExportButtons } from "../components/Exports";
import { Table } from "../components/Table";
import { Badge, Button, Card, ErrorMessage, Field, Input, PageHeader, QueryState, Select } from "../components/ui";
import { date, humanize, money, moneyOrBlank, startOfYear, today } from "../lib/format";

/** Orders accounts as a tree: each parent followed by its children, with their depth. */
function tree(accounts: Account[]): { account: Account; depth: number }[] {
  const children = new Map<string | null, Account[]>();
  for (const a of accounts) {
    const key = a.parentId && accounts.some((p) => p.id === a.parentId) ? a.parentId : null;
    children.set(key, [...(children.get(key) ?? []), a]);
  }
  const out: { account: Account; depth: number }[] = [];
  const walk = (parent: string | null, depth: number) => {
    for (const a of (children.get(parent) ?? []).sort((x, y) => x.code.localeCompare(y.code))) {
      out.push({ account: a, depth });
      walk(a.id, depth + 1);
    }
  };
  walk(null, 0);
  return out;
}

export function Accounts() {
  const companyId = useCompanyId();
  const accounts = useAccounts();
  const { can } = useSession();
  const [adding, setAdding] = useState(false);

  return (
    <>
      <PageHeader
        title="Chart of accounts"
        description="Control accounts are kept by their sub-ledgers and refuse manual journals."
        actions={can(Permission.AccountsManage) && <Button onClick={() => setAdding(!adding)}>New account</Button>}
      />
      {adding && <NewAccount onDone={() => setAdding(false)} />}
      <QueryState query={accounts}>
        {(rows) => (
          <Table
            dense
            rows={tree(rows)}
            rowKey={(r) => r.account.id}
            columns={[
              {
                header: "Account",
                cell: ({ account, depth }) => (
                  <span style={{ paddingLeft: depth * 16 }} className={account.isPostable ? "" : "font-semibold"}>
                    {account.isPostable ? (
                      <Link className="text-brand-700 hover:underline" to={`/c/${companyId}/accounts/${account.id}`}>
                        {account.code} {account.name}
                      </Link>
                    ) : (
                      `${account.code} ${account.name}`
                    )}
                  </span>
                ),
              },
              { header: "Type", cell: ({ account }) => account.type },
              { header: "Category", cell: ({ account }) => humanize(account.category) },
              { header: "Currency", cell: ({ account }) => account.currencyCode ?? "Any" },
              {
                header: "Cost type",
                cell: ({ account }) => (account.type === "Expense" && account.isPostable ? <CostTypeSelect account={account} editable={can(Permission.AccountsManage)} /> : null),
              },
              {
                header: "",
                cell: ({ account }) => (
                  <span className="flex gap-1">
                    {account.isControlAccount && <Badge tone="blue">Control</Badge>}
                    {!account.isActive && <Badge>Inactive</Badge>}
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

const costTypes: CostType[] = ["Labour", "Materials", "Transport", "Subcontract", "Equipment", "Overhead", "Other"];

/** What an expense account's cost is made of, for job and project costing. Saved as soon as it changes. */
function CostTypeSelect({ account, editable }: { account: Account; editable: boolean }) {
  const path = useCompanyPath();
  const companyId = useCompanyId();
  const queryClient = useQueryClient();
  const save = useMutation({
    mutationFn: (costType: string) =>
      api.put<Account>(path(`/accounts/${account.id}`), {
        name: account.name,
        parentId: account.parentId,
        isActive: account.isActive,
        costType: costType || null,
      }),
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: ["accounts", companyId] }),
  });
  if (!editable) return <>{account.costType ?? ""}</>;
  return (
    <Select
      aria-label={`Cost type of ${account.code}`}
      className="w-36 py-0.5 text-xs"
      value={account.costType ?? ""}
      disabled={save.isPending}
      onChange={(e) => save.mutate(e.target.value)}
    >
      <option value="">Not set</option>
      {costTypes.map((t) => (
        <option key={t}>{t}</option>
      ))}
    </Select>
  );
}

const types: AccountType[] = ["Asset", "Liability", "Equity", "Revenue", "Expense"];

function NewAccount({ onDone }: { onDone: () => void }) {
  const path = useCompanyPath();
  const companyId = useCompanyId();
  const accounts = useAccounts();
  const queryClient = useQueryClient();
  const [form, setForm] = useState({ code: "", name: "", type: "Expense" as AccountType, parentId: "", isPostable: true, currencyCode: "" });
  const save = useMutation({
    mutationFn: () =>
      api.post<Account>(path("/accounts"), {
        ...form,
        parentId: form.parentId || null,
        currencyCode: form.currencyCode || null,
      }),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ["accounts", companyId] });
      onDone();
    },
  });
  const headings = (accounts.data ?? []).filter((a) => !a.isPostable && a.type === form.type);

  return (
    <Card title="New account" className="mb-6">
      <form
        className="grid grid-cols-1 gap-4 sm:grid-cols-6"
        onSubmit={(e) => {
          e.preventDefault();
          save.mutate();
        }}
      >
        <Field label="Code">{(id) => <Input id={id} value={form.code} onChange={(e) => setForm({ ...form, code: e.target.value })} required />}</Field>
        <Field label="Name" className="sm:col-span-2">
          {(id) => <Input id={id} value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} required />}
        </Field>
        <Field label="Type">
          {(id) => (
            <Select id={id} value={form.type} onChange={(e) => setForm({ ...form, type: e.target.value as AccountType, parentId: "" })}>
              {types.map((t) => (
                <option key={t}>{t}</option>
              ))}
            </Select>
          )}
        </Field>
        <Field label="Under heading">
          {(id) => (
            <Select id={id} value={form.parentId} onChange={(e) => setForm({ ...form, parentId: e.target.value })}>
              <option value="">None</option>
              {headings.map((a) => (
                <option key={a.id} value={a.id}>
                  {accountLabel(a)}
                </option>
              ))}
            </Select>
          )}
        </Field>
        <Field label="Currency" hint="Blank for any">
          {(id) => <Input id={id} value={form.currencyCode} maxLength={3} onChange={(e) => setForm({ ...form, currencyCode: e.target.value.toUpperCase() })} />}
        </Field>
        <label className="flex items-center gap-2 text-sm sm:col-span-2">
          <input type="checkbox" checked={!form.isPostable} onChange={(e) => setForm({ ...form, isPostable: !e.target.checked })} />
          Heading (groups accounts; takes no postings)
        </label>
        <div className="flex gap-2 sm:col-span-4 sm:justify-end">
          <Button variant="secondary" onClick={onDone}>
            Cancel
          </Button>
          <Button type="submit" busy={save.isPending}>
            Save account
          </Button>
        </div>
        <div className="sm:col-span-6">
          <ErrorMessage error={save.error} />
        </div>
      </form>
    </Card>
  );
}

export function AccountLedgerPage() {
  const { accountId } = useParams();
  const path = useCompanyPath();
  const companyId = useCompanyId();
  const accounts = useAccounts();
  const [range, setRange] = useState({ from: startOfYear(today()), to: today() });
  // A busy account can have tens of thousands of lines in a period, so the ledger loads a page at a time.
  const pages = useInfiniteQuery({
    queryKey: ["ledger", companyId, accountId, range],
    queryFn: ({ pageParam }) =>
      api.get<AccountLedger>(path(`/accounts/${accountId}/ledger`), pageParam ? { ...range, after: pageParam } : range),
    initialPageParam: "",
    getNextPageParam: (last) => last.nextCursor ?? undefined,
  });
  const ledger = {
    ...pages,
    data: pages.data && { ...pages.data.pages[0], lines: pages.data.pages.flatMap((p) => p.lines) },
  };
  const account = byId(accounts.data).get(accountId ?? "");

  return (
    <>
      <PageHeader
        title={account ? accountLabel(account) : "Account ledger"}
        description="Every posting to this account, with its running balance in base currency."
        actions={
          <div className="flex items-end gap-2">
            <Field label="From">{(id) => <Input id={id} type="date" value={range.from} onChange={(e) => setRange({ ...range, from: e.target.value })} />}</Field>
            <Field label="To">{(id) => <Input id={id} type="date" value={range.to} onChange={(e) => setRange({ ...range, to: e.target.value })} />}</Field>
            <ExportButtons report="account-ledger" query={{ ...range, accountId }} />
          </div>
        }
      />
      <QueryState query={ledger}>
        {(data) => (
          <Table
            dense
            rows={[{ opening: true } as const, ...data.lines.map((l) => ({ opening: false as const, line: l }))]}
            rowKey={(r) => (r.opening ? "opening" : `${r.line.journalId}-${r.line.runningBalance}-${r.line.entryDate}`)}
            columns={[
              { header: "Date", cell: (r) => (r.opening ? date(data.from) : date(r.line.entryDate)) },
              {
                header: "Journal",
                cell: (r) =>
                  r.opening ? "" : (
                    <Link className="text-brand-700 hover:underline" to={`/c/${companyId}/journals/${r.line.journalId}`}>
                      {r.line.journalNumber}
                    </Link>
                  ),
              },
              { header: "Description", cell: (r) => (r.opening ? <em>Opening balance</em> : r.line.description) },
              { header: "Source", cell: (r) => (r.opening ? "" : r.line.sourceSystem ?? "Manual") },
              { header: "Debit", align: "right", cell: (r) => (r.opening ? "" : moneyOrBlank(r.line.baseDebit)) },
              { header: "Credit", align: "right", cell: (r) => (r.opening ? "" : moneyOrBlank(r.line.baseCredit)) },
              {
                header: "Balance",
                align: "right",
                cell: (r) => money(r.opening ? data.openingBalance : r.line.runningBalance),
                footer: money(data.closingBalance),
              },
            ]}
          />
        )}
      </QueryState>
      {pages.hasNextPage && (
        <div className="mt-3 flex items-center gap-3 text-sm text-slate-600">
          <Button variant="secondary" disabled={pages.isFetchingNextPage} onClick={() => pages.fetchNextPage()}>
            {pages.isFetchingNextPage ? "Loading…" : "Load more"}
          </Button>
          Showing {ledger.data?.lines.length.toLocaleString()} lines. The closing balance is for the whole period.
        </div>
      )}
      {pages.isFetchNextPageError && <ErrorMessage error={pages.error} />}
    </>
  );
}
