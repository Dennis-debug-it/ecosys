using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Reporting;
using Ecosys.Finance.Infrastructure.Services;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Ecosys.Finance.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddFinanceInfrastructure(this IServiceCollection services, string connectionString)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddDbContext<FinanceDbContext>((provider, options) =>
        {
            ConfigureDbContext(options, connectionString);
            options.AddInterceptors(new TenantConnectionInterceptor(provider.GetRequiredService<ICurrentUser>()));
        });

        services.AddScoped<TenantScope>();
        services.AddScoped<CompanyContext>();
        services.AddScoped<SetupService>();
        services.AddScoped<AccountService>();
        services.AddScoped<TaxService>();
        services.AddScoped<PeriodService>();
        services.AddScoped<JournalLineResolver>();
        services.AddScoped<JournalService>();
        services.AddScoped<Services.Ledger.JournalSourceLocator>();
        services.AddScoped<DocumentNumbering>();
        services.AddScoped<ApprovalPolicy>();
        services.AddScoped<PostingEngine>();
        services.AddScoped<LedgerReports>();
        services.AddScoped<FinancialStatements>();
        services.AddScoped<YearEndService>();
        services.AddScoped<Services.Trade.PartyService>();
        services.AddScoped<Services.Trade.AllocationService>();
        services.AddScoped<Services.Trade.TradeDocumentService>();
        services.AddScoped<Services.Trade.SettlementService>();
        services.AddScoped<Services.Trade.SupplierStatementService>();
        services.AddScoped<TradeReports>();
        services.AddScoped<TaxReports>();
        services.AddScoped<TaxFiling>();
        services.AddScoped<Services.Tax.VatSettlementService>();
        services.AddScoped<Services.Banking.BankAccountService>();
        services.AddScoped<Services.Banking.CashService>();
        services.AddScoped<Services.Banking.StatementService>();
        services.AddScoped<Services.Banking.BankReconciliationService>();
        services.AddScoped<Services.Banking.BankOpeningService>();
        services.AddScoped<Services.Banking.MpesaService>();
        services.TryAddSingleton<Services.Etims.IEtimsClient, Services.Etims.StubEtimsClient>();
        services.AddScoped<Services.Etims.EtimsService>();
        services.AddScoped<Services.Migration.ImportService>();
        services.AddScoped<Services.Ledger.RecurringJournalService>();
        services.AddScoped<Services.Scheduling.IScheduledJob>(sp => sp.GetRequiredService<Services.Ledger.RecurringJournalService>());
        services.AddScoped<Services.Ledger.RevaluationService>();
        services.AddScoped<Services.Messaging.Notifier>();
        services.TryAddSingleton<Services.Messaging.IEmailSender, Services.Messaging.LogEmailSender>();
        services.AddScoped<Services.Messaging.EmailService>();
        services.AddScoped<Services.Scheduling.IScheduledJob>(sp => sp.GetRequiredService<Services.Messaging.EmailService>());
        services.AddScoped<Services.Trade.RecurringInvoiceService>();
        services.AddScoped<Services.Scheduling.IScheduledJob>(sp => sp.GetRequiredService<Services.Trade.RecurringInvoiceService>());
        services.AddScoped<Exports.ReportExporter>();
        services.AddScoped<Services.Planning.DimensionService>();
        services.AddScoped<Services.Planning.AllocationService>();
        services.AddScoped<Services.Planning.BudgetService>();
        services.AddScoped<PlanningReports>();
        services.AddScoped<CommitmentReports>();
        services.AddScoped<CostingReports>();
        services.AddScoped<VarianceExplainer>();
        services.AddScoped<Services.Insights.CategorisationService>();
        services.AddScoped<Services.Insights.VarianceCommentService>();
        services.AddScoped<Services.Privacy.PrivacyService>();
        services.AddScoped<Services.Insights.AssistantService>();
        services.AddHttpClient(Services.Insights.AssistantOptions.HttpClientName, c => c.Timeout = TimeSpan.FromMinutes(5));
        services.AddScoped<Services.Assets.FixedAssetService>();
        services.AddScoped<FixedAssetReports>();
        services.AddScoped<Services.Claims.ExpenseClaimService>();
        services.AddScoped<Services.Integration.IntegrationAdapters>();
        services.AddScoped<Services.Integration.IntegrationInboxService>();
        services.AddScoped<Services.Scheduling.IScheduledJob>(sp => sp.GetRequiredService<Services.Integration.IntegrationInboxService>());
        services.AddScoped<Services.Group.IntercompanyService>();
        services.AddScoped<Services.Group.ConsolidationService>();
        services.AddScoped<Reporting.FinancialIntelligence>();
        services.AddScoped<Exports.DocumentPdfs>();
        services.AddScoped<Services.Messaging.IEmailAttachmentRenderer, Exports.InvoiceAttachmentRenderer>();
        services.AddScoped<Services.Messaging.IEmailAttachmentRenderer, Exports.StatementAttachmentRenderer>();
        services.TryAddScoped<Services.Documents.IFileStore, Services.Documents.DatabaseFileStore>();
        services.AddScoped<Services.Documents.AttachmentService>();
        services.AddScoped<Services.Trade.ReminderService>();
        services.AddScoped<Services.Scheduling.IScheduledJob>(sp => sp.GetRequiredService<Services.Trade.ReminderService>());
        services.AddScoped<Services.Documents.AttachmentRetentionJob>();
        services.AddScoped<Services.Scheduling.IScheduledJob>(sp => sp.GetRequiredService<Services.Documents.AttachmentRetentionJob>());
        return services;
    }

    public static void ConfigureDbContext(DbContextOptionsBuilder options, string connectionString) =>
        options
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history"))
            .UseSnakeCaseNamingConvention()
            // Every entity carries the same tenant filter, so required relationships cannot cross it.
            .ConfigureWarnings(w => w.Ignore(CoreEventId.PossibleIncorrectRequiredNavigationWithQueryFilterInteractionWarning));
}
