import { useEffect, useState } from "react";
import { accountLabel, byId, useAccounts, useCompanyQuery } from "../api/hooks";
import { Feature, useEntitlements } from "../api/entitlements";

export type SuggestionContext = "Sales" | "Purchases" | "Cashbook";

export interface AccountSuggestion {
  accountId: string;
  taxCodeId: string | null;
  costCentreId: string | null;
  departmentId: string | null;
  projectId: string | null;
  confidence: number;
  uses: number;
  lastUsed: string;
  reason: string;
}

function useDebounced<T>(value: T, ms: number): T {
  const [debounced, setDebounced] = useState(value);
  useEffect(() => {
    const timer = setTimeout(() => setDebounced(value), ms);
    return () => clearTimeout(timer);
  }, [value, ms]);
  return debounced;
}

/**
 * Up to three accounts this company used for similar lines before (same party, similar words), shown under a line
 * while its account is still empty. Choosing one fills the account, and the usual VAT code and dimensions where blank.
 */
export function AccountSuggestions({
  context,
  description,
  partyId,
  active,
  onPick,
}: {
  context: SuggestionContext;
  description: string;
  partyId?: string;
  active: boolean;
  onPick: (s: AccountSuggestion) => void;
}) {
  const { has } = useEntitlements();
  const text = useDebounced(description.trim(), 400);
  const enabled =
    active && has(Feature.Suggestions) && (text.length >= 3 || !!partyId);
  const suggestions = useCompanyQuery<AccountSuggestion[]>(
    "account-suggestions",
    "/suggestions/accounts",
    { context, description: text || undefined, partyId: partyId || undefined },
    enabled,
  );
  const accounts = byId(useAccounts().data);
  if (!enabled || !suggestions.data?.length) return null;
  return (
    <div
      className="mt-1 flex flex-wrap items-center gap-1 text-xs"
      aria-label="Suggested accounts"
    >
      <span className="text-slate-500">Suggested:</span>
      {suggestions.data.map((s) => (
        <button
          key={s.accountId}
          type="button"
          title={`${s.reason}. Last used ${s.lastUsed}.`}
          className="rounded-full bg-brand-50 px-2 py-0.5 text-brand-800 ring-1 ring-brand-100 hover:bg-brand-100"
          onClick={() => onPick(s)}
        >
          {accountLabel(accounts.get(s.accountId))} ·{" "}
          {Math.round(s.confidence * 100)}%
        </button>
      ))}
    </div>
  );
}

/** The fields a suggestion fills: the account always, the VAT code and dimensions only where the line has none. */
export function applySuggestion<
  T extends {
    accountId: string;
    taxCodeId: string;
    costCentreId?: string | null;
    departmentId?: string | null;
    projectId?: string | null;
  },
>(line: T, s: AccountSuggestion): Partial<T> {
  return {
    accountId: s.accountId,
    taxCodeId: line.taxCodeId || s.taxCodeId || "",
    costCentreId: line.costCentreId || s.costCentreId || "",
    departmentId: line.departmentId || s.departmentId || "",
    projectId: line.projectId || s.projectId || "",
  } as Partial<T>;
}
