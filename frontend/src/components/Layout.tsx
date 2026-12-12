import { NavLink, Outlet, useNavigate } from "react-router";
import { Feature, useEntitlements } from "../api/entitlements";
import { useCompany, useCompanyId } from "../api/hooks";
import { Permission, useSession } from "../auth/session";
import { NotificationBell } from "./Notifications";
import { cx } from "./ui";

interface NavItem {
  to: string;
  label: string;
  permission?: string;
  /** Edition feature that must be included. */
  feature?: string;
}

const sections: { title: string; items: NavItem[] }[] = [
  { title: "", items: [{ to: "", label: "Overview" }] },
  {
    title: "General ledger",
    items: [
      { to: "accounts", label: "Chart of accounts" },
      { to: "journals", label: "Journals" },
      { to: "recurring-journals", label: "Recurring journals" },
      { to: "reports/trial-balance", label: "Trial balance" },
    ],
  },
  {
    title: "Receivables",
    items: [
      { to: "customers", label: "Customers" },
      { to: "sales-invoices", label: "Sales invoices" },
      { to: "recurring-invoices", label: "Recurring invoices" },
      { to: "sales-credit-notes", label: "Credit notes" },
      { to: "sales-debit-notes", label: "Debit notes" },
      { to: "receipts", label: "Receipts" },
      { to: "receivables/ageing", label: "Ageing" },
      { to: "reminders", label: "Payment reminders" },
    ],
  },
  {
    title: "Payables",
    items: [
      { to: "suppliers", label: "Suppliers" },
      { to: "bills", label: "Bills" },
      { to: "supplier-credit-notes", label: "Credit notes" },
      { to: "supplier-debit-notes", label: "Debit notes" },
      { to: "payments", label: "Payments" },
      {
        to: "payment-runs",
        label: "Payment run",
        permission: Permission.PayablesManage,
      },
      { to: "payables/ageing", label: "Ageing" },
      { to: "supplier-statements", label: "Statement reconciliation" },
      {
        to: "expense-claims",
        label: "Expense claims",
        feature: Feature.ExpenseClaims,
      },
    ],
  },
  {
    title: "Cash and bank",
    items: [
      { to: "bank-accounts", label: "Bank accounts" },
      { to: "bank-transfers", label: "Transfers" },
      { to: "cashbook", label: "Cashbook entries" },
      { to: "mpesa", label: "M-Pesa" },
      {
        to: "mpesa/missed",
        label: "Missed M-Pesa callbacks",
        permission: Permission.CashReconcile,
      },
      {
        to: "intelligence/cash-forecast",
        label: "Cash forecast",
        feature: Feature.Intelligence,
      },
    ],
  },
  {
    title: "Fixed assets",
    items: [
      {
        to: "fixed-assets",
        label: "Asset register",
        feature: Feature.FixedAssets,
      },
      {
        to: "fixed-assets/depreciation",
        label: "Depreciation",
        feature: Feature.FixedAssets,
      },
      {
        to: "asset-categories",
        label: "Categories",
        feature: Feature.FixedAssets,
      },
      {
        to: "fixed-assets/reports",
        label: "Asset reports",
        feature: Feature.FixedAssets,
      },
    ],
  },
  {
    title: "Planning",
    items: [
      {
        to: "budgets",
        label: "Budgets and forecasts",
        feature: Feature.Budgets,
      },
      {
        to: "reports/budget-vs-actual",
        label: "Budget vs actual",
        feature: Feature.Budgets,
      },
      {
        to: "reports/variance",
        label: "Variance explanation",
        feature: Feature.VarianceAnalysis,
      },
      {
        to: "reports/rolling-forecast",
        label: "Rolling forecast",
        feature: Feature.Budgets,
      },
      {
        to: "reports/project-profitability",
        label: "Project profitability",
        feature: Feature.ProjectAccounting,
      },
      {
        to: "commitments",
        label: "Orders and POs",
        feature: Feature.IntegrationInbox,
      },
      {
        to: "reports/profitability",
        label: "Profitability",
        feature: Feature.ProjectAccounting,
      },
      {
        to: "reports/contract-wip",
        label: "Contract WIP (IFRS 15)",
        feature: Feature.ProjectAccounting,
      },
      {
        to: "reports/cost-centre-performance",
        label: "Cost centre performance",
        feature: Feature.Dimensions,
      },
      { to: "dimensions", label: "Dimensions", feature: Feature.Dimensions },
      {
        to: "allocations",
        label: "Overhead allocation",
        feature: Feature.Dimensions,
      },
    ],
  },
  {
    title: "Reports",
    items: [
      { to: "reports/profit-and-loss", label: "Profit and loss" },
      { to: "reports/balance-sheet", label: "Balance sheet" },
      { to: "reports/cash-flow", label: "Cash flow" },
      { to: "intelligence", label: "Insights", feature: Feature.Intelligence },
      {
        to: "assistant",
        label: "Ask the assistant",
        feature: Feature.Assistant,
      },
    ],
  },
  {
    title: "Group",
    items: [
      {
        to: "intercompany",
        label: "Intercompany",
        feature: Feature.Intercompany,
      },
      {
        to: "consolidation",
        label: "Consolidation",
        feature: Feature.Consolidation,
      },
    ],
  },
  {
    title: "Tax",
    items: [
      { to: "tax/vat-return", label: "VAT return" },
      { to: "tax/withholdings", label: "Withholding tax" },
      { to: "tax/reconciliation", label: "Tax reconciliation" },
      { to: "etims", label: "KRA eTIMS" },
    ],
  },
  {
    title: "Period end and setup",
    items: [
      { to: "periods", label: "Periods" },
      { to: "revaluation", label: "Currency revaluation" },
      { to: "delegations", label: "Approval cover" },
      {
        to: "integration",
        label: "Integration inbox",
        feature: Feature.IntegrationInbox,
        permission: Permission.IntegrationManage,
      },
      { to: "emails", label: "Email outbox" },
      { to: "audit", label: "Audit trail", permission: Permission.AuditView },
      {
        to: "privacy",
        label: "Data protection",
        permission: Permission.PrivacyManage,
      },
      {
        to: "imports",
        label: "Data migration",
        permission: Permission.MigrationManage,
      },
    ],
  },
];

export function CompanyLayout() {
  const companyId = useCompanyId();
  const company = useCompany();
  const { session, signOut, can } = useSession();
  const entitlements = useEntitlements();
  const visible = (item: NavItem) =>
    (!item.permission || can(item.permission)) &&
    (!item.feature || entitlements.has(item.feature));
  const navigate = useNavigate();

  return (
    <div className="flex min-h-screen">
      <aside className="sticky top-0 print:hidden flex h-screen w-60 shrink-0 flex-col overflow-y-auto border-r border-slate-200 bg-white">
        <div className="border-b border-slate-200 px-4 py-4">
          <p className="text-xs font-semibold tracking-wide text-brand-700 uppercase">
            Ecosys Finance
          </p>
          <div className="flex items-start justify-between gap-2">
            <button
              type="button"
              onClick={() => navigate("/")}
              className="mt-1 w-full truncate text-left text-sm font-semibold text-slate-900 hover:underline"
              title="Switch company"
            >
              {company.data?.name ?? "…"}
            </button>
            <div className="mt-0.5">
              <NotificationBell companyId={companyId} />
            </div>
          </div>
          {company.data && (
            <p className="text-xs text-slate-500">
              {company.data.code} · {company.data.baseCurrency}
              {entitlements.edition && ` · ${entitlements.edition}`}
            </p>
          )}
        </div>
        <nav className="flex-1 px-2 py-3" aria-label="Main">
          {sections
            .map((section) => ({
              ...section,
              items: section.items.filter(visible),
            }))
            .filter((section) => section.items.length > 0)
            .map((section) => (
              <div key={section.title || "home"} className="mb-3">
                {section.title && (
                  <p className="px-2 pb-1 text-xs font-semibold text-slate-500">
                    {section.title}
                  </p>
                )}
                <ul>
                  {section.items.map((item) => (
                    <li key={item.to}>
                      <NavLink
                        to={`/c/${companyId}/${item.to}`}
                        end={item.to === ""}
                        className={({ isActive }) =>
                          cx(
                            "block rounded-md px-2 py-1.5 text-sm",
                            isActive
                              ? "bg-brand-50 font-medium text-brand-800"
                              : "text-slate-700 hover:bg-slate-100",
                          )
                        }
                      >
                        {item.label}
                      </NavLink>
                    </li>
                  ))}
                </ul>
              </div>
            ))}
        </nav>
        <div className="border-t border-slate-200 px-4 py-3 text-xs text-slate-500">
          <p className="truncate" title={session?.userId}>
            {session?.userId}
          </p>
          <button
            type="button"
            onClick={signOut}
            className="mt-1 font-medium text-slate-700 hover:underline"
          >
            Sign out
          </button>
        </div>
      </aside>
      <main className="min-w-0 flex-1 px-8 py-6 print:p-0">
        <Outlet />
      </main>
    </div>
  );
}
