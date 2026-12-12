using System.Linq.Expressions;
using System.Text.Json;
using Ecosys.Finance.Domain.Audit;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Domain.Periods;
using Ecosys.Finance.Domain.Setup;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Ecosys.Finance.Infrastructure.Persistence;

public sealed class FinanceDbContext(DbContextOptions<FinanceDbContext> options, ICurrentUser currentUser, TimeProvider clock)
    : DbContext(options)
{
    /// <summary>Read by the global query filters; EF Core re-evaluates it for each query.</summary>
    public Guid CurrentTenantId => currentUser.TenantId;

    public DbSet<Currency> Currencies => Set<Currency>();
    public DbSet<Company> Companies => Set<Company>();
    public DbSet<Branch> Branches => Set<Branch>();
    public DbSet<ExchangeRate> ExchangeRates => Set<ExchangeRate>();
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<FiscalYear> FiscalYears => Set<FiscalYear>();
    public DbSet<AccountingPeriod> AccountingPeriods => Set<AccountingPeriod>();
    public DbSet<PeriodStatusChange> PeriodStatusChanges => Set<PeriodStatusChange>();
    public DbSet<NumberSeries> NumberSeries => Set<NumberSeries>();
    public DbSet<JournalEntry> JournalEntries => Set<JournalEntry>();
    public DbSet<JournalLine> JournalLines => Set<JournalLine>();
    public DbSet<RecurringJournal> RecurringJournals => Set<RecurringJournal>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<Domain.Tax.TaxCode> TaxCodes => Set<Domain.Tax.TaxCode>();
    public DbSet<Domain.Tax.VatSettlement> VatSettlements => Set<Domain.Tax.VatSettlement>();
    public DbSet<Domain.Tax.TaxRate> TaxRates => Set<Domain.Tax.TaxRate>();
    public DbSet<Domain.Approvals.ApprovalLimit> ApprovalLimits => Set<Domain.Approvals.ApprovalLimit>();
    public DbSet<Domain.Trade.Party> Parties => Set<Domain.Trade.Party>();
    public DbSet<Domain.Trade.BankDetailChange> BankDetailChanges => Set<Domain.Trade.BankDetailChange>();
    public DbSet<Domain.Trade.TradeDocument> TradeDocuments => Set<Domain.Trade.TradeDocument>();
    public DbSet<Domain.Trade.TradeDocumentLine> TradeDocumentLines => Set<Domain.Trade.TradeDocumentLine>();
    public DbSet<Domain.Trade.Settlement> Settlements => Set<Domain.Trade.Settlement>();
    public DbSet<Domain.Trade.SettlementWithholding> SettlementWithholdings => Set<Domain.Trade.SettlementWithholding>();
    public DbSet<Domain.Trade.SettlementLine> SettlementLines => Set<Domain.Trade.SettlementLine>();
    public DbSet<Domain.Trade.Allocation> Allocations => Set<Domain.Trade.Allocation>();
    public DbSet<Domain.Banking.BankAccount> BankAccounts => Set<Domain.Banking.BankAccount>();
    public DbSet<Domain.Banking.BankTransfer> BankTransfers => Set<Domain.Banking.BankTransfer>();
    public DbSet<Domain.Banking.CashbookEntry> CashbookEntries => Set<Domain.Banking.CashbookEntry>();
    public DbSet<Domain.Banking.CashbookLine> CashbookLines => Set<Domain.Banking.CashbookLine>();
    public DbSet<Domain.Banking.BankStatementImport> BankStatementImports => Set<Domain.Banking.BankStatementImport>();
    public DbSet<Domain.Banking.BankStatementLine> BankStatementLines => Set<Domain.Banking.BankStatementLine>();
    public DbSet<Domain.Banking.BankReconciliation> BankReconciliations => Set<Domain.Banking.BankReconciliation>();
    public DbSet<Domain.Banking.BankOpeningPosition> BankOpeningPositions => Set<Domain.Banking.BankOpeningPosition>();
    public DbSet<Domain.Banking.BankOpeningItem> BankOpeningItems => Set<Domain.Banking.BankOpeningItem>();

    /// <summary>Not tenant-owned: looked up by callback secret to find the tenant. Always filter by tenant when listing.</summary>
    public DbSet<Domain.Banking.MpesaEndpoint> MpesaEndpoints => Set<Domain.Banking.MpesaEndpoint>();

    public DbSet<Domain.Banking.MpesaTransaction> MpesaTransactions => Set<Domain.Banking.MpesaTransaction>();
    public DbSet<Domain.Tax.EtimsSettings> EtimsSettings => Set<Domain.Tax.EtimsSettings>();
    public DbSet<Domain.Tax.EtimsSubmission> EtimsSubmissions => Set<Domain.Tax.EtimsSubmission>();

    /// <summary>Not tenant-owned: tells background jobs which tenants to visit.</summary>
    public DbSet<JobTenant> JobTenants => Set<JobTenant>();

    // Messaging and schedules
    public DbSet<Domain.Messaging.EmailMessage> EmailMessages => Set<Domain.Messaging.EmailMessage>();
    public DbSet<Domain.Messaging.Notification> Notifications => Set<Domain.Messaging.Notification>();
    public DbSet<Domain.Messaging.NotificationRead> NotificationReads => Set<Domain.Messaging.NotificationRead>();
    public DbSet<Domain.Trade.RecurringInvoice> RecurringInvoices => Set<Domain.Trade.RecurringInvoice>();
    public DbSet<Domain.Trade.RecurringInvoiceRun> RecurringInvoiceRuns => Set<Domain.Trade.RecurringInvoiceRun>();
    public DbSet<Domain.Trade.ReminderSettings> ReminderSettings => Set<Domain.Trade.ReminderSettings>();
    public DbSet<Domain.Trade.ReminderLog> ReminderLogs => Set<Domain.Trade.ReminderLog>();

    public DbSet<Domain.Approvals.ApprovalDelegation> ApprovalDelegations => Set<Domain.Approvals.ApprovalDelegation>();
    public DbSet<Domain.Approvals.DelegatedApproval> DelegatedApprovals => Set<Domain.Approvals.DelegatedApproval>();

    // Dimensions, budgets and forecasts
    public DbSet<Domain.Dimensions.Dimension> Dimensions => Set<Domain.Dimensions.Dimension>();
    public DbSet<Domain.Dimensions.DimensionRule> DimensionRules => Set<Domain.Dimensions.DimensionRule>();
    public DbSet<Domain.Dimensions.AllocationRule> AllocationRules => Set<Domain.Dimensions.AllocationRule>();
    public DbSet<Domain.Dimensions.AllocationRun> AllocationRuns => Set<Domain.Dimensions.AllocationRun>();
    public DbSet<Domain.Budgets.Budget> Budgets => Set<Domain.Budgets.Budget>();
    public DbSet<Domain.Budgets.VarianceComment> VarianceComments => Set<Domain.Budgets.VarianceComment>();
    public DbSet<Domain.Privacy.PrivacyRequest> PrivacyRequests => Set<Domain.Privacy.PrivacyRequest>();
    public DbSet<Domain.Assets.AssetCategory> AssetCategories => Set<Domain.Assets.AssetCategory>();
    public DbSet<Domain.Assets.FixedAsset> FixedAssets => Set<Domain.Assets.FixedAsset>();
    public DbSet<Domain.Assets.AssetEvent> AssetEvents => Set<Domain.Assets.AssetEvent>();
    public DbSet<Domain.Assets.AssetMaintenance> AssetMaintenance => Set<Domain.Assets.AssetMaintenance>();
    public DbSet<Domain.Commitments.Commitment> Commitments => Set<Domain.Commitments.Commitment>();
    public DbSet<Domain.Commitments.CommitmentConsumption> CommitmentConsumptions => Set<Domain.Commitments.CommitmentConsumption>();
    public DbSet<Domain.Claims.ExpenseClaim> ExpenseClaims => Set<Domain.Claims.ExpenseClaim>();
    public DbSet<Domain.Claims.ExpenseClaimSettings> ExpenseClaimSettings => Set<Domain.Claims.ExpenseClaimSettings>();
    public DbSet<Domain.Integration.IntegrationEvent> IntegrationEvents => Set<Domain.Integration.IntegrationEvent>();
    public DbSet<Domain.Integration.IntegrationAccountMap> IntegrationAccountMaps => Set<Domain.Integration.IntegrationAccountMap>();
    public DbSet<Domain.Group.IntercompanyAccount> IntercompanyAccounts => Set<Domain.Group.IntercompanyAccount>();
    public DbSet<Domain.Group.IntercompanyTransaction> IntercompanyTransactions => Set<Domain.Group.IntercompanyTransaction>();
    public DbSet<Domain.Group.ConsolidationGroup> ConsolidationGroups => Set<Domain.Group.ConsolidationGroup>();
    public DbSet<Domain.Group.ConsolidationAdjustment> ConsolidationAdjustments => Set<Domain.Group.ConsolidationAdjustment>();

    // Attachments
    public DbSet<Domain.Documents.Attachment> Attachments => Set<Domain.Documents.Attachment>();
    public DbSet<Domain.Documents.StoredFile> StoredFiles => Set<Domain.Documents.StoredFile>();

    // Data migration
    public DbSet<Domain.Migration.ImportBatch> ImportBatches => Set<Domain.Migration.ImportBatch>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(FinanceDbContext).Assembly);

        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            // Domain objects create their own ids. Telling EF so makes new children found through
            // a navigation (such as replaced journal lines) inserts rather than updates.
            if (entityType.FindProperty("Id") is { } id && id.ClrType == typeof(Guid))
                id.ValueGenerated = Microsoft.EntityFrameworkCore.Metadata.ValueGenerated.Never;

            if (!typeof(ITenantOwned).IsAssignableFrom(entityType.ClrType)) continue;

            // e => e.TenantId == this.CurrentTenantId
            var parameter = Expression.Parameter(entityType.ClrType, "e");
            var filter = Expression.Lambda(
                Expression.Equal(
                    Expression.Property(parameter, nameof(ITenantOwned.TenantId)),
                    Expression.Property(Expression.Constant(this), nameof(CurrentTenantId))),
                parameter);
            entityType.SetQueryFilter(filter);
        }
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess) =>
        throw new NotSupportedException("Use SaveChangesAsync.");

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        ChangeTracker.DetectChanges();
        StampTenantAndGuardImmutability();
        WriteAuditTrail();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void StampTenantAndGuardImmutability()
    {
        var tenantId = currentUser.TenantId;
        if (tenantId == Guid.Empty)
            throw new InvalidOperationException("No tenant in the current context; refusing to write.");

        foreach (var entry in ChangeTracker.Entries<ITenantOwned>())
        {
            switch (entry.State)
            {
                case EntityState.Added when entry.Entity.TenantId == Guid.Empty:
                    entry.Entity.TenantId = tenantId;
                    break;
                case EntityState.Added or EntityState.Modified or EntityState.Deleted when entry.Entity.TenantId != tenantId:
                    throw new InvalidOperationException("Attempt to write another tenant's data.");
            }
        }

        // Posted journals never change. The database enforces this too, with triggers.
        foreach (var entry in ChangeTracker.Entries<JournalEntry>())
        {
            if (entry.State is EntityState.Modified or EntityState.Deleted
                && entry.Property(e => e.Status).OriginalValue == JournalStatus.Posted)
                throw new ConflictException("posted_immutable", "A posted journal cannot be changed or deleted. Reverse it instead.");
        }

        foreach (var entry in ChangeTracker.Entries<AuditEntry>())
        {
            if (entry.State is EntityState.Modified or EntityState.Deleted)
                throw new InvalidOperationException("Audit entries are append-only.");
        }
    }

    private void WriteAuditTrail()
    {
        var now = clock.GetUtcNow();
        var entries = ChangeTracker.Entries()
            .Where(e => e.Entity is not AuditEntry and not Domain.Documents.StoredFile && e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToList();

        foreach (var entry in entries)
        {
            var changes = entry.Properties
                .Where(p => entry.State != EntityState.Modified || p.IsModified)
                .Where(p => p.Metadata.Name is not nameof(ITenantOwned.TenantId) and not "Version")
                .ToDictionary(
                    p => p.Metadata.Name,
                    p => entry.State switch
                    {
                        EntityState.Added => new AuditValue(null, Render(p.CurrentValue)),
                        EntityState.Deleted => new AuditValue(Render(p.OriginalValue), null),
                        _ => new AuditValue(Render(p.OriginalValue), Render(p.CurrentValue)),
                    });

            if (entry.State == EntityState.Modified && changes.Count == 0) continue;

            var audit = AuditEntry.Create(
                entry.Metadata.ClrType.Name,
                KeyOf(entry),
                entry.State.ToString(),
                JsonSerializer.Serialize(changes),
                currentUser.UserId,
                now);
            audit.TenantId = currentUser.TenantId;
            AuditEntries.Add(audit);
        }
    }

    private static string KeyOf(EntityEntry entry) =>
        string.Join(",", entry.Metadata.FindPrimaryKey()!.Properties.Select(p => entry.Property(p.Name).CurrentValue?.ToString()));

    private static string? Render(object? value) => value switch
    {
        null => null,
        IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };

    private sealed record AuditValue(string? Old, string? New);
}
