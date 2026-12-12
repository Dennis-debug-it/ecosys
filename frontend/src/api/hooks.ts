import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useParams } from "react-router";
import { api } from "./client";
import type { Account, BankAccount, Branch, Company, Currency, FiscalYear, Party, TaxCode, TradeLedger } from "./types";

export function useCompanyId(): string {
  const { companyId } = useParams();
  if (!companyId) throw new Error("No company in the address.");
  return companyId;
}

/** API path under the current company. */
export function useCompanyPath(): (path: string) => string {
  const companyId = useCompanyId();
  return (path: string) => `/api/v1/companies/${companyId}${path}`;
}

export function useCompany() {
  const companyId = useCompanyId();
  return useQuery({ queryKey: ["company", companyId], queryFn: () => api.get<Company>(`/api/v1/companies/${companyId}`), staleTime: 60_000 });
}

export function useAccounts() {
  const path = useCompanyPath();
  const companyId = useCompanyId();
  return useQuery({ queryKey: ["accounts", companyId], queryFn: () => api.get<Account[]>(path("/accounts")), staleTime: 60_000 });
}

export function useTaxCodes() {
  const path = useCompanyPath();
  const companyId = useCompanyId();
  return useQuery({ queryKey: ["tax-codes", companyId], queryFn: () => api.get<TaxCode[]>(path("/tax-codes")), staleTime: 60_000 });
}

export function useBranches() {
  const path = useCompanyPath();
  const companyId = useCompanyId();
  return useQuery({ queryKey: ["branches", companyId], queryFn: () => api.get<Branch[]>(path("/branches")), staleTime: 60_000 });
}

export function useParties(ledger: TradeLedger) {
  const path = useCompanyPath();
  const companyId = useCompanyId();
  const resource = ledger === "Receivables" ? "customers" : "suppliers";
  return useQuery({ queryKey: [resource, companyId], queryFn: () => api.get<Party[]>(path(`/${resource}`)) });
}

export function useBankAccounts() {
  const path = useCompanyPath();
  const companyId = useCompanyId();
  return useQuery({ queryKey: ["bank-accounts", companyId], queryFn: () => api.get<BankAccount[]>(path("/bank-accounts")) });
}

export function useFiscalYears() {
  const path = useCompanyPath();
  const companyId = useCompanyId();
  return useQuery({ queryKey: ["fiscal-years", companyId], queryFn: () => api.get<FiscalYear[]>(path("/fiscal-years")) });
}

export function useCurrencies() {
  return useQuery({ queryKey: ["currencies"], queryFn: () => api.get<Currency[]>("/api/v1/currencies"), staleTime: Infinity });
}

/** Lookup by id, for showing names in tables. */
export function byId<T extends { id: string }>(items: T[] | undefined): Map<string, T> {
  return new Map((items ?? []).map((item) => [item.id, item]));
}

export function accountLabel(account: Account | undefined): string {
  return account ? `${account.code} ${account.name}` : "";
}

/** A GET under the current company, cached by its path and query. */
export function useCompanyQuery<T>(key: string, url: string, query?: Record<string, string | number | boolean | undefined>, enabled = true) {
  const path = useCompanyPath();
  const companyId = useCompanyId();
  return useQuery({ queryKey: [key, companyId, url, query], queryFn: () => api.get<T>(path(url), query), enabled });
}

/** A write that refreshes every cached read when it succeeds: postings move many balances at once. */
export function useAction<TArgs = void, TResult = unknown>(fn: (args: TArgs) => Promise<TResult>, onSuccess?: (result: TResult) => void) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: fn,
    onSuccess: (result) => {
      void queryClient.invalidateQueries();
      onSuccess?.(result);
    },
  });
}
