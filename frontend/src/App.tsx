import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import type { ComponentType } from "react";
import {
  createBrowserRouter,
  Navigate,
  Outlet,
  RouterProvider,
  type RouteObject,
} from "react-router";
import { ApiError } from "./api/client";
import { SessionProvider, useSession } from "./auth/session";
import { CompanyLayout } from "./components/Layout";
import { AccountLedgerPage, Accounts } from "./pages/Accounts";
import { BankAccountDetail, BankAccounts, Mpesa } from "./pages/Banking";
import { Companies } from "./pages/Companies";
import { Dashboard } from "./pages/Dashboard";
import { DocumentDetail, DocumentForm, Documents } from "./pages/Documents";
import { JournalDetail, JournalForm, Journals } from "./pages/Journals";
import { Parties, PartyDetail } from "./pages/Parties";
import {
  AgeingPage,
  BalanceSheetPage,
  ProfitAndLossPage,
  TrialBalancePage,
} from "./pages/Reports";
import {
  SettlementDetail,
  SettlementForm,
  Settlements,
} from "./pages/Settlements";
import { Etims, Imports, Periods } from "./pages/Setup";
import { AuthCallback } from "./pages/AuthCallback";
import { SignIn } from "./pages/SignIn";
import { documentTypes } from "./pages/trade";

/** A route whose screen loads on first visit, keeping the initial bundle small. */
function lazyPage<M extends Record<string, unknown>>(
  load: () => Promise<M>,
  name: keyof M & string,
): Pick<RouteObject, "lazy"> {
  return {
    lazy: async () => ({ Component: (await load())[name] as ComponentType }),
  };
}

const periodEnd = () => import("./pages/PeriodEnd");
const tax = () => import("./pages/Tax");
const messaging = () => import("./pages/Messaging");
const delegations = () => import("./pages/Delegations");
const planning = () => import("./pages/Planning");
const assets = () => import("./pages/Assets");
const claims = () => import("./pages/Claims");
const enterprise = () => import("./pages/Enterprise");
const cash = () => import("./pages/Cash");
const analysis = () => import("./pages/Analysis");
const insights = () => import("./pages/Insights");
const allocations = () => import("./pages/Allocations");
const privacy = () => import("./pages/Privacy");

const essentialsRoutes: RouteObject[] = [
  { path: "recurring-journals", ...lazyPage(periodEnd, "RecurringJournals") },
  {
    path: "recurring-journals/new",
    ...lazyPage(periodEnd, "RecurringJournalForm"),
  },
  {
    path: "recurring-journals/:id",
    ...lazyPage(periodEnd, "RecurringJournalDetail"),
  },
  {
    path: "recurring-journals/:id/edit",
    ...lazyPage(periodEnd, "RecurringJournalForm"),
  },
  { path: "revaluation", ...lazyPage(periodEnd, "Revaluation") },
  { path: "reports/cash-flow", ...lazyPage(tax, "CashFlowPage") },
  { path: "tax/vat-return", ...lazyPage(tax, "VatReturnPage") },
  { path: "tax/withholdings", ...lazyPage(tax, "WithholdingsPage") },
  { path: "recurring-invoices", ...lazyPage(messaging, "RecurringInvoices") },
  {
    path: "recurring-invoices/new",
    ...lazyPage(messaging, "RecurringInvoiceForm"),
  },
  {
    path: "recurring-invoices/:id",
    ...lazyPage(messaging, "RecurringInvoiceDetail"),
  },
  {
    path: "recurring-invoices/:id/edit",
    ...lazyPage(messaging, "RecurringInvoiceForm"),
  },
  { path: "reminders", ...lazyPage(messaging, "Reminders") },
  { path: "emails", ...lazyPage(messaging, "Emails") },
  { path: "delegations", ...lazyPage(delegations, "Delegations") },
  { path: "audit", ...lazyPage(cash, "AuditTrail") },
  { path: "payment-runs", ...lazyPage(cash, "PaymentRun") },
  { path: "bank-transfers", ...lazyPage(cash, "BankTransfers") },
  { path: "cashbook", ...lazyPage(cash, "CashbookEntries") },
  { path: "cashbook/new", ...lazyPage(cash, "CashbookEntryForm") },
  { path: "cashbook/:id", ...lazyPage(cash, "CashbookEntryDetail") },
  {
    path: "tax/reconciliation",
    ...lazyPage(analysis, "TaxReconciliationPage"),
  },
  {
    path: "reports/variance",
    ...lazyPage(insights, "VarianceExplanationPage"),
  },
  { path: "assistant", ...lazyPage(insights, "AssistantPage") },
  { path: "privacy", ...lazyPage(privacy, "Privacy") },
  { path: "mpesa/missed", ...lazyPage(analysis, "MissedCallbacks") },
  { path: "supplier-statements", ...lazyPage(analysis, "SupplierStatement") },
];

/** Professional edition. The API answers 403 edition_required when the company's edition lacks the feature. */
const professionalRoutes: RouteObject[] = [
  { path: "allocations", ...lazyPage(allocations, "Allocations") },
  { path: "allocations/new", ...lazyPage(allocations, "AllocationForm") },
  { path: "allocations/:id", ...lazyPage(allocations, "AllocationDetail") },
  { path: "allocations/:id/edit", ...lazyPage(allocations, "AllocationForm") },
  { path: "reports/profitability", ...lazyPage(analysis, "ProfitabilityPage") },
  {
    path: "reports/cost-centre-performance",
    ...lazyPage(analysis, "CostCentrePerformancePage"),
  },
  { path: "reports/contract-wip", ...lazyPage(analysis, "ContractWipPage") },
  { path: "dimensions", ...lazyPage(planning, "Dimensions") },
  { path: "budgets", ...lazyPage(planning, "Budgets") },
  { path: "budgets/new", ...lazyPage(planning, "BudgetForm") },
  { path: "budgets/:id", ...lazyPage(planning, "BudgetDetail") },
  {
    path: "reports/budget-vs-actual",
    ...lazyPage(planning, "BudgetVsActualPage"),
  },
  {
    path: "reports/rolling-forecast",
    ...lazyPage(planning, "RollingForecastPage"),
  },
  {
    path: "reports/project-profitability",
    ...lazyPage(planning, "ProjectProfitabilityPage"),
  },
  { path: "asset-categories", ...lazyPage(assets, "AssetCategories") },
  { path: "fixed-assets", ...lazyPage(assets, "FixedAssets") },
  { path: "fixed-assets/new", ...lazyPage(assets, "FixedAssetForm") },
  { path: "fixed-assets/depreciation", ...lazyPage(assets, "Depreciation") },
  { path: "fixed-assets/reports", ...lazyPage(assets, "AssetReports") },
  { path: "fixed-assets/:id", ...lazyPage(assets, "FixedAssetDetail") },
  { path: "fixed-assets/:id/edit", ...lazyPage(assets, "FixedAssetForm") },
  { path: "expense-claims", ...lazyPage(claims, "ExpenseClaims") },
  { path: "expense-claims/new", ...lazyPage(claims, "ExpenseClaimForm") },
  { path: "expense-claims/:id", ...lazyPage(claims, "ExpenseClaimDetail") },
  { path: "expense-claims/:id/edit", ...lazyPage(claims, "ExpenseClaimForm") },
];

const enterpriseRoutes: RouteObject[] = [
  { path: "integration", ...lazyPage(enterprise, "IntegrationInbox") },
  { path: "commitments", ...lazyPage(enterprise, "Commitments") },
  {
    path: "integration/events/:id",
    ...lazyPage(enterprise, "IntegrationEventDetail"),
  },
  { path: "intercompany", ...lazyPage(enterprise, "Intercompany") },
  { path: "intercompany/new", ...lazyPage(enterprise, "IntercompanyForm") },
  { path: "intercompany/:id", ...lazyPage(enterprise, "IntercompanyDetail") },
  { path: "consolidation", ...lazyPage(enterprise, "ConsolidationGroups") },
  {
    path: "consolidation/:id",
    ...lazyPage(enterprise, "ConsolidationGroupDetail"),
  },
  { path: "intelligence", ...lazyPage(enterprise, "Intelligence") },
  {
    path: "intelligence/cash-forecast",
    ...lazyPage(enterprise, "CashForecastPage"),
  },
];

const queryClient = new QueryClient({
  defaultOptions: {
    queries: {
      // Business errors will not fix themselves on retry; network blips may.
      retry: (count, error) =>
        !(error instanceof ApiError && error.status < 500) && count < 2,
      refetchOnWindowFocus: false,
    },
  },
});

function RequireSession() {
  const { session } = useSession();
  return session ? <Outlet /> : <SignIn />;
}

const documentRoutes: RouteObject[] = Object.values(documentTypes).flatMap(
  (type) => [
    {
      path: type.resource,
      element: <Documents key={type.resource} type={type} />,
    },
    {
      path: `${type.resource}/new`,
      element: <DocumentForm key={type.resource} type={type} />,
    },
    {
      path: `${type.resource}/:documentId`,
      element: <DocumentDetail key={type.resource} type={type} />,
    },
  ],
);

export const routes: RouteObject[] = [
  { path: "/auth/callback", element: <AuthCallback /> },
  {
    element: <RequireSession />,
    children: [
      { path: "/", element: <Companies /> },
      {
        path: "/c/:companyId",
        element: <CompanyLayout />,
        children: [
          { index: true, element: <Dashboard /> },
          { path: "accounts", element: <Accounts /> },
          { path: "accounts/:accountId", element: <AccountLedgerPage /> },
          { path: "journals", element: <Journals /> },
          { path: "journals/new", element: <JournalForm /> },
          { path: "journals/:journalId", element: <JournalDetail /> },
          {
            path: "customers",
            element: <Parties key="c" ledger="Receivables" />,
          },
          {
            path: "customers/:partyId",
            element: <PartyDetail key="c" ledger="Receivables" />,
          },
          { path: "suppliers", element: <Parties key="s" ledger="Payables" /> },
          {
            path: "suppliers/:partyId",
            element: <PartyDetail key="s" ledger="Payables" />,
          },
          ...documentRoutes,
          {
            path: "receipts",
            element: <Settlements key="r" ledger="Receivables" />,
          },
          {
            path: "receipts/new",
            element: <SettlementForm key="r" ledger="Receivables" />,
          },
          {
            path: "receipts/:settlementId",
            element: <SettlementDetail key="r" ledger="Receivables" />,
          },
          {
            path: "payments",
            element: <Settlements key="p" ledger="Payables" />,
          },
          {
            path: "payments/new",
            element: <SettlementForm key="p" ledger="Payables" />,
          },
          {
            path: "payments/:settlementId",
            element: <SettlementDetail key="p" ledger="Payables" />,
          },
          {
            path: "receivables/ageing",
            element: <AgeingPage key="r" ledger="Receivables" />,
          },
          {
            path: "payables/ageing",
            element: <AgeingPage key="p" ledger="Payables" />,
          },
          { path: "bank-accounts", element: <BankAccounts /> },
          {
            path: "bank-accounts/:bankAccountId",
            element: <BankAccountDetail />,
          },
          { path: "mpesa", element: <Mpesa /> },
          { path: "reports/trial-balance", element: <TrialBalancePage /> },
          { path: "reports/profit-and-loss", element: <ProfitAndLossPage /> },
          { path: "reports/balance-sheet", element: <BalanceSheetPage /> },
          { path: "etims", element: <Etims /> },
          { path: "periods", element: <Periods /> },
          { path: "imports", element: <Imports /> },
          ...essentialsRoutes,
          ...professionalRoutes,
          ...enterpriseRoutes,
        ],
      },
      { path: "*", element: <Navigate to="/" replace /> },
    ],
  },
];

const router = createBrowserRouter(routes);

export function App() {
  return (
    <SessionProvider>
      <QueryClientProvider client={queryClient}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </SessionProvider>
  );
}
