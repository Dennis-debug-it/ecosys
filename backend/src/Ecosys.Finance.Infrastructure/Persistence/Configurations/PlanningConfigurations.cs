using Ecosys.Finance.Domain.Banking;
using Ecosys.Finance.Domain.Budgets;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Dimensions;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Domain.Periods;
using Ecosys.Finance.Domain.Setup;
using Ecosys.Finance.Domain.Trade;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ecosys.Finance.Infrastructure.Persistence.Configurations;

internal sealed class DimensionConfiguration : IEntityTypeConfiguration<Dimension>
{
    public void Configure(EntityTypeBuilder<Dimension> b)
    {
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Code).HasMaxLength(20);
        b.Property(x => x.Name).HasMaxLength(200);
        b.Property(x => x.ManagerUserId).HasMaxLength(100);
        b.Property(x => x.ContractValue).HasPrecision(Money.StoragePrecision, Money.StorageScale);
        b.Property(x => x.ProjectStatus).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.ProjectKind).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.EstimatedTotalCost).HasPrecision(Money.StoragePrecision, Money.StorageScale);
        b.Property(x => x.Version).IsRowVersion();
        b.HasIndex(x => new { x.CompanyId, x.Type, x.Code }).IsUnique();
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Dimension>().WithMany().HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Party>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class DimensionRuleConfiguration : IEntityTypeConfiguration<DimensionRule>
{
    public void Configure(EntityTypeBuilder<DimensionRule> b)
    {
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
        b.HasIndex(x => new { x.CompanyId, x.AccountId, x.Type }).IsUnique();
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class VarianceCommentConfiguration : IEntityTypeConfiguration<VarianceComment>
{
    public void Configure(EntityTypeBuilder<VarianceComment> b)
    {
        b.Property(x => x.Text).HasMaxLength(VarianceComment.MaxLength);
        b.Property(x => x.Author).HasMaxLength(100);
        b.Property(x => x.Version).IsRowVersion();
        b.HasIndex(x => new { x.CompanyId, x.AccountId, x.From, x.To });
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Dimension>().WithMany().HasForeignKey(x => x.DimensionId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class BudgetConfiguration : IEntityTypeConfiguration<Budget>
{
    public void Configure(EntityTypeBuilder<Budget> b)
    {
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Name).HasMaxLength(200);
        b.Property(x => x.Notes).HasMaxLength(2000);
        b.Property(x => x.ReturnReason).HasMaxLength(500);
        b.Property(x => x.CreatedBy).HasMaxLength(100);
        b.Property(x => x.SubmittedBy).HasMaxLength(100);
        b.Property(x => x.ApprovedBy).HasMaxLength(100);
        b.Property(x => x.Lines).AsJson();
        b.Property(x => x.Version).IsRowVersion();
        b.HasIndex(x => new { x.CompanyId, x.FiscalYearId, x.Kind });
        // One approved version of a budget at a time.
        b.HasIndex(x => new { x.CompanyId, x.FiscalYearId, x.Kind, x.Name }).IsUnique().HasFilter("status = 'Approved'")
            .HasDatabaseName("ix_budgets_one_approved");
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<FiscalYear>().WithMany().HasForeignKey(x => x.FiscalYearId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Budget>().WithMany().HasForeignKey(x => x.RevisionOf).OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>Dimension columns on journal, trade document and cashbook lines.</summary>
internal static class DimensionColumns
{
    public static void Map<T>(EntityTypeBuilder<T> b) where T : class
    {
        b.HasOne<Dimension>().WithMany().HasForeignKey("CostCentreId").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Dimension>().WithMany().HasForeignKey("DepartmentId").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Dimension>().WithMany().HasForeignKey("ProjectId").OnDelete(DeleteBehavior.Restrict);
        b.Ignore("Dimensions");
    }
}

internal sealed class JournalLineDimensionsConfiguration : IEntityTypeConfiguration<JournalLine>
{
    public void Configure(EntityTypeBuilder<JournalLine> b)
    {
        DimensionColumns.Map(b);
        b.HasIndex(x => new { x.TenantId, x.ProjectId }).HasFilter("project_id IS NOT NULL");
        b.HasIndex(x => new { x.TenantId, x.CostCentreId }).HasFilter("cost_centre_id IS NOT NULL");
    }
}

internal sealed class TradeLineDimensionsConfiguration : IEntityTypeConfiguration<TradeDocumentLine>
{
    public void Configure(EntityTypeBuilder<TradeDocumentLine> b) => DimensionColumns.Map(b);
}

internal sealed class CashbookLineDimensionsConfiguration : IEntityTypeConfiguration<CashbookLine>
{
    public void Configure(EntityTypeBuilder<CashbookLine> b) => DimensionColumns.Map(b);
}

internal sealed class AllocationRuleConfiguration : IEntityTypeConfiguration<AllocationRule>
{
    public void Configure(EntityTypeBuilder<AllocationRule> b)
    {
        b.Property(x => x.Name).HasMaxLength(100);
        b.Property(x => x.Description).HasMaxLength(500);
        b.Property(x => x.TargetType).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Basis).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.SourceAccountIds).HasDefaultValueSql("'{}'");
        b.Property(x => x.Targets).AsJson();
        b.Property(x => x.CreatedBy).HasMaxLength(100);
        b.Property(x => x.Version).IsRowVersion();
        b.HasIndex(x => new { x.CompanyId, x.Name }).IsUnique();
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Dimension>().WithMany().HasForeignKey(x => x.SourceCostCentreId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AllocationRunConfiguration : IEntityTypeConfiguration<AllocationRun>
{
    public void Configure(EntityTypeBuilder<AllocationRun> b)
    {
        b.Property(x => x.Amount).HasPrecision(Money.StoragePrecision, Money.StorageScale);
        b.Property(x => x.RunBy).HasMaxLength(100);
        b.HasIndex(x => new { x.CompanyId, x.RuleId, x.To });
        b.HasIndex(x => x.JournalId).IsUnique();
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<AllocationRule>().WithMany().HasForeignKey(x => x.RuleId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.JournalId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.ReversalJournalId).OnDelete(DeleteBehavior.Restrict);
    }
}
