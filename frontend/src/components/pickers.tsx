import type { SelectHTMLAttributes } from "react";
import { useAccounts, useBankAccounts, useParties, useTaxCodes } from "../api/hooks";
import type { Account, TaxCode, TradeLedger } from "../api/types";
import { Select } from "./ui";

type Props = Omit<SelectHTMLAttributes<HTMLSelectElement>, "value" | "onChange"> & {
  value: string;
  onChange: (value: string) => void;
};

/** Postable, active accounts, optionally narrowed (for example, no control accounts on manual journals). */
export function AccountSelect({ value, onChange, filter, placeholder = "Choose an account", ...props }: Props & { filter?: (a: Account) => boolean; placeholder?: string }) {
  const accounts = useAccounts();
  const options = (accounts.data ?? []).filter((a) => a.isPostable && a.isActive && (!filter || filter(a)));
  return (
    <Select {...props} value={value} onChange={(e) => onChange(e.target.value)}>
      <option value="">{accounts.isPending ? "Loading…" : placeholder}</option>
      {options.map((a) => (
        <option key={a.id} value={a.id}>
          {a.code} {a.name}
          {a.currencyCode ? ` (${a.currencyCode})` : ""}
        </option>
      ))}
    </Select>
  );
}

export function TaxSelect({ value, onChange, kinds = ["Vat"], ...props }: Props & { kinds?: TaxCode["kind"][] }) {
  const taxes = useTaxCodes();
  return (
    <Select {...props} value={value} onChange={(e) => onChange(e.target.value)}>
      <option value="">No tax</option>
      {(taxes.data ?? [])
        .filter((t) => t.isActive && kinds.includes(t.kind))
        .map((t) => (
          <option key={t.id} value={t.id}>
            {t.code}
          </option>
        ))}
    </Select>
  );
}

export function PartySelect({ ledger, value, onChange, ...props }: Props & { ledger: TradeLedger }) {
  const parties = useParties(ledger);
  return (
    <Select {...props} value={value} onChange={(e) => onChange(e.target.value)}>
      <option value="">{ledger === "Receivables" ? "Choose a customer" : "Choose a supplier"}</option>
      {(parties.data ?? [])
        .filter((p) => p.isActive)
        .map((p) => (
          <option key={p.id} value={p.id}>
            {p.code} {p.name} ({p.currencyCode})
          </option>
        ))}
    </Select>
  );
}

export function BankAccountSelect({ value, onChange, ...props }: Props) {
  const banks = useBankAccounts();
  return (
    <Select {...props} value={value} onChange={(e) => onChange(e.target.value)}>
      <option value="">Choose a bank or cash account</option>
      {(banks.data ?? [])
        .filter((b) => b.isActive)
        .map((b) => (
          <option key={b.id} value={b.id}>
            {b.code} {b.name} ({b.currencyCode})
          </option>
        ))}
    </Select>
  );
}
