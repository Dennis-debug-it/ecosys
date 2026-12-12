using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Domain.Setup;
using Ecosys.Finance.Domain.Tax;
using Ecosys.Finance.Domain.Trade;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ecosys.Finance.Infrastructure.Persistence.Configurations;

internal static class TradeColumns
{
    public static void Amount<T>(this EntityTypeBuilder<T> b, params System.Linq.Expressions.Expression<Func<T, decimal>>[] properties) where T : class
    {
        foreach (var p in properties) b.Property(p).HasPrecision(19, 4);
    }

    public static void Rate<T>(this EntityTypeBuilder<T> b, System.Linq.Expressions.Expression<Func<T, decimal>> property) where T : class =>
        b.Property(property).HasPrecision(18, 8);
}

internal sealed class PartyConfiguration : IEntityTypeConfiguration<Party>
{
    public void Configure(EntityTypeBuilder<Party> b)
    {
        b.ToTable("parties");
        b.Property(x => x.Ledger).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Code).HasMaxLength(30);
        b.Property(x => x.Name).HasMaxLength(200);
        b.Property(x => x.TaxPin).HasMaxLength(20);
        b.Property(x => x.Email).HasMaxLength(200);
        b.Property(x => x.Phone).HasMaxLength(30);
        b.Property(x => x.Address).HasMaxLength(500);
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsFixedLength();
        b.Property(x => x.CreditLimit).HasPrecision(19, 4);
        b.Property(x => x.BankName).HasMaxLength(100);
        b.Property(x => x.BankAccountName).HasMaxLength(200);
        b.Property(x => x.BankAccountNumber).HasMaxLength(50);
        b.Property(x => x.BankBranchCode).HasMaxLength(20);
        b.Property(x => x.ExternalSystem).HasMaxLength(50);
        b.Property(x => x.ExternalId).HasMaxLength(100);
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.Ledger, x.Code }).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.Ledger, x.ExternalSystem, x.ExternalId }).IsUnique()
            .HasFilter("external_system IS NOT NULL");
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Currency>().WithMany().HasForeignKey(x => x.CurrencyCode).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Account>().WithMany().HasForeignKey(x => x.ControlAccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<TaxCode>().WithMany().HasForeignKey(x => x.WithholdingVatTaxCodeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<TaxCode>().WithMany().HasForeignKey(x => x.WithholdingIncomeTaxCodeId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class BankDetailChangeConfiguration : IEntityTypeConfiguration<BankDetailChange>
{
    public void Configure(EntityTypeBuilder<BankDetailChange> b)
    {
        b.Property(x => x.BankName).HasMaxLength(100);
        b.Property(x => x.BankAccountName).HasMaxLength(200);
        b.Property(x => x.BankAccountNumber).HasMaxLength(50);
        b.Property(x => x.BankBranchCode).HasMaxLength(20);
        b.Property(x => x.RequestedBy).HasMaxLength(100);
        b.Property(x => x.ApprovedBy).HasMaxLength(100);
        b.HasIndex(x => new { x.TenantId, x.PartyId });
        b.HasOne<Party>().WithMany().HasForeignKey(x => x.PartyId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class TradeDocumentConfiguration : IEntityTypeConfiguration<TradeDocument>
{
    public void Configure(EntityTypeBuilder<TradeDocument> b)
    {
        b.Property(x => x.Ledger).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Number).HasMaxLength(40);
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsFixedLength();
        b.Rate(x => x.ExchangeRate);
        b.Property(x => x.Reference).HasMaxLength(100);
        b.Property(x => x.Description).HasMaxLength(500);
        b.Amount(x => x.NetAmount, x => x.TaxAmount, x => x.Total, x => x.BaseTotal, x => x.AllocatedAmount, x => x.AllocatedBase);
        b.HasOne<Domain.Migration.ImportBatch>().WithMany().HasForeignKey(x => x.ImportBatchId).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.CreatedBy).HasMaxLength(100);
        b.Property(x => x.SubmittedBy).HasMaxLength(100);
        b.Property(x => x.PostedBy).HasMaxLength(100);
        b.Property(x => x.VoidedBy).HasMaxLength(100);
        b.Property(x => x.VoidReason).HasMaxLength(500);
        b.Property(x => x.EtimsStatus).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.EtimsReceiptNumber).HasMaxLength(100);
        b.Property(x => x.EtimsSignature).HasMaxLength(500);
        b.Property(x => x.Version).IsRowVersion();
        b.Ignore(x => x.Outstanding);
        b.ToTable(t =>
        {
            t.HasCheckConstraint("ck_trade_documents_allocation",
                "allocated_amount >= 0 AND allocated_amount <= total");
            t.HasCheckConstraint("ck_trade_documents_posted_complete",
                "status NOT IN ('Posted', 'Voided') OR (number IS NOT NULL AND journal_id IS NOT NULL AND control_account_id IS NOT NULL)");
        });

        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.Number }).IsUnique().HasFilter("number IS NOT NULL");
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.Ledger, x.PartyId, x.Status });
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.Ledger, x.Status, x.DueDate });
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Party>().WithMany().HasForeignKey(x => x.PartyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Currency>().WithMany().HasForeignKey(x => x.CurrencyCode).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<TradeDocument>().WithMany().HasForeignKey(x => x.OriginalDocumentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.JournalId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Account>().WithMany().HasForeignKey(x => x.ControlAccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Lines).HasField("_lines").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class TradeDocumentLineConfiguration : IEntityTypeConfiguration<TradeDocumentLine>
{
    public void Configure(EntityTypeBuilder<TradeDocumentLine> b)
    {
        b.Property(x => x.Description).HasMaxLength(500);
        b.Amount(x => x.Quantity, x => x.UnitPrice, x => x.NetAmount, x => x.TaxAmount);
        b.Property(x => x.DiscountPercent).HasPrecision(9, 4);
        b.Ignore(x => x.LineTotal);
        b.HasIndex(x => new { x.DocumentId, x.LineNumber }).IsUnique();
        b.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<TaxCode>().WithMany().HasForeignKey(x => x.TaxCodeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<TaxCode>().WithMany().HasForeignKey(x => x.WithholdingTaxCodeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class SettlementConfiguration : IEntityTypeConfiguration<Settlement>
{
    public void Configure(EntityTypeBuilder<Settlement> b)
    {
        b.Property(x => x.Ledger).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Method).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Number).HasMaxLength(40);
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsFixedLength();
        b.Rate(x => x.ExchangeRate);
        b.Property(x => x.Reference).HasMaxLength(100);
        b.Property(x => x.Description).HasMaxLength(500);
        b.Amount(x => x.CashAmount, x => x.WithholdingAmount, x => x.BaseTotal, x => x.AllocatedAmount, x => x.AllocatedBase);
        b.Property(x => x.CreatedBy).HasMaxLength(100);
        b.Property(x => x.SubmittedBy).HasMaxLength(100);
        b.Property(x => x.PostedBy).HasMaxLength(100);
        b.Property(x => x.VoidedBy).HasMaxLength(100);
        b.Property(x => x.VoidReason).HasMaxLength(500);
        b.Property(x => x.Version).IsRowVersion();
        b.Ignore(x => x.Total);
        b.Ignore(x => x.Unallocated);
        b.ToTable("settlements", t =>
        {
            t.HasCheckConstraint("ck_settlements_allocation",
                "allocated_amount >= 0 AND allocated_amount <= cash_amount + withholding_amount");
            t.HasCheckConstraint("ck_settlements_posted_complete",
                "status NOT IN ('Posted', 'Voided') OR (number IS NOT NULL AND journal_id IS NOT NULL AND control_account_id IS NOT NULL)");
        });

        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.Number }).IsUnique().HasFilter("number IS NOT NULL");
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.Ledger, x.PartyId, x.Status });
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Party>().WithMany().HasForeignKey(x => x.PartyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Currency>().WithMany().HasForeignKey(x => x.CurrencyCode).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Account>().WithMany().HasForeignKey(x => x.BankAccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Account>().WithMany().HasForeignKey(x => x.ControlAccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.JournalId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Withholdings).WithOne().HasForeignKey(x => x.SettlementId).OnDelete(DeleteBehavior.Cascade);
        b.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.SettlementId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Withholdings).HasField("_withholdings").UsePropertyAccessMode(PropertyAccessMode.Field);
        b.Navigation(x => x.Lines).HasField("_lines").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class SettlementWithholdingConfiguration : IEntityTypeConfiguration<SettlementWithholding>
{
    public void Configure(EntityTypeBuilder<SettlementWithholding> b)
    {
        b.Amount(x => x.Amount);
        b.Property(x => x.CertificateNumber).HasMaxLength(50);
        b.HasIndex(x => new { x.SettlementId, x.TaxCodeId }).IsUnique();
        b.HasOne<TaxCode>().WithMany().HasForeignKey(x => x.TaxCodeId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class SettlementLineConfiguration : IEntityTypeConfiguration<SettlementLine>
{
    public void Configure(EntityTypeBuilder<SettlementLine> b)
    {
        b.Amount(x => x.Amount);
        b.HasIndex(x => new { x.SettlementId, x.LineNumber }).IsUnique();
        b.HasOne<TradeDocument>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AllocationConfiguration : IEntityTypeConfiguration<Allocation>
{
    public void Configure(EntityTypeBuilder<Allocation> b)
    {
        b.Property(x => x.Ledger).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.SourceType).HasConversion<string>().HasMaxLength(20);
        b.Amount(x => x.Amount, x => x.TargetBase, x => x.SourceBase, x => x.ExchangeDifference);
        b.Property(x => x.CreatedBy).HasMaxLength(100);
        b.Property(x => x.ReversedBy).HasMaxLength(100);
        b.Ignore(x => x.IsReversed);
        b.ToTable(t => t.HasCheckConstraint("ck_allocations_positive", "amount > 0"));
        b.HasIndex(x => new { x.TenantId, x.TargetDocumentId });
        b.HasIndex(x => new { x.TenantId, x.SourceId });
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.Ledger, x.PartyId });
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Party>().WithMany().HasForeignKey(x => x.PartyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<TradeDocument>().WithMany().HasForeignKey(x => x.TargetDocumentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.ExchangeJournalId).OnDelete(DeleteBehavior.Restrict);
    }
}
