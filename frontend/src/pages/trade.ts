import type { TradeDocument, TradeLedger } from "../api/types";

export interface DocumentType {
  resource: string;
  ledger: TradeLedger;
  kind: TradeDocument["kind"];
  title: string;
  single: string;
}

export const documentTypes: Record<string, DocumentType> = {
  "sales-invoices": { resource: "sales-invoices", ledger: "Receivables", kind: "Invoice", title: "Sales invoices", single: "Sales invoice" },
  "sales-credit-notes": { resource: "sales-credit-notes", ledger: "Receivables", kind: "CreditNote", title: "Credit notes", single: "Credit note" },
  bills: { resource: "bills", ledger: "Payables", kind: "Invoice", title: "Supplier bills", single: "Bill" },
  "supplier-credit-notes": { resource: "supplier-credit-notes", ledger: "Payables", kind: "CreditNote", title: "Supplier credit notes", single: "Supplier credit note" },
  "sales-debit-notes": { resource: "sales-debit-notes", ledger: "Receivables", kind: "DebitNote", title: "Debit notes", single: "Debit note" },
  "supplier-debit-notes": { resource: "supplier-debit-notes", ledger: "Payables", kind: "DebitNote", title: "Supplier debit notes", single: "Supplier debit note" },
};

/** Invoices, bills and debit notes increase the balance and are settled by receipts, payments and credit notes. */
export const isCharge = (kind: TradeDocument["kind"]) => kind !== "CreditNote";

export function documentType(ledger: TradeLedger, kind: TradeDocument["kind"]): DocumentType {
  return Object.values(documentTypes).find((t) => t.ledger === ledger && t.kind === kind)!;
}

export const partyResource = (ledger: TradeLedger) => (ledger === "Receivables" ? "customers" : "suppliers");
export const settlementResource = (ledger: TradeLedger) => (ledger === "Receivables" ? "receipts" : "payments");
