using Ecosys.Finance.Domain.Audit;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Domain.Periods;
using Ecosys.Finance.Domain.Setup;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ecosys.Finance.Infrastructure.Persistence.Configurations;

internal sealed class AccountConfiguration : IEntityTypeConfiguration<Account>
{
    public void Configure(EntityTypeBuilder<Account> b)
    {
        b.Property(x => x.Code).HasMaxLength(30);
        b.Property(x => x.Name).HasMaxLength(200);
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Category).HasConversion<string>().HasMaxLength(40);
        b.Property(x => x.CostType).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsFixedLength();
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.Code }).IsUnique();
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Account>().WithMany().HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Currency>().WithMany().HasForeignKey(x => x.CurrencyCode).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class FiscalYearConfiguration : IEntityTypeConfiguration<FiscalYear>
{
    public void Configure(EntityTypeBuilder<FiscalYear> b)
    {
        b.Property(x => x.Name).HasMaxLength(30);
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.Name }).IsUnique();
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Periods).WithOne().HasForeignKey(x => x.FiscalYearId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.ClosingJournalId).OnDelete(DeleteBehavior.Restrict);
        b.Navigation(x => x.Periods).HasField("_periods").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class AccountingPeriodConfiguration : IEntityTypeConfiguration<AccountingPeriod>
{
    public void Configure(EntityTypeBuilder<AccountingPeriod> b)
    {
        b.Property(x => x.Name).HasMaxLength(40);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.ClosedSubledgers).HasConversion<int>();
        b.Property(x => x.Version).IsRowVersion();
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.StartDate, x.EndDate });
        b.HasIndex(x => new { x.FiscalYearId, x.Number }).IsUnique();
    }
}

internal sealed class PeriodStatusChangeConfiguration : IEntityTypeConfiguration<PeriodStatusChange>
{
    public void Configure(EntityTypeBuilder<PeriodStatusChange> b)
    {
        b.Property(x => x.FromStatus).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.ToStatus).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Subledger).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Reason).HasMaxLength(500);
        b.Property(x => x.ChangedBy).HasMaxLength(100);
        b.HasIndex(x => new { x.TenantId, x.PeriodId });
        b.HasOne<AccountingPeriod>().WithMany().HasForeignKey(x => x.PeriodId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class NumberSeriesConfiguration : IEntityTypeConfiguration<NumberSeries>
{
    public void Configure(EntityTypeBuilder<NumberSeries> b)
    {
        b.Property(x => x.Code).HasMaxLength(10);
        b.Property(x => x.Prefix).HasMaxLength(40);
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.FiscalYearId, x.Code }).IsUnique();
        b.HasOne<FiscalYear>().WithMany().HasForeignKey(x => x.FiscalYearId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class JournalEntryConfiguration : IEntityTypeConfiguration<JournalEntry>
{
    public void Configure(EntityTypeBuilder<JournalEntry> b)
    {
        b.Property(x => x.Number).HasMaxLength(40);
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Description).HasMaxLength(500);
        b.Property(x => x.Reference).HasMaxLength(100);
        b.Property(x => x.SourceSystem).HasMaxLength(50);
        b.Property(x => x.SourceReference).HasMaxLength(100);
        b.Property(x => x.IdempotencyKey).HasMaxLength(200);
        b.Property(x => x.RequestHash).HasMaxLength(64);
        b.Property(x => x.ReversalReason).HasMaxLength(500);
        b.Property(x => x.CreatedBy).HasMaxLength(100);
        b.Property(x => x.SubmittedBy).HasMaxLength(100);
        b.Property(x => x.PostedBy).HasMaxLength(100);
        b.Property(x => x.Version).IsRowVersion();
        b.Ignore(x => x.Balance);
        b.ToTable(t => t.HasCheckConstraint("ck_journal_entries_posted_complete",
            "status <> 'Posted' OR (number IS NOT NULL AND period_id IS NOT NULL AND posted_by IS NOT NULL AND posted_at IS NOT NULL)"));

        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.Number }).IsUnique().HasFilter("number IS NOT NULL");
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.IdempotencyKey }).IsUnique().HasFilter("idempotency_key IS NOT NULL")
            .HasDatabaseName(IndexNames.JournalIdempotencyKey);
        b.HasIndex(x => x.ReversesJournalId).IsUnique().HasFilter("reverses_journal_id IS NOT NULL")
            .HasDatabaseName(IndexNames.JournalReversal);
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.Status, x.EntryDate });
        b.HasIndex(x => new { x.TenantId, x.SourceSystem, x.SourceReference });

        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<AccountingPeriod>().WithMany().HasForeignKey(x => x.PeriodId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.ReversesJournalId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.JournalEntryId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Lines).HasField("_lines").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class JournalLineConfiguration : IEntityTypeConfiguration<JournalLine>
{
    public void Configure(EntityTypeBuilder<JournalLine> b)
    {
        b.Property(x => x.Description).HasMaxLength(500);
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsFixedLength();
        b.Property(x => x.ExchangeRate).HasPrecision(Money.RatePrecision, Money.RateScale);
        b.Property(x => x.Debit).HasPrecision(Money.StoragePrecision, Money.StorageScale);
        b.Property(x => x.Credit).HasPrecision(Money.StoragePrecision, Money.StorageScale);
        b.Property(x => x.BaseDebit).HasPrecision(Money.StoragePrecision, Money.StorageScale);
        b.Property(x => x.BaseCredit).HasPrecision(Money.StoragePrecision, Money.StorageScale);
        b.HasIndex(x => new { x.JournalEntryId, x.LineNumber }).IsUnique();
        // Reports read one company's lines for a date range; the included columns let totals come from the index alone.
        // Reports total one company's posted lines over a date range from this index alone, without the table or journals.
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.EntryDate })
            .IncludeProperties(x => new { x.AccountId, x.JournalEntryId, x.BaseDebit, x.BaseCredit, x.IsClosing })
            .HasFilter("is_posted")
            .HasDatabaseName("ix_journal_lines_posted_by_company_date");
        // An account's ledger and opening balance, by date.
        b.HasIndex(x => new { x.TenantId, x.AccountId, x.EntryDate });
        b.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Currency>().WithMany().HasForeignKey(x => x.CurrencyCode).OnDelete(DeleteBehavior.Restrict);

        // Each line has exactly one non-negative side. A base-only (revaluation) line has no transaction amount.
        b.ToTable(t => t.HasCheckConstraint("ck_journal_lines_one_side",
            "debit >= 0 AND credit >= 0 AND base_debit >= 0 AND base_credit >= 0 AND ("
            + "(NOT is_base_only AND ((debit > 0 AND credit = 0 AND base_debit > 0 AND base_credit = 0) OR (credit > 0 AND debit = 0 AND base_credit > 0 AND base_debit = 0)))"
            + " OR (is_base_only AND debit = 0 AND credit = 0 AND ((base_debit > 0 AND base_credit = 0) OR (base_credit > 0 AND base_debit = 0))))"));
    }
}

internal sealed class AuditEntryConfiguration : IEntityTypeConfiguration<AuditEntry>
{
    public void Configure(EntityTypeBuilder<AuditEntry> b)
    {
        b.Property(x => x.EntityType).HasMaxLength(100);
        b.Property(x => x.EntityId).HasMaxLength(200);
        b.Property(x => x.Action).HasMaxLength(20);
        b.Property(x => x.Changes).HasColumnType("jsonb");
        b.Property(x => x.UserId).HasMaxLength(100);
        b.HasIndex(x => new { x.TenantId, x.EntityType, x.EntityId });
        b.HasIndex(x => new { x.TenantId, x.OccurredAt });
    }
}

public static class IndexNames
{
    public const string JournalIdempotencyKey = "ux_journal_entries_idempotency_key";
    public const string JournalReversal = "ux_journal_entries_reverses_journal_id";
}
