using Ecosys.Finance.Domain.Approvals;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Domain.Setup;
using Ecosys.Finance.Domain.Tax;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ecosys.Finance.Infrastructure.Persistence.Configurations;

internal sealed class TaxCodeConfiguration : IEntityTypeConfiguration<TaxCode>
{
    public void Configure(EntityTypeBuilder<TaxCode> b)
    {
        b.Property(x => x.Code).HasMaxLength(20);
        b.Property(x => x.Name).HasMaxLength(100);
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.VatTreatment).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.EtimsTaxType).HasMaxLength(5);
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.Code }).IsUnique();
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Account>().WithMany().HasForeignKey(x => x.SalesAccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Account>().WithMany().HasForeignKey(x => x.PurchaseAccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Rates).WithOne().HasForeignKey(x => x.TaxCodeId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Rates).HasField("_rates").UsePropertyAccessMode(PropertyAccessMode.Field).AutoInclude();
    }
}

internal sealed class TaxRateConfiguration : IEntityTypeConfiguration<TaxRate>
{
    public void Configure(EntityTypeBuilder<TaxRate> b)
    {
        b.Property(x => x.RatePercent).HasPrecision(9, 4);
        b.HasIndex(x => new { x.TaxCodeId, x.EffectiveFrom }).IsUnique();
    }
}

internal sealed class ApprovalLimitConfiguration : IEntityTypeConfiguration<ApprovalLimit>
{
    public void Configure(EntityTypeBuilder<ApprovalLimit> b)
    {
        b.Property(x => x.UserId).HasMaxLength(100);
        b.Property(x => x.Role).HasMaxLength(100);
        b.Property(x => x.DocumentType).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.MaxAmount).HasPrecision(19, 4);
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.DocumentType, x.UserId }).IsUnique().HasFilter("user_id IS NOT NULL");
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.DocumentType, x.Role }).IsUnique().HasFilter("role IS NOT NULL");
        b.ToTable(t => t.HasCheckConstraint("ck_approval_limits_user_or_role", "(user_id IS NULL) <> (role IS NULL)"));
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class EtimsSettingsConfiguration : IEntityTypeConfiguration<EtimsSettings>
{
    public void Configure(EntityTypeBuilder<EtimsSettings> b)
    {
        b.Property(x => x.BranchId).HasMaxLength(10);
        b.Property(x => x.DeviceSerial).HasMaxLength(50);
        b.HasIndex(x => new { x.TenantId, x.CompanyId }).IsUnique();
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class EtimsSubmissionConfiguration : IEntityTypeConfiguration<EtimsSubmission>
{
    public void Configure(EntityTypeBuilder<EtimsSubmission> b)
    {
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.RequestPayload).HasColumnType("jsonb");
        b.Property(x => x.ResponsePayload).HasColumnType("text");
        b.Property(x => x.LastError).HasMaxLength(1000);
        b.Property(x => x.ReceiptNumber).HasMaxLength(100);
        b.Property(x => x.Signature).HasMaxLength(500);
        b.Property(x => x.Version).IsRowVersion();
        b.Ignore(x => x.NeedsAttention);
        // One request per document, and one eTIMS number per company: never sent twice.
        b.HasIndex(x => new { x.TenantId, x.DocumentId }).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.InvoiceNumber }).IsUnique();
        b.HasIndex(x => new { x.Status, x.NextAttemptAt });
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Domain.Trade.TradeDocument>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class JobTenantConfiguration : IEntityTypeConfiguration<JobTenant>
{
    public void Configure(EntityTypeBuilder<JobTenant> b)
    {
        b.HasKey(x => new { x.Job, x.TenantId });
        b.Property(x => x.Job).HasMaxLength(30);
    }
}

internal sealed class VatSettlementConfiguration : IEntityTypeConfiguration<VatSettlement>
{
    public void Configure(EntityTypeBuilder<VatSettlement> b)
    {
        b.Property(x => x.OutputVat).HasPrecision(Money.StoragePrecision, Money.StorageScale);
        b.Property(x => x.InputVat).HasPrecision(Money.StoragePrecision, Money.StorageScale);
        b.Property(x => x.WithholdingVatCredits).HasPrecision(Money.StoragePrecision, Money.StorageScale);
        b.Property(x => x.NetVatPayable).HasPrecision(Money.StoragePrecision, Money.StorageScale);
        b.Property(x => x.SettledBy).HasMaxLength(100);
        b.Property(x => x.ReversalReason).HasMaxLength(500);
        b.Ignore(x => x.IsReversed);
        // Backstop for the service's overlap check: one live settlement starting on a date.
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.PeriodFrom }).IsUnique().HasFilter("reversal_journal_id IS NULL")
            .HasDatabaseName(IndexName);
        b.HasIndex(x => x.JournalId).IsUnique();
        b.ToTable(t => t.HasCheckConstraint("ck_vat_settlements_period", "period_from <= period_to AND date >= period_to"));
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Account>().WithMany().HasForeignKey(x => x.PayableAccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Domain.Journals.JournalEntry>().WithMany().HasForeignKey(x => x.JournalId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Domain.Journals.JournalEntry>().WithMany().HasForeignKey(x => x.ReversalJournalId).OnDelete(DeleteBehavior.Restrict);
    }

    public const string IndexName = "ux_vat_settlements_live_period";
}
