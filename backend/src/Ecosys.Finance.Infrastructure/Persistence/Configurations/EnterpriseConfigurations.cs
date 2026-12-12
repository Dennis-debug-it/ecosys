using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Group;
using Ecosys.Finance.Domain.Integration;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Domain.Setup;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ecosys.Finance.Infrastructure.Persistence.Configurations;

internal sealed class IntegrationEventConfiguration : IEntityTypeConfiguration<IntegrationEvent>
{
    public void Configure(EntityTypeBuilder<IntegrationEvent> b)
    {
        b.Property(x => x.Source).HasMaxLength(50);
        b.Property(x => x.EventId).HasMaxLength(200);
        b.Property(x => x.EventType).HasMaxLength(100);
        b.Property(x => x.Payload).HasColumnType("jsonb");
        b.Property(x => x.PayloadHash).HasMaxLength(64);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.LastError).HasMaxLength(1000);
        b.Property(x => x.ErrorCode).HasMaxLength(50);
        b.Property(x => x.IgnoredBy).HasMaxLength(100);
        b.Property(x => x.IgnoreReason).HasMaxLength(500);
        b.Property(x => x.TargetType).HasMaxLength(50);
        b.Property(x => x.Version).IsRowVersion();
        b.HasIndex(x => new { x.CompanyId, x.Source, x.EventId }).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.Status, x.NextAttemptAt });
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class IntegrationAccountMapConfiguration : IEntityTypeConfiguration<IntegrationAccountMap>
{
    public void Configure(EntityTypeBuilder<IntegrationAccountMap> b)
    {
        b.Property(x => x.Source).HasMaxLength(50);
        b.Property(x => x.Key).HasMaxLength(100);
        b.HasIndex(x => new { x.CompanyId, x.Source, x.Key }).IsUnique();
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class IntercompanyAccountConfiguration : IEntityTypeConfiguration<IntercompanyAccount>
{
    public void Configure(EntityTypeBuilder<IntercompanyAccount> b)
    {
        b.HasIndex(x => new { x.CompanyId, x.CounterpartyCompanyId }).IsUnique();
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CounterpartyCompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class IntercompanyTransactionConfiguration : IEntityTypeConfiguration<IntercompanyTransaction>
{
    public void Configure(EntityTypeBuilder<IntercompanyTransaction> b)
    {
        b.Property(x => x.Number).HasMaxLength(30);
        b.Property(x => x.Description).HasMaxLength(500);
        b.Property(x => x.Reference).HasMaxLength(100);
        b.Property(x => x.CreatedBy).HasMaxLength(100);
        b.Property(x => x.SourceLines).AsJson();
        b.Property(x => x.TargetLines).AsJson();
        b.Property(x => x.ExchangeRate).HasPrecision(Money.RatePrecision, Money.RateScale);
        b.Property(x => x.SourceAmount).HasPrecision(Money.StoragePrecision, Money.StorageScale);
        b.Property(x => x.TargetAmount).HasPrecision(Money.StoragePrecision, Money.StorageScale);
        b.HasIndex(x => new { x.SourceCompanyId, x.Date });
        b.HasIndex(x => new { x.TargetCompanyId, x.Date });
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.SourceCompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.TargetCompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.SourceJournalId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.TargetJournalId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ConsolidationGroupConfiguration : IEntityTypeConfiguration<ConsolidationGroup>
{
    public void Configure(EntityTypeBuilder<ConsolidationGroup> b)
    {
        b.Property(x => x.Name).HasMaxLength(200);
        b.Property(x => x.Currency).HasMaxLength(3).IsFixedLength();
        b.Property(x => x.Members).AsJson();
        b.Property(x => x.Version).IsRowVersion();
        b.HasIndex(x => new { x.TenantId, x.Name }).IsUnique();
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.ParentCompanyId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ConsolidationAdjustmentConfiguration : IEntityTypeConfiguration<ConsolidationAdjustment>
{
    public void Configure(EntityTypeBuilder<ConsolidationAdjustment> b)
    {
        b.Property(x => x.Description).HasMaxLength(500);
        b.Property(x => x.CreatedBy).HasMaxLength(100);
        b.Property(x => x.Lines).AsJson();
        b.HasIndex(x => new { x.GroupId, x.Date });
        b.HasOne<ConsolidationGroup>().WithMany().HasForeignKey(x => x.GroupId).OnDelete(DeleteBehavior.Cascade);
    }
}
