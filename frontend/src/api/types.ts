// Shapes of the Ecosys Finance API (backend/src/Ecosys.Finance.Api/Contracts). Dates are ISO yyyy-mm-dd strings.

export type Guid = string;
export type IsoDate = string;

export interface Paged<T> {
  items: T[];
  page: number;
  pageSize: number;
  total: number;
}

export interface Company {
  id: Guid;
  code: string;
  name: string;
  baseCurrency: string;
  taxPin: string | null;
  createdAt: string;
  receivablesAccountId: Guid | null;
  payablesAccountId: Guid | null;
  suspenseAccountId: Guid | null;
  isWithholdingVatAgent: boolean;
}

export interface Currency {
  code: string;
  name: string;
  decimalPlaces: number;
}

export type PeriodStatus = "Open" | "Closed";

/** Sub-ledgers close for a period before the general ledger. */
export type Subledger = "Receivables" | "Payables" | "Cash" | "FixedAssets";

export interface Period {
  id: Guid;
  number: number;
  name: string;
  startDate: IsoDate;
  endDate: IsoDate;
  status: PeriodStatus;
  closedSubledgers: Subledger[];
}

export interface SubledgerCloseStatus {
  ledger: Subledger;
  label: string;
  closed: boolean;
  problems: string[];
  ready: boolean;
}

export interface PeriodCloseChecklist {
  periodId: Guid;
  period: string;
  status: PeriodStatus;
  pendingJournals: number;
  subledgers: SubledgerCloseStatus[];
  readyToClose: boolean;
}

export interface FiscalYear {
  id: Guid;
  name: string;
  startDate: IsoDate;
  endDate: IsoDate;
  isClosed: boolean;
  periods: Period[];
}

export type AccountType =
  | "Asset"
  | "Liability"
  | "Equity"
  | "Revenue"
  | "Expense";

export interface Account {
  id: Guid;
  code: string;
  name: string;
  type: AccountType;
  category: string;
  parentId: Guid | null;
  isPostable: boolean;
  isControlAccount: boolean;
  currencyCode: string | null;
  isActive: boolean;
  costType?: CostType | null;
}

export type CostType =
  | "Labour"
  | "Materials"
  | "Transport"
  | "Subcontract"
  | "Equipment"
  | "Overhead"
  | "Other";

export interface TaxCode {
  id: Guid;
  code: string;
  name: string;
  kind: "Vat" | "WithholdingVat" | "WithholdingIncomeTax";
  vatTreatment: "Standard" | "ZeroRated" | "Exempt" | null;
  isActive: boolean;
  rates: { effectiveFrom: IsoDate; ratePercent: number }[];
}

export interface Branch {
  id: Guid;
  code: string;
  name: string;
  isActive: boolean;
}

export type JournalStatus = "Draft" | "Submitted" | "Posted";

export interface JournalLine {
  id: Guid;
  lineNumber: number;
  accountId: Guid;
  branchId: Guid | null;
  description: string | null;
  currencyCode: string;
  exchangeRate: number;
  debit: number;
  credit: number;
  baseDebit: number;
  baseCredit: number;
}

export interface Journal {
  id: Guid;
  number: string | null;
  type: "Manual" | "System" | "Reversal" | "Closing";
  status: JournalStatus;
  entryDate: IsoDate;
  description: string;
  reference: string | null;
  sourceSystem: string | null;
  sourceReference: string | null;
  reversesJournalId: Guid | null;
  createdBy: string;
  submittedBy: string | null;
  postedBy: string | null;
  postedAt: string | null;
  totalBaseDebit: number;
  totalBaseCredit: number;
  lines: JournalLine[];
}

export interface JournalLineRequest {
  accountId: Guid;
  debit: number;
  credit: number;
  currencyCode?: string;
  description?: string;
}

export type TradeLedger = "Receivables" | "Payables";
export type DocumentStatus = "Draft" | "Submitted" | "Posted" | "Voided";
export type EtimsStatus =
  | "NotRequired"
  | "Pending"
  | "Signed"
  | "Rejected"
  | "Cancelled";

export interface Party {
  id: Guid;
  ledger: TradeLedger;
  code: string;
  name: string;
  taxPin: string | null;
  email: string | null;
  phone: string | null;
  currencyCode: string;
  controlAccountId: Guid;
  paymentTermsDays: number;
  creditLimit: number | null;
  withholdingVatTaxCodeId: Guid | null;
  withholdingIncomeTaxCodeId: Guid | null;
  bankName: string | null;
  bankAccountNumber: string | null;
  isActive: boolean;
  anonymisedAt?: string | null;
}

export interface TradeLine {
  id: Guid;
  lineNumber: number;
  accountId: Guid;
  description: string;
  quantity: number;
  unitPrice: number;
  discountPercent: number;
  taxCodeId: Guid | null;
  netAmount: number;
  taxAmount: number;
  lineTotal: number;
}

export interface TradeDocument {
  id: Guid;
  ledger: TradeLedger;
  kind: "Invoice" | "CreditNote" | "DebitNote";
  partyId: Guid;
  status: DocumentStatus;
  number: string | null;
  date: IsoDate;
  dueDate: IsoDate;
  currencyCode: string;
  exchangeRate: number;
  reference: string | null;
  description: string | null;
  originalDocumentId: Guid | null;
  netAmount: number;
  taxAmount: number;
  total: number;
  baseTotal: number;
  allocatedAmount: number;
  outstanding: number;
  journalId: Guid | null;
  createdBy: string;
  submittedBy: string | null;
  postedBy: string | null;
  voidReason: string | null;
  etimsStatus: EtimsStatus;
  etimsInvoiceNumber: number | null;
  etimsReceiptNumber: string | null;
  importBatchId: Guid | null;
  lines: TradeLine[];
}

export interface TradeLineRequest {
  accountId: Guid;
  description: string;
  quantity: number;
  unitPrice: number;
  discountPercent?: number;
  taxCodeId?: Guid | null;
}

export interface TradeDocumentRequest {
  partyId: Guid;
  date: IsoDate;
  lines: TradeLineRequest[];
  dueDate?: IsoDate | null;
  reference?: string | null;
  description?: string | null;
  originalDocumentId?: Guid | null;
}

export type PaymentMethod =
  | "BankTransfer"
  | "Cheque"
  | "Cash"
  | "MPesa"
  | "Card"
  | "Other";

export interface Settlement {
  id: Guid;
  ledger: TradeLedger;
  partyId: Guid;
  status: DocumentStatus;
  number: string | null;
  date: IsoDate;
  bankAccountId: Guid;
  method: PaymentMethod;
  currencyCode: string;
  cashAmount: number;
  withholdingAmount: number;
  total: number;
  allocatedAmount: number;
  unallocated: number;
  reference: string | null;
  createdBy: string;
  submittedBy: string | null;
  postedBy: string | null;
  voidReason: string | null;
}

export interface SettlementRequest {
  partyId: Guid;
  date: IsoDate;
  bankAccountId: Guid;
  method: PaymentMethod;
  cashAmount?: number | null;
  reference?: string | null;
  description?: string | null;
  allocations?: { documentId: Guid; amount: number }[];
}

export interface AgeingBuckets {
  current: number;
  days1To30: number;
  days31To60: number;
  days61To90: number;
  over90: number;
  unapplied: number;
  balance: number;
}

export interface AgeingRow {
  partyId: Guid;
  code: string;
  name: string;
  currencyCode: string;
  amounts: AgeingBuckets;
  baseBalance: number;
}

export interface AgeingReport {
  ledger: TradeLedger;
  asOf: IsoDate;
  baseCurrency: string;
  rows: AgeingRow[];
  baseTotals: AgeingBuckets;
}

export interface ControlReconciliation {
  asOf: IsoDate;
  rows: {
    accountCode: string;
    accountName: string;
    subLedger: number;
    generalLedger: number;
    difference: number;
  }[];
  isReconciled: boolean;
}

export interface PartyStatement {
  code: string;
  name: string;
  currencyCode: string;
  from: IsoDate;
  to: IsoDate;
  openingBalance: number;
  lines: {
    date: IsoDate;
    type: string;
    number: string | null;
    reference: string | null;
    debit: number;
    credit: number;
    balance: number;
  }[];
  closingBalance: number;
}

export interface TrialBalanceRow {
  accountId: Guid;
  code: string;
  name: string;
  type: AccountType;
  periodDebit: number;
  periodCredit: number;
  debit: number;
  credit: number;
}

export interface TrialBalance {
  currency: string;
  from: IsoDate | null;
  asOf: IsoDate;
  rows: TrialBalanceRow[];
  totalDebit: number;
  totalCredit: number;
  isBalanced: boolean;
}

export interface StatementSection {
  category: string;
  title: string;
  lines: { accountId: Guid; code: string; name: string; amount: number }[];
  total: number;
}

export interface ProfitAndLoss {
  currency: string;
  from: IsoDate;
  to: IsoDate;
  sections: StatementSection[];
  grossProfit: number;
  operatingProfit: number;
  profitBeforeTax: number;
  profitForPeriod: number;
}

export interface BalanceSheet {
  currency: string;
  asOf: IsoDate;
  assets: StatementSection[];
  liabilities: StatementSection[];
  equity: StatementSection[];
  unclosedProfit: number;
  totalAssets: number;
  totalLiabilities: number;
  totalEquity: number;
}

export interface AccountLedger {
  code: string;
  name: string;
  currency: string;
  from: IsoDate;
  to: IsoDate;
  openingBalance: number;
  lines: {
    journalId: Guid;
    journalNumber: string | null;
    entryDate: IsoDate;
    description: string;
    reference: string | null;
    sourceSystem: string | null;
    baseDebit: number;
    baseCredit: number;
    runningBalance: number;
  }[];
  closingBalance: number;
  /** Balance before this page's first line. */
  pageOpeningBalance: number;
  /** Pass as `after` for the next page; null on the last page. */
  nextCursor: string | null;
}

export type BankAccountKind = "Bank" | "Cash" | "PettyCash" | "MobileMoney";

export interface BankAccount {
  id: Guid;
  code: string;
  name: string;
  kind: BankAccountKind;
  glAccountId: Guid;
  currencyCode: string;
  bankName: string | null;
  accountNumber: string | null;
  isActive: boolean;
  reconciledTo: IsoDate | null;
  reconciledBalance: number | null;
}

export interface CashPosition {
  asOf: IsoDate;
  accounts: {
    bankAccountId: Guid;
    code: string;
    name: string;
    currencyCode: string;
    balance: number;
    baseBalance: number;
  }[];
  totalBase: number;
}

export interface StatementLine {
  id: Guid;
  date: IsoDate;
  description: string | null;
  reference: string | null;
  amount: number;
  balance: number | null;
  matchedJournalLineId: Guid | null;
  matchedBy: string | null;
  reconciliationId: Guid | null;
  /** Set when the line cleared an item that was uncleared at cut-over. */
  matchedOpeningItemId: Guid | null;
}

export interface StatementImport {
  id: Guid;
  fileName: string;
  lineCount: number;
  duplicateCount: number;
  matched: number;
}

export interface ReconciliationItem {
  id: Guid;
  date: IsoDate;
  number: string | null;
  reference: string | null;
  description: string | null;
  amount: number;
  /** An item uncleared at cut-over, from the bank account's opening position. */
  isOpeningItem: boolean;
}

export interface ReconciliationPreview {
  currencyCode: string;
  asOf: IsoDate;
  bookBalance: number;
  unclearedReceipts: ReconciliationItem[];
  unclearedPayments: ReconciliationItem[];
  unmatchedStatementLines: ReconciliationItem[];
  bankOnlyItems: ReconciliationItem[];
  adjustedBookBalance: number;
  statementBalance: number | null;
  difference: number | null;
}

export interface MpesaTransaction {
  id: Guid;
  transId: string;
  transTime: string;
  amount: number;
  billRefNumber: string | null;
  msisdn: string | null;
  payerName: string | null;
  status: "Received" | "Receipted" | "Suspense" | "Assigned";
  customerId: Guid | null;
  lastError: string | null;
}

export interface EtimsSettings {
  companyId: Guid;
  enabled: boolean;
  branchId: string;
  deviceSerial: string | null;
  nextInvoiceNumber: number;
}

export interface EtimsSubmission {
  id: Guid;
  documentId: Guid;
  invoiceNumber: number;
  status: EtimsStatus;
  attempts: number;
  nextAttemptAt: string;
  lastError: string | null;
  receiptNumber: string | null;
  needsAttention: boolean;
  createdAt: string;
}

export interface EtimsQueueStatus {
  pending: number;
  needsAttention: number;
  rejected: number;
  oldestPendingSince: string | null;
}

export type ImportKind =
  | "Accounts"
  | "Customers"
  | "Suppliers"
  | "OpenReceivables"
  | "OpenPayables"
  | "OpeningBalances"
  | "MonthlyHistory";
export type ImportStatus = "Validated" | "Invalid" | "Committed" | "Discarded";

export interface ImportBatch {
  id: Guid;
  kind: ImportKind;
  status: ImportStatus;
  fileName: string;
  openingDate: IsoDate | null;
  rowCount: number;
  errors: string[];
  summary: string[];
  createdBy: string;
  createdAt: string;
  committedBy: string | null;
  committedAt: string | null;
}
