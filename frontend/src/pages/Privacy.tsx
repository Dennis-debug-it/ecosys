import { useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { api, download } from "../api/client";
import {
  useAction,
  useCompanyPath,
  useCompanyQuery,
  useParties,
} from "../api/hooks";
import type { Guid, IsoDate, TradeLedger } from "../api/types";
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
  Select,
} from "../components/ui";
import { date, dateTime } from "../lib/format";

type ErasureMode = "ContactDetails" | "Full";

interface RetentionStatus {
  lastActivity: IsoDate | null;
  retainUntil: IsoDate | null;
  canAnonymise: boolean;
  explanation: string;
  anonymisedAt: string | null;
}

interface ErasureResult {
  mode: ErasureMode;
  emails: number;
  mpesaPayments: number;
  bankDetailChanges: number;
  integrationEvents: number;
  etimsSubmissions: number;
  auditEntries: number;
}

interface ErasureCandidate {
  partyId: Guid;
  ledger: TradeLedger;
  code: string;
  name: string;
  lastActivity: IsoDate | null;
  retainUntil: IsoDate | null;
}

interface PrivacyRequest {
  id: Guid;
  subject: "Party" | "User";
  subjectRef: string;
  action: "Export" | "ContactErasure" | "Anonymisation";
  reason: string | null;
  summary: string;
  performedBy: string;
  performedAt: string;
}

const actionLabels: Record<PrivacyRequest["action"], string> = {
  Export: "Copy provided",
  ContactErasure: "Contact details erased",
  Anonymisation: "Anonymised",
};

export function erasureSummary(r: ErasureResult): string {
  const parts = (
    [
      [r.emails, "email", "emails"],
      [r.mpesaPayments, "M-Pesa payment", "M-Pesa payments"],
      [r.bankDetailChanges, "bank detail change", "bank detail changes"],
      [r.integrationEvents, "integration event", "integration events"],
      [r.etimsSubmissions, "eTIMS submission", "eTIMS submissions"],
      [r.auditEntries, "history entry", "history entries"],
    ] as const
  )
    .filter(([n]) => n > 0)
    .map(([n, one, many]) => `${n} ${n === 1 ? one : many}`);
  return parts.length
    ? `Erased from ${parts.join(", ")}.`
    : "Nothing else held needed erasing.";
}

/** Data subject requests under the Data Protection Act 2019: copies, contact erasure, and anonymisation after the retention period. */
export function Privacy() {
  const [ledger, setLedger] = useState<TradeLedger>("Receivables");
  const [partyId, setPartyId] = useState("");
  const [userId, setUserId] = useState("");
  const [userError, setUserError] = useState<unknown>(null);
  const path = useCompanyPath();
  const queryClient = useQueryClient();
  const candidates = useCompanyQuery<ErasureCandidate[]>(
    "privacy-candidates",
    "/privacy/erasure-candidates",
  );
  const register = useCompanyQuery<PrivacyRequest[]>(
    "privacy-register",
    "/privacy/requests",
  );
  const customers = useParties("Receivables");
  const suppliers = useParties("Payables");
  const partyNames = new Map(
    [...(customers.data ?? []), ...(suppliers.data ?? [])].map((p) => [
      p.id,
      `${p.code} ${p.name}`,
    ]),
  );

  const exportUser = useAction(async () => {
    setUserError(null);
    await download(
      path("/privacy/users/export"),
      { userId: userId.trim() },
      `user-data-${userId.trim()}.json`,
    );
  });

  return (
    <div className="space-y-6">
      <PageHeader
        title="Data protection"
        description="Requests from customers, suppliers and staff under the Data Protection Act 2019. Every action is entered in the register below."
      />

      <Card title="Customer or supplier">
        <div className="grid gap-4 sm:grid-cols-3">
          <Field label="Ledger">
            {(id) => (
              <Select
                id={id}
                value={ledger}
                onChange={(e) => {
                  setLedger(e.target.value as TradeLedger);
                  setPartyId("");
                }}
              >
                <option value="Receivables">Customers</option>
                <option value="Payables">Suppliers</option>
              </Select>
            )}
          </Field>
          <Field label="Party" className="sm:col-span-2">
            {(id) => (
              <AnyPartySelect
                id={id}
                ledger={ledger}
                value={partyId}
                onChange={setPartyId}
              />
            )}
          </Field>
        </div>
        {partyId && <PartyRequests key={partyId} partyId={partyId} />}
      </Card>

      <Card title="Person using the system">
        <p className="mb-3 text-sm text-slate-600">
          Their expense claims, comments, emails they queued and what they did
          in the books. Records they prepared or approved are kept as the audit
          trail; staff records themselves are held in HRMIS.
        </p>
        <div className="flex flex-wrap items-end gap-3">
          <Field label="User id (sign-in email)" className="min-w-72">
            {(id) => (
              <Input
                id={id}
                type="email"
                value={userId}
                onChange={(e) => setUserId(e.target.value)}
              />
            )}
          </Field>
          <Button
            variant="secondary"
            disabled={!userId.trim()}
            busy={exportUser.isPending}
            onClick={() =>
              exportUser.mutate(undefined, {
                onError: setUserError,
                onSuccess: () =>
                  void queryClient.invalidateQueries({
                    queryKey: ["privacy-register"],
                  }),
              })
            }
          >
            Download a copy
          </Button>
        </div>
        <ErrorMessage error={userError} />
      </Card>

      <Card title="Ready to anonymise">
        <p className="mb-3 text-sm text-slate-600">
          Inactive parties whose records are past the retention period, with
          nothing outstanding.
        </p>
        <QueryState query={candidates}>
          {(rows) => (
            <Table
              dense
              rows={rows}
              rowKey={(r) => r.partyId}
              empty="No parties are past the retention period."
              onRowClick={(r) => {
                setLedger(r.ledger);
                setPartyId(r.partyId);
                window.scrollTo({ top: 0, behavior: "smooth" });
              }}
              columns={[
                { header: "Party", cell: (r) => `${r.code} ${r.name}` },
                {
                  header: "Ledger",
                  cell: (r) =>
                    r.ledger === "Receivables" ? "Customer" : "Supplier",
                },
                {
                  header: "Last transaction",
                  cell: (r) => date(r.lastActivity),
                },
                { header: "Kept until", cell: (r) => date(r.retainUntil) },
              ]}
            />
          )}
        </QueryState>
      </Card>

      <Card title="Register of requests">
        <QueryState query={register}>
          {(rows) => (
            <Table
              dense
              rows={rows}
              rowKey={(r) => r.id}
              empty="No requests yet."
              columns={[
                { header: "When", cell: (r) => dateTime(r.performedAt) },
                {
                  header: "Action",
                  cell: (r) => (
                    <Badge tone={r.action === "Export" ? "blue" : "amber"}>
                      {actionLabels[r.action]}
                    </Badge>
                  ),
                },
                {
                  header: "Subject",
                  cell: (r) =>
                    r.subject === "Party"
                      ? (partyNames.get(r.subjectRef) ?? r.subjectRef)
                      : r.subjectRef,
                },
                { header: "Reason", cell: (r) => r.reason ?? "" },
                {
                  header: "Summary",
                  cell: (r) => (
                    <span className="text-slate-600">{r.summary}</span>
                  ),
                },
                { header: "By", cell: (r) => r.performedBy },
              ]}
            />
          )}
        </QueryState>
      </Card>
    </div>
  );
}

/** Includes inactive parties: requests often come from former customers and suppliers. */
function AnyPartySelect({
  id,
  ledger,
  value,
  onChange,
}: {
  id: string;
  ledger: TradeLedger;
  value: string;
  onChange: (v: string) => void;
}) {
  const parties = useParties(ledger);
  return (
    <Select id={id} value={value} onChange={(e) => onChange(e.target.value)}>
      <option value="">
        {ledger === "Receivables" ? "Choose a customer" : "Choose a supplier"}
      </option>
      {(parties.data ?? []).map((p) => (
        <option key={p.id} value={p.id}>
          {p.code} {p.name}
          {p.isActive ? "" : " (inactive)"}
        </option>
      ))}
    </Select>
  );
}

function PartyRequests({ partyId }: { partyId: Guid }) {
  const path = useCompanyPath();
  const retention = useCompanyQuery<RetentionStatus>(
    "privacy-retention",
    `/privacy/parties/${partyId}/retention`,
  );
  const [reason, setReason] = useState("");
  const [result, setResult] = useState<string | null>(null);
  const exportParty = useAction(() =>
    download(
      path(`/privacy/parties/${partyId}/export`),
      undefined,
      `party-data-${partyId}.json`,
    ),
  );
  const erase = useAction(
    (mode: ErasureMode) =>
      api.post<ErasureResult>(path(`/privacy/parties/${partyId}/erase`), {
        mode,
        reason,
      }),
    (r) => {
      setResult(erasureSummary(r));
      setReason("");
    },
  );

  const confirmErase = (mode: ErasureMode) => {
    const message =
      mode === "Full"
        ? "Anonymise this party? Its name, PIN, contact and bank details are erased everywhere, including the history. This cannot be undone. Ledger amounts and document numbers stay."
        : "Erase this party's email, phone and address, and the emails sent to it? This cannot be undone. The name, PIN and documents are kept for the tax record.";
    if (window.confirm(message)) erase.mutate(mode);
  };

  return (
    <div className="mt-4 space-y-4 border-t border-slate-200 pt-4">
      <QueryState query={retention}>
        {(r) => (
          <div className="text-sm">
            {r.anonymisedAt ? (
              <Badge tone="gray">Anonymised {dateTime(r.anonymisedAt)}</Badge>
            ) : (
              <p className="text-slate-700">{r.explanation}</p>
            )}
          </div>
        )}
      </QueryState>

      <div className="flex flex-wrap items-end gap-3">
        <Button
          variant="secondary"
          busy={exportParty.isPending}
          onClick={() => exportParty.mutate()}
        >
          Download a copy
        </Button>
        <Field
          label="Reason for erasure"
          hint="For example: customer request by email, 3 March"
          className="min-w-80 grow"
        >
          {(id) => (
            <Input
              id={id}
              value={reason}
              maxLength={500}
              onChange={(e) => setReason(e.target.value)}
            />
          )}
        </Field>
        <Button
          variant="danger"
          disabled={!reason.trim() || !!retention.data?.anonymisedAt}
          busy={erase.isPending && erase.variables === "ContactDetails"}
          onClick={() => confirmErase("ContactDetails")}
        >
          Erase contact details
        </Button>
        <Button
          variant="danger"
          disabled={!reason.trim() || !retention.data?.canAnonymise}
          busy={erase.isPending && erase.variables === "Full"}
          onClick={() => confirmErase("Full")}
          title={
            retention.data && !retention.data.canAnonymise
              ? retention.data.explanation
              : undefined
          }
        >
          Anonymise
        </Button>
      </div>
      {result && <p className="text-sm text-green-700">{result}</p>}
      <ErrorMessage error={erase.error ?? exportParty.error} />
    </div>
  );
}
