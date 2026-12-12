import { useRef, useState } from "react";
import { Link, useNavigate, useParams } from "react-router";
import { api, download } from "../api/client";
import { accountLabel, byId, useAccounts, useAction, useCompanyId, useCompanyPath, useCompanyQuery, useTaxCodes } from "../api/hooks";
import type { IsoDate } from "../api/types";
import { Permission, useSession } from "../auth/session";
import type { Attachment } from "../components/Attachments";
import { dimensionLabel, dimensionTypes, LineDimensionPickers, useDimensions, useDimensionsEnabled } from "../components/Dimensions";
import { AccountSelect, BankAccountSelect, TaxSelect } from "../components/pickers";
import { Table } from "../components/Table";
import { AmountInput, Badge, Button, Card, ErrorMessage, Field, Input, PageHeader, QueryState, Select } from "../components/ui";
import { date, dateTime, money, parseAmount, sum, today } from "../lib/format";
import { Info } from "./Journals";

type ClaimStatus = "Draft" | "Submitted" | "ManagerApproved" | "Posted" | "Paid" | "Rejected";

interface ClaimLine {
  date: IsoDate;
  accountId: string;
  description: string;
  amount: number;
  taxCodeId: string | null;
  taxAmount: number;
  merchant: string | null;
  supplierPin: string | null;
  etimsInvoiceNumber: string | null;
  branchId: string | null;
  costCentreId: string | null;
  departmentId: string | null;
  projectId: string | null;
}

interface ExpenseClaim {
  id: string;
  number: string | null;
  claimantId: string;
  claimantName: string;
  purpose: string;
  status: ClaimStatus;
  lines: ClaimLine[];
  total: number;
  taxTotal: number;
  createdAt: string;
  submittedAt: string | null;
  managerApprovedBy: string | null;
  managerApprovedAt: string | null;
  financeApprovedBy: string | null;
  financeApprovedAt: string | null;
  postingDate: IsoDate | null;
  journalEntryId: string | null;
  returnReason: string | null;
  rejectionReason: string | null;
  paidOn: IsoDate | null;
  paymentJournalId: string | null;
  paymentReference: string | null;
}

interface ClaimSettings {
  payableAccountId: string | null;
  receiptRequiredAbove: number | null;
}

const tones: Record<ClaimStatus, "gray" | "amber" | "blue" | "green" | "red"> = {
  Draft: "gray",
  Submitted: "amber",
  ManagerApproved: "amber",
  Posted: "blue",
  Paid: "green",
  Rejected: "red",
};
const statusLabel: Record<ClaimStatus, string> = {
  Draft: "Draft",
  Submitted: "Awaiting manager",
  ManagerApproved: "Awaiting finance",
  Posted: "Posted, to pay",
  Paid: "Paid",
  Rejected: "Rejected",
};

function ClaimBadge({ status }: { status: ClaimStatus }) {
  return <Badge tone={tones[status]}>{statusLabel[status]}</Badge>;
}

// ---------------------------------------------------------------- List

export function ExpenseClaims() {
  const companyId = useCompanyId();
  const navigate = useNavigate();
  const { can } = useSession();
  const seesAll = can(Permission.ClaimsApprove) || can(Permission.ClaimsFinance) || can(Permission.LedgerView);
  const [mine, setMine] = useState(!seesAll);
  const [status, setStatus] = useState<ClaimStatus | "">("");
  const list = useCompanyQuery<ExpenseClaim[]>("expense-claims", "/expense-claims", { status: status || undefined, mine });
  const [showSettings, setShowSettings] = useState(false);

  return (
    <>
      <PageHeader
        title="Expense claims"
        description="Staff record receipts and submit; a manager approves; finance posts the claim and reimburses it."
        actions={
          <>
            {seesAll && (
              <Select aria-label="Whose claims" className="w-36" value={mine ? "mine" : "all"} onChange={(e) => setMine(e.target.value === "mine")}>
                <option value="all">All claims</option>
                <option value="mine">My claims</option>
              </Select>
            )}
            <Select aria-label="Status" className="w-44" value={status} onChange={(e) => setStatus(e.target.value as ClaimStatus | "")}>
              <option value="">All statuses</option>
              {(Object.keys(statusLabel) as ClaimStatus[]).map((s) => (
                <option key={s} value={s}>
                  {statusLabel[s]}
                </option>
              ))}
            </Select>
            {can(Permission.ClaimsFinance) && (
              <Button variant="secondary" onClick={() => setShowSettings(!showSettings)}>
                Settings
              </Button>
            )}
            {can(Permission.ClaimsSubmit) && <Button onClick={() => navigate(`/c/${companyId}/expense-claims/new`)}>New claim</Button>}
          </>
        }
      />
      {showSettings && <ClaimSettingsCard onDone={() => setShowSettings(false)} />}
      <QueryState query={list}>
        {(items) => (
          <Table
            rows={items}
            rowKey={(c) => c.id}
            onRowClick={(c) => navigate(`/c/${companyId}/expense-claims/${c.id}`)}
            empty="No claims."
            columns={[
              { header: "Number", cell: (c) => c.number ?? <span className="text-slate-400">Draft</span> },
              { header: "Claimant", cell: (c) => c.claimantName },
              { header: "Purpose", cell: (c) => c.purpose },
              { header: "Created", cell: (c) => dateTime(c.createdAt) },
              { header: "Total", align: "right", cell: (c) => money(c.total) },
              { header: "Status", cell: (c) => <ClaimBadge status={c.status} /> },
            ]}
          />
        )}
      </QueryState>
    </>
  );
}

function ClaimSettingsCard({ onDone }: { onDone: () => void }) {
  const settings = useCompanyQuery<ClaimSettings>("expense-claim-settings", "/expense-claims/settings");
  return <QueryState query={settings}>{(s) => <SettingsForm settings={s} onDone={onDone} />}</QueryState>;
}

function SettingsForm({ settings, onDone }: { settings: ClaimSettings; onDone: () => void }) {
  const path = useCompanyPath();
  const [payable, setPayable] = useState(settings.payableAccountId ?? "");
  const [threshold, setThreshold] = useState(settings.receiptRequiredAbove == null ? "" : String(settings.receiptRequiredAbove));
  const save = useAction(
    () => api.put(path("/expense-claims/settings"), { payableAccountId: payable, receiptRequiredAbove: threshold ? parseAmount(threshold) : null }),
    onDone,
  );
  return (
    <Card title="Claim settings" className="mb-4">
      <form
        className="grid gap-4 sm:grid-cols-3"
        onSubmit={(e) => {
          e.preventDefault();
          save.mutate();
        }}
      >
        <Field label="Owed to staff (liability account)">
          {(id) => <AccountSelect id={id} value={payable} onChange={setPayable} filter={(a) => a.type === "Liability"} required />}
        </Field>
        <Field label="Receipt required above" hint="Blank: a receipt for every line">
          {(id) => <AmountInput id={id} value={threshold} onChange={(e) => setThreshold(e.target.value)} />}
        </Field>
        <div className="flex items-end justify-end gap-2">
          <ErrorMessage error={save.error} />
          <Button variant="secondary" onClick={onDone}>
            Cancel
          </Button>
          <Button type="submit" busy={save.isPending}>
            Save
          </Button>
        </div>
      </form>
    </Card>
  );
}

// ---------------------------------------------------------------- Form

interface DraftClaimLine {
  key: number;
  date: IsoDate;
  accountId: string;
  description: string;
  amount: string;
  taxCodeId: string;
  merchant: string;
  supplierPin: string;
  etimsInvoiceNumber: string;
  costCentreId: string;
  departmentId: string;
  projectId: string;
}

let nextKey = 1;
function blankClaimLine(): DraftClaimLine {
  return { key: nextKey++, date: today(), accountId: "", description: "", amount: "", taxCodeId: "", merchant: "", supplierPin: "", etimsInvoiceNumber: "", costCentreId: "", departmentId: "", projectId: "" };
}

export function ExpenseClaimForm() {
  const { id } = useParams();
  const existing = useCompanyQuery<ExpenseClaim>("expense-claim", `/expense-claims/${id}`, undefined, !!id);
  if (id && !existing.data) return <QueryState query={existing}>{() => null}</QueryState>;
  return <ClaimEditor key={id ?? "new"} existing={existing.data} />;
}

function ClaimEditor({ existing }: { existing?: ExpenseClaim }) {
  const path = useCompanyPath();
  const companyId = useCompanyId();
  const navigate = useNavigate();
  const dimensions = useDimensionsEnabled();
  const [purpose, setPurpose] = useState(existing?.purpose ?? "");
  const [claimantName, setClaimantName] = useState(existing?.claimantName ?? "");
  const [lines, setLines] = useState<DraftClaimLine[]>(
    existing?.lines.map((l) => ({
      key: nextKey++,
      date: l.date,
      accountId: l.accountId,
      description: l.description,
      amount: String(l.amount),
      taxCodeId: l.taxCodeId ?? "",
      merchant: l.merchant ?? "",
      supplierPin: l.supplierPin ?? "",
      etimsInvoiceNumber: l.etimsInvoiceNumber ?? "",
      costCentreId: l.costCentreId ?? "",
      departmentId: l.departmentId ?? "",
      projectId: l.projectId ?? "",
    })) ?? [blankClaimLine()],
  );
  const update = (key: number, patch: Partial<DraftClaimLine>) => setLines(lines.map((l) => (l.key === key ? { ...l, ...patch } : l)));
  const total = sum(lines.map((l) => parseAmount(l.amount) || 0));
  const save = useAction(
    () => {
      const body = {
        purpose,
        claimantName: claimantName || null,
        lines: lines.map((l) => ({
          date: l.date,
          accountId: l.accountId,
          description: l.description,
          amount: parseAmount(l.amount),
          taxCodeId: l.taxCodeId || null,
          merchant: l.merchant || null,
          supplierPin: l.supplierPin || null,
          etimsInvoiceNumber: l.etimsInvoiceNumber || null,
          costCentreId: l.costCentreId || null,
          departmentId: l.departmentId || null,
          projectId: l.projectId || null,
        })),
      };
      return existing ? api.put<ExpenseClaim>(path(`/expense-claims/${existing.id}`), body) : api.post<ExpenseClaim>(path("/expense-claims"), body);
    },
    (c) => navigate(`/c/${companyId}/expense-claims/${c.id}`),
  );

  return (
    <>
      <PageHeader title={existing ? "Edit claim" : "New expense claim"} description="Enter each receipt's total including VAT. Add photos of the receipts once the claim is saved." />
      <form
        className="space-y-4"
        onSubmit={(e) => {
          e.preventDefault();
          save.mutate();
        }}
      >
        <Card>
          <div className="grid gap-4 sm:grid-cols-3">
            <Field label="Purpose" className="sm:col-span-2">
              {(id) => <Input id={id} value={purpose} onChange={(e) => setPurpose(e.target.value)} placeholder="Client visit to Mombasa, 3 to 5 March" required />}
            </Field>
            <Field label="Your name" hint="As it should appear on the claim">
              {(id) => <Input id={id} value={claimantName} onChange={(e) => setClaimantName(e.target.value)} />}
            </Field>
          </div>
        </Card>
        {lines.map((l, i) => (
          <Card
            key={l.key}
            title={`Receipt ${i + 1}`}
            actions={
              lines.length > 1 && (
                <Button variant="ghost" onClick={() => setLines(lines.filter((x) => x.key !== l.key))}>
                  Remove
                </Button>
              )
            }
          >
            <div className="grid gap-4 sm:grid-cols-4">
              <Field label="Date">{(id) => <Input id={id} type="date" value={l.date} onChange={(e) => update(l.key, { date: e.target.value })} required />}</Field>
              <Field label="Expense account">
                {(id) => <AccountSelect id={id} value={l.accountId} onChange={(v) => update(l.key, { accountId: v })} filter={(a) => a.type === "Expense" || a.type === "Asset"} required />}
              </Field>
              <Field label="Description">{(id) => <Input id={id} value={l.description} onChange={(e) => update(l.key, { description: e.target.value })} required />}</Field>
              <Field label="Amount incl. VAT">{(id) => <AmountInput id={id} value={l.amount} onChange={(e) => update(l.key, { amount: e.target.value })} required />}</Field>
              <Field label="VAT">{(id) => <TaxSelect id={id} value={l.taxCodeId} onChange={(v) => update(l.key, { taxCodeId: v })} />}</Field>
              <Field label="Merchant">{(id) => <Input id={id} value={l.merchant} onChange={(e) => update(l.key, { merchant: e.target.value })} />}</Field>
              <Field label="Merchant KRA PIN" hint={l.taxCodeId ? "Needed to claim the input VAT" : undefined}>
                {(id) => <Input id={id} value={l.supplierPin} onChange={(e) => update(l.key, { supplierPin: e.target.value.toUpperCase() })} />}
              </Field>
              <Field label="eTIMS invoice number">{(id) => <Input id={id} value={l.etimsInvoiceNumber} onChange={(e) => update(l.key, { etimsInvoiceNumber: e.target.value })} />}</Field>
              {dimensions && (
                <div className="sm:col-span-4">
                  <LineDimensionPickers value={l} onChange={(patch) => update(l.key, Object.fromEntries(Object.entries(patch).map(([k, v]) => [k, v ?? ""])))} />
                </div>
              )}
            </div>
          </Card>
        ))}
        <div className="flex items-center justify-between">
          <Button variant="secondary" onClick={() => setLines([...lines, blankClaimLine()])}>
            Add receipt
          </Button>
          <p className="text-sm font-semibold">Total {money(total)}</p>
        </div>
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

// ---------------------------------------------------------------- Detail

type Prompt = "return" | "reject" | "finance" | "pay" | null;

export function ExpenseClaimDetail() {
  const { id } = useParams();
  const path = useCompanyPath();
  const companyId = useCompanyId();
  const navigate = useNavigate();
  const { can, session } = useSession();
  const accounts = byId(useAccounts().data);
  const taxes = byId(useTaxCodes().data);
  const dims = useDimensions();
  const claim = useCompanyQuery<ExpenseClaim>("expense-claim", `/expense-claims/${id}`);
  const [prompt, setPrompt] = useState<Prompt>(null);
  const [reason, setReason] = useState("");
  const [postingDate, setPostingDate] = useState("");
  const [pay, setPay] = useState({ bankAccountId: "", date: today(), reference: "" });
  const close = () => setPrompt(null);
  const act = (url: string, body?: unknown) => api.post<ExpenseClaim>(path(`/expense-claims/${id}/${url}`), body);
  const submit = useAction(() => act("submit"));
  const approve = useAction(() => act("approve"));
  const finance = useAction(() => act("finance-approve", { postingDate: postingDate || null }), close);
  const send = useAction(() => act(prompt === "return" ? "return" : "reject", { reason }), close);
  const paid = useAction(() => act("pay", { bankAccountId: pay.bankAccountId, date: pay.date, reference: pay.reference || null }), close);
  const remove = useAction(() => api.delete(path(`/expense-claims/${id}`)), () => navigate(`/c/${companyId}/expense-claims`));
  const error = submit.error ?? approve.error ?? remove.error;

  return (
    <QueryState query={claim}>
      {(c) => {
        const own = c.claimantId === session?.userId;
        // Segregation of duties: the API refuses any approval of one's own claim, so those buttons are not offered.
        const reviewer = !own && (can(Permission.ClaimsApprove) || can(Permission.ClaimsFinance));
        return (
          <>
            <PageHeader
              title={`${c.number ?? "Draft claim"}: ${c.purpose}`}
              description={c.claimantName}
              actions={
                <>
                  {c.status === "Draft" && own && can(Permission.ClaimsSubmit) && (
                    <>
                      <Button variant="danger" busy={remove.isPending} onClick={() => remove.mutate()}>
                        Delete
                      </Button>
                      <Button variant="secondary" onClick={() => navigate(`/c/${companyId}/expense-claims/${c.id}/edit`)}>
                        Edit
                      </Button>
                      <Button busy={submit.isPending} onClick={() => submit.mutate()}>
                        Submit
                      </Button>
                    </>
                  )}
                  {(c.status === "Submitted" || c.status === "ManagerApproved") && reviewer && (
                    <>
                      <Button variant="danger" onClick={() => setPrompt("reject")}>
                        Reject…
                      </Button>
                      <Button variant="secondary" onClick={() => setPrompt("return")}>
                        Return…
                      </Button>
                    </>
                  )}
                  {c.status === "Submitted" && !own && can(Permission.ClaimsApprove) && (
                    <Button busy={approve.isPending} onClick={() => approve.mutate()}>
                      Approve
                    </Button>
                  )}
                  {c.status === "ManagerApproved" && !own && c.managerApprovedBy !== session?.userId && can(Permission.ClaimsFinance) && <Button onClick={() => setPrompt("finance")}>Approve and post…</Button>}
                  {c.status === "Posted" && can(Permission.ClaimsFinance) && <Button onClick={() => setPrompt("pay")}>Record payment…</Button>}
                </>
              }
            />
            <ErrorMessage error={error} />
            {(prompt === "return" || prompt === "reject") && (
              <Card title={prompt === "return" ? "Return to the claimant for changes" : "Reject the claim"} className="mb-4">
                <form
                  className="flex flex-wrap items-end gap-2"
                  onSubmit={(e) => {
                    e.preventDefault();
                    send.mutate();
                  }}
                >
                  <Field label="Reason" className="flex-1">
                    {(fid) => <Input id={fid} value={reason} onChange={(e) => setReason(e.target.value)} required />}
                  </Field>
                  <Button variant="secondary" onClick={close}>
                    Cancel
                  </Button>
                  <Button type="submit" variant={prompt === "reject" ? "danger" : "primary"} busy={send.isPending}>
                    {prompt === "return" ? "Return" : "Reject"}
                  </Button>
                  <ErrorMessage error={send.error} />
                </form>
              </Card>
            )}
            {prompt === "finance" && (
              <Card title="Approve and post" className="mb-4">
                <form
                  className="flex flex-wrap items-end gap-2"
                  onSubmit={(e) => {
                    e.preventDefault();
                    finance.mutate();
                  }}
                >
                  <Field label="Posting date" hint="Blank: today">
                    {(fid) => <Input id={fid} type="date" value={postingDate} onChange={(e) => setPostingDate(e.target.value)} />}
                  </Field>
                  <p className="flex-1 text-xs text-slate-500">Debits each expense and the claimable VAT, and credits the amount owed to the claimant.</p>
                  <Button variant="secondary" onClick={close}>
                    Cancel
                  </Button>
                  <Button type="submit" busy={finance.isPending}>
                    Post
                  </Button>
                  <ErrorMessage error={finance.error} />
                </form>
              </Card>
            )}
            {prompt === "pay" && (
              <Card title="Reimburse the claimant" className="mb-4">
                <form
                  className="grid gap-4 sm:grid-cols-4"
                  onSubmit={(e) => {
                    e.preventDefault();
                    paid.mutate();
                  }}
                >
                  <Field label="Paid from">{(fid) => <BankAccountSelect id={fid} value={pay.bankAccountId} onChange={(v) => setPay({ ...pay, bankAccountId: v })} required />}</Field>
                  <Field label="Date">{(fid) => <Input id={fid} type="date" value={pay.date} onChange={(e) => setPay({ ...pay, date: e.target.value })} required />}</Field>
                  <Field label="Reference" hint="M-Pesa or bank reference">
                    {(fid) => <Input id={fid} value={pay.reference} onChange={(e) => setPay({ ...pay, reference: e.target.value })} />}
                  </Field>
                  <div className="flex items-end justify-end gap-2">
                    <Button variant="secondary" onClick={close}>
                      Cancel
                    </Button>
                    <Button type="submit" busy={paid.isPending}>
                      Record
                    </Button>
                  </div>
                  <ErrorMessage error={paid.error} />
                </form>
              </Card>
            )}
            {own && (c.status === "Submitted" || c.status === "ManagerApproved") && (
              <p className="mb-4 rounded-md bg-slate-100 p-3 text-sm text-slate-700">
                {c.status === "Submitted" ? "Waiting for a manager to approve." : "Approved by your manager; waiting for finance."} You cannot approve your own claim.
              </p>
            )}
            {c.status === "Draft" && c.returnReason && <p className="mb-4 rounded-md bg-amber-50 p-3 text-sm text-amber-800">Returned: {c.returnReason}</p>}
            {c.status === "Rejected" && c.rejectionReason && <p className="mb-4 rounded-md bg-red-50 p-3 text-sm text-red-800">Rejected: {c.rejectionReason}</p>}
            <dl className="mb-6 grid grid-cols-2 gap-4 text-sm sm:grid-cols-4">
              <Info label="Status" value={<ClaimBadge status={c.status} />} />
              <Info label="Total" value={money(c.total)} />
              <Info label="VAT claimable" value={money(c.taxTotal)} />
              <Info label="Created" value={dateTime(c.createdAt)} />
              <Info label="Submitted" value={c.submittedAt && dateTime(c.submittedAt)} />
              <Info label="Manager approval" value={c.managerApprovedBy && `${c.managerApprovedBy}, ${dateTime(c.managerApprovedAt!)}`} />
              <Info label="Finance approval" value={c.financeApprovedBy && `${c.financeApprovedBy}, ${dateTime(c.financeApprovedAt!)}`} />
              <Info
                label="Posted"
                value={
                  c.journalEntryId && (
                    <Link className="text-brand-700 hover:underline" to={`/c/${companyId}/journals/${c.journalEntryId}`}>
                      {date(c.postingDate!)}
                    </Link>
                  )
                }
              />
              <Info
                label="Paid"
                value={
                  c.paymentJournalId && (
                    <Link className="text-brand-700 hover:underline" to={`/c/${companyId}/journals/${c.paymentJournalId}`}>
                      {date(c.paidOn!)}
                      {c.paymentReference ? `, ${c.paymentReference}` : ""}
                    </Link>
                  )
                }
              />
            </dl>
            <Table
              dense
              rows={c.lines}
              rowKey={(l) => String(c.lines.indexOf(l))}
              columns={[
                { header: "Date", cell: (l) => date(l.date) },
                { header: "Account", cell: (l) => accountLabel(accounts.get(l.accountId)) },
                { header: "Description", cell: (l) => l.description },
                { header: "Merchant", cell: (l) => [l.merchant, l.supplierPin].filter(Boolean).join(", ") },
                { header: "eTIMS", cell: (l) => l.etimsInvoiceNumber },
                {
                  header: "Dimensions",
                  cell: (l) =>
                    dimensionTypes
                      .map((t) => l[t.key])
                      .filter(Boolean)
                      .map((d) => dimensionLabel(dims.data, d))
                      .join(", "),
                },
                { header: "VAT", cell: (l) => (l.taxCodeId ? `${taxes.get(l.taxCodeId)?.code ?? ""} ${money(l.taxAmount)}` : "") },
                { header: "Amount", align: "right", cell: (l) => money(l.amount), footer: money(c.total) },
              ]}
            />
            <div className="mt-6">
              <Receipts claimId={c.id} canAdd={c.status === "Draft" && own && can(Permission.ClaimsSubmit)} />
            </div>
          </>
        );
      }}
    </QueryState>
  );
}

function Receipts({ claimId, canAdd }: { claimId: string; canAdd: boolean }) {
  const path = useCompanyPath();
  const file = useRef<HTMLInputElement>(null);
  const [downloadError, setDownloadError] = useState<unknown>(null);
  const list = useCompanyQuery<Attachment[]>("expense-claim-receipts", `/expense-claims/${claimId}/receipts`);
  const upload = useAction((f: File) => api.upload<Attachment>(path(`/expense-claims/${claimId}/receipts`), f));

  return (
    <Card
      title="Receipts"
      actions={
        canAdd && (
          <>
            <input
              ref={file}
              type="file"
              accept="image/*,application/pdf"
              capture="environment"
              className="hidden"
              aria-label="Add a receipt"
              onChange={(e) => {
                const f = e.target.files?.[0];
                if (f) upload.mutate(f);
                e.target.value = "";
              }}
            />
            <Button variant="secondary" busy={upload.isPending} onClick={() => file.current?.click()}>
              Add receipt
            </Button>
          </>
        )
      }
    >
      <ErrorMessage error={upload.error ?? downloadError} />
      <QueryState query={list}>
        {(items) =>
          items.length === 0 ? (
            <p className="text-sm text-slate-500">No receipts yet. Photos or PDFs up to 10 MB.</p>
          ) : (
            <ul className="divide-y divide-slate-100 text-sm">
              {items.map((a) => (
                <li key={a.id} className="flex items-center justify-between py-2">
                  <button
                    type="button"
                    className="font-medium text-brand-700 hover:underline"
                    onClick={() => {
                      setDownloadError(null);
                      download(path(`/expense-claims/${claimId}/receipts/${a.id}`), undefined, a.fileName).catch(setDownloadError);
                    }}
                  >
                    {a.fileName}
                  </button>
                  <span className="text-xs text-slate-500">
                    {a.uploadedBy} · {dateTime(a.uploadedAt)}
                  </span>
                </li>
              ))}
            </ul>
          )
        }
      </QueryState>
    </Card>
  );
}
