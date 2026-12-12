using Ecosys.Finance.Domain.Banking;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Domain.Setup;
using Ecosys.Finance.Domain.Tax;
using Ecosys.Finance.Domain.Trade;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ecosys.Finance.Infrastructure.Persistence.Configurations;

internal sealed class BankAccountConfiguration : IEntityTypeConfiguration<BankAccount>
{
    public void Configure(EntityTypeBuilder<BankAccount> b)
    {
        b.Property(x => x.Code).HasMaxLength(30);
        b.Property(x => x.Name).HasMaxLength(200);
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsFixedLength();
        b.Property(x => x.BankName).HasMaxLength(100);
        b.Property(x => x.AccountNumber).HasMaxLength(50);
        b.Property(x => x.BranchCode).HasMaxLength(20);
        b.Property(x => x.ReconciledBalance).HasPrecision(19, 4);
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.Code }).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.GlAccountId }).IsUnique();
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Account>().WithMany().HasForeignKey(x => x.GlAccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Currency>().WithMany().HasForeignKey(x => x.CurrencyCode).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class BankTransferConfiguration : IEntityTypeConfiguration<BankTransfer>
{
    public void Configure(EntityTypeBuilder<BankTransfer> b)
    {
        b.Property(x => x.Number).HasMaxLength(40);
        b.Amount(x => x.Amount, x => x.ToAmount);
        b.Rate(x => x.FromRate);
        b.Rate(x => x.ToRate);
        b.Property(x => x.Reference).HasMaxLength(100);
        b.Property(x => x.Description).HasMaxLength(500);
        b.Property(x => x.CreatedBy).HasMaxLength(100);
        b.Property(x => x.VoidedBy).HasMaxLength(100);
        b.Property(x => x.VoidReason).HasMaxLength(500);
        b.Ignore(x => x.IsVoided);
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.Number }).IsUnique().HasFilter("number IS NOT NULL");
        b.HasOne<BankAccount>().WithMany().HasForeignKey(x => x.FromBankAccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<BankAccount>().WithMany().HasForeignKey(x => x.ToBankAccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.JournalId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class CashbookEntryConfiguration : IEntityTypeConfiguration<CashbookEntry>
{
    public void Configure(EntityTypeBuilder<CashbookEntry> b)
    {
        b.Property(x => x.Direction).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Number).HasMaxLength(40);
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsFixedLength();
        b.Rate(x => x.ExchangeRate);
        b.Property(x => x.Reference).HasMaxLength(100);
        b.Property(x => x.Description).HasMaxLength(500);
        b.Amount(x => x.Total);
        b.Property(x => x.CreatedBy).HasMaxLength(100);
        b.Property(x => x.VoidedBy).HasMaxLength(100);
        b.Property(x => x.VoidReason).HasMaxLength(500);
        b.Ignore(x => x.IsVoided);
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.Number }).IsUnique().HasFilter("number IS NOT NULL");
        b.HasIndex(x => new { x.TenantId, x.BankAccountId, x.Date });
        b.HasOne<BankAccount>().WithMany().HasForeignKey(x => x.BankAccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.JournalId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Lines).HasField("_lines").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class CashbookLineConfiguration : IEntityTypeConfiguration<CashbookLine>
{
    public void Configure(EntityTypeBuilder<CashbookLine> b)
    {
        b.Property(x => x.Description).HasMaxLength(500);
        b.Amount(x => x.Amount, x => x.TaxAmount);
        b.HasIndex(x => new { x.EntryId, x.LineNumber }).IsUnique();
        b.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<TaxCode>().WithMany().HasForeignKey(x => x.TaxCodeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class BankStatementImportConfiguration : IEntityTypeConfiguration<BankStatementImport>
{
    public void Configure(EntityTypeBuilder<BankStatementImport> b)
    {
        b.Property(x => x.FileName).HasMaxLength(200);
        b.Property(x => x.ImportedBy).HasMaxLength(100);
        b.HasOne<BankAccount>().WithMany().HasForeignKey(x => x.BankAccountId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class BankStatementLineConfiguration : IEntityTypeConfiguration<BankStatementLine>
{
    public void Configure(EntityTypeBuilder<BankStatementLine> b)
    {
        b.Property(x => x.Description).HasMaxLength(500);
        b.Property(x => x.Reference).HasMaxLength(100);
        b.Amount(x => x.Amount);
        b.Property(x => x.Balance).HasPrecision(19, 4);
        b.Property(x => x.Hash).HasMaxLength(64);
        b.Property(x => x.MatchedBy).HasMaxLength(100);
        b.Ignore(x => x.IsMatched);
        b.HasIndex(x => new { x.TenantId, x.BankAccountId, x.Hash }).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.BankAccountId, x.Date });
        // A ledger line clears through the bank once.
        b.HasIndex(x => new { x.TenantId, x.MatchedJournalLineId }).IsUnique().HasFilter("matched_journal_line_id IS NOT NULL");
        b.HasOne<BankAccount>().WithMany().HasForeignKey(x => x.BankAccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<BankStatementImport>().WithMany().HasForeignKey(x => x.ImportId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<JournalLine>().WithMany().HasForeignKey(x => x.MatchedJournalLineId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<BankReconciliation>().WithMany().HasForeignKey(x => x.ReconciliationId).OnDelete(DeleteBehavior.Restrict);
        // An opening item clears through the bank once, and a line clears a ledger line or an opening item, not both.
        b.HasIndex(x => new { x.TenantId, x.MatchedOpeningItemId }).IsUnique().HasFilter("matched_opening_item_id IS NOT NULL");
        b.HasOne<BankOpeningItem>().WithMany().HasForeignKey(x => x.MatchedOpeningItemId).OnDelete(DeleteBehavior.Restrict);
        b.ToTable(t => t.HasCheckConstraint("ck_bank_statement_lines_one_match",
            "matched_journal_line_id IS NULL OR matched_opening_item_id IS NULL"));
    }
}

internal sealed class BankOpeningPositionConfiguration : IEntityTypeConfiguration<BankOpeningPosition>
{
    public void Configure(EntityTypeBuilder<BankOpeningPosition> b)
    {
        b.Amount(x => x.StatementBalance);
        b.Property(x => x.CreatedBy).HasMaxLength(100);
        b.Ignore(x => x.ExpectedBookBalance);
        b.HasIndex(x => new { x.TenantId, x.BankAccountId }).IsUnique();
        b.HasOne<BankAccount>().WithMany().HasForeignKey(x => x.BankAccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Items).WithOne().HasForeignKey(x => x.PositionId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Items).HasField("_items").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class BankOpeningItemConfiguration : IEntityTypeConfiguration<BankOpeningItem>
{
    public void Configure(EntityTypeBuilder<BankOpeningItem> b)
    {
        b.Amount(x => x.Amount);
        b.Property(x => x.Reference).HasMaxLength(100);
        b.Property(x => x.Description).HasMaxLength(500);
        b.HasIndex(x => new { x.TenantId, x.BankAccountId });
    }
}

internal sealed class BankReconciliationConfiguration : IEntityTypeConfiguration<BankReconciliation>
{
    public void Configure(EntityTypeBuilder<BankReconciliation> b)
    {
        b.Amount(x => x.StatementBalance, x => x.BookBalance, x => x.UnclearedReceipts, x => x.UnclearedPayments);
        b.Property(x => x.CompletedBy).HasMaxLength(100);
        b.HasIndex(x => new { x.TenantId, x.BankAccountId, x.StatementDate }).IsUnique();
        b.HasOne<BankAccount>().WithMany().HasForeignKey(x => x.BankAccountId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class MpesaEndpointConfiguration : IEntityTypeConfiguration<MpesaEndpoint>
{
    public void Configure(EntityTypeBuilder<MpesaEndpoint> b)
    {
        b.Property(x => x.ShortCode).HasMaxLength(20);
        b.Property(x => x.SecretHash).HasMaxLength(64);
        b.HasIndex(x => x.SecretHash).IsUnique();
        b.HasIndex(x => x.ShortCode).IsUnique().HasFilter("is_active");
        b.HasIndex(x => x.TenantId);
    }
}

internal sealed class MpesaTransactionConfiguration : IEntityTypeConfiguration<MpesaTransaction>
{
    public void Configure(EntityTypeBuilder<MpesaTransaction> b)
    {
        b.Property(x => x.ShortCode).HasMaxLength(20);
        b.Property(x => x.TransId).HasMaxLength(30);
        b.Property(x => x.TransType).HasMaxLength(30);
        b.Amount(x => x.Amount);
        b.Property(x => x.BillRefNumber).HasMaxLength(100);
        b.Property(x => x.Msisdn).HasMaxLength(64);
        b.Property(x => x.PayerName).HasMaxLength(200);
        b.Property(x => x.RawPayload).HasColumnType("jsonb");
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.LastError).HasMaxLength(1000);
        b.Property(x => x.AssignedBy).HasMaxLength(100);
        b.Property(x => x.Version).IsRowVersion();
        b.Ignore(x => x.Date);
        b.HasIndex(x => new { x.TenantId, x.ShortCode, x.TransId }).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.Status });
        b.HasOne<BankAccount>().WithMany().HasForeignKey(x => x.BankAccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Party>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Settlement>().WithMany().HasForeignKey(x => x.SettlementId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.SuspenseJournalId).OnDelete(DeleteBehavior.Restrict);
    }
}
