namespace Ecosys.Finance.Api.Auth;

/// <summary>
/// Permissions carried as "permission" claims in the access token issued by Ecosys authentication.
/// "finance.*" grants all of them.
/// </summary>
public static class Permissions
{
    public const string ClaimType = "permission";
    public const string All = "finance.*";

    public const string SetupManage = "finance.setup.manage";
    public const string AccountsManage = "finance.accounts.manage";
    public const string PeriodsClose = "finance.periods.close";
    public const string PeriodsReopen = "finance.periods.reopen";
    public const string JournalsCreate = "finance.journals.create";
    public const string JournalsApprove = "finance.journals.approve";
    public const string JournalsReverse = "finance.journals.reverse";
    public const string PostingsSystem = "finance.postings.system";
    public const string LedgerView = "finance.ledger.view";
    public const string AuditView = "finance.audit.view";
    public const string TaxManage = "finance.tax.manage";
    public const string YearEndClose = "finance.yearend.close";

    /// <summary>Customers, sales invoices and credit notes, receipts and allocations.</summary>
    public const string ReceivablesManage = "finance.receivables.manage";

    /// <summary>Post a sales invoice that takes a customer over their credit limit.</summary>
    public const string ReceivablesCreditOverride = "finance.receivables.credit-override";

    /// <summary>Suppliers, and preparing bills, credit notes and payments.</summary>
    public const string PayablesManage = "finance.payables.manage";

    /// <summary>Approve and post supplier documents and payments, and supplier bank detail changes.</summary>
    public const string PayablesApprove = "finance.payables.approve";

    /// <summary>Bank accounts, transfers, cashbook entries, statement import and matching, M-Pesa review.</summary>
    public const string CashManage = "finance.cash.manage";

    /// <summary>Complete a bank reconciliation, which locks the matches up to its date.</summary>
    public const string CashReconcile = "finance.cash.reconcile";

    /// <summary>Upload, validate and commit data migration files: masters, open items and opening balances.</summary>
    public const string MigrationManage = "finance.migration.manage";

    /// <summary>Post period-end revaluation of foreign-currency balances.</summary>
    public const string RevaluationRun = "finance.revaluation.run";

    /// <summary>Attach supporting documents to records, and remove them (with a reason).</summary>
    public const string AttachmentsManage = "finance.attachments.manage";

    /// <summary>Set up cost centres, departments and projects, and which accounts require them.</summary>
    public const string DimensionsManage = "finance.dimensions.manage";

    /// <summary>Prepare budgets and forecasts, and submit them for approval.</summary>
    public const string BudgetsManage = "finance.budgets.manage";

    /// <summary>Approve or return a submitted budget or forecast. Not the person who prepared or submitted it.</summary>
    public const string BudgetsApprove = "finance.budgets.approve";

    /// <summary>Asset categories and the register: capitalise, depreciate, revalue, impair, transfer and dispose.</summary>
    public const string AssetsManage = "finance.assets.manage";

    /// <summary>Make and submit one's own expense claims. Claimants see only their own claims.</summary>
    public const string ClaimsSubmit = "finance.claims.submit";

    /// <summary>First-level (manager) approval of expense claims, and returning or rejecting them.</summary>
    public const string ClaimsApprove = "finance.claims.approve";

    /// <summary>Finance review: approve and post expense claims, record reimbursement, claim settings.</summary>
    public const string ClaimsFinance = "finance.claims.finance";

    /// <summary>The integration inbox: review, retry and ignore events from other systems, and map their account keys.</summary>
    public const string IntegrationManage = Infrastructure.Services.Integration.IntegrationInboxService.AudiencePermission;

    /// <summary>Intercompany accounts and transactions, posted to both companies at once.</summary>
    public const string IntercompanyManage = "finance.intercompany.manage";

    /// <summary>Consolidation groups and group-level adjustments. Viewing a consolidation needs only LedgerView.</summary>
    public const string ConsolidationManage = "finance.consolidation.manage";

    /// <summary>Overhead allocation rules, and running them (which posts journals). Kept apart from journal entry on purpose.</summary>
    public const string AllocationsManage = "finance.allocations.manage";

    /// <summary>
    /// Data subject requests: export what is held about a customer, supplier or user, and erase or anonymise a party.
    /// For the data protection officer; held by few people.
    /// </summary>
    public const string PrivacyManage = "finance.privacy.manage";

    public static readonly IReadOnlyList<string> Every =
    [
        SetupManage, AccountsManage, PeriodsClose, PeriodsReopen, JournalsCreate,
        JournalsApprove, JournalsReverse, PostingsSystem, LedgerView, AuditView, TaxManage, YearEndClose,
        ReceivablesManage, ReceivablesCreditOverride, PayablesManage, PayablesApprove, CashManage, CashReconcile,
        MigrationManage, RevaluationRun, AttachmentsManage, DimensionsManage, BudgetsManage, BudgetsApprove,
        AssetsManage, ClaimsSubmit, ClaimsApprove, ClaimsFinance, IntegrationManage, IntercompanyManage, ConsolidationManage,
        AllocationsManage, PrivacyManage,
    ];

    public static bool Has(System.Security.Claims.ClaimsPrincipal user, string permission) =>
        user.HasClaim(ClaimType, permission) || user.HasClaim(ClaimType, All);
}
