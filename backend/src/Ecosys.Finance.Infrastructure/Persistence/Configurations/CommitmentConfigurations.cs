using Ecosys.Finance.Domain.Assets;
using Ecosys.Finance.Domain.Commitments;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Setup;
using Ecosys.Finance.Domain.Trade;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ecosys.Finance.Infrastructure.Persistence.Configurations;

internal sealed class CommitmentConfiguration : IEntityTypeConfiguration<Commitment>
{
    public void Configure(EntityTypeBuilder<Commitment> b)
    {
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Source).HasMaxLength(50);
        b.Property(x => x.Number).HasMaxLength(60);
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsFixedLength();
        b.Property(x => x.ExchangeRate).HasPrecision(18, 8);
        b.Property(x => x.Total).HasPrecision(19, 4);
        b.Property(x => x.Description).HasMaxLength(500);
        b.Property(x => x.StatusReason).HasMaxLength(500);
        b.Property(x => x.Lines).AsJson();
        b.Property(x => x.Version).IsRowVersion();
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.Kind, x.Source, x.Number }).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.Kind, x.Status });
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Party>().WithMany().HasForeignKey(x => x.PartyId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class CommitmentConsumptionConfiguration : IEntityTypeConfiguration<CommitmentConsumption>
{
    public void Configure(EntityTypeBuilder<CommitmentConsumption> b)
    {
        b.Property(x => x.Amount).HasPrecision(19, 4);
        b.HasIndex(x => new { x.TenantId, x.CommitmentId });
        b.HasOne<Commitment>().WithMany().HasForeignKey(x => x.CommitmentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<TradeDocument>().WithMany().HasForeignKey(x => x.TradeDocumentId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.JournalId).OnDelete(DeleteBehavior.Restrict);
        b.ToTable(t => t.HasCheckConstraint("ck_commitment_consumptions_one_source", "(trade_document_id IS NULL) <> (journal_id IS NULL) AND amount > 0"));
    }
}

internal sealed class AssetMaintenanceConfiguration : IEntityTypeConfiguration<AssetMaintenance>
{
    public void Configure(EntityTypeBuilder<AssetMaintenance> b)
    {
        b.ToTable("asset_maintenance", t => t.HasCheckConstraint("ck_asset_maintenance_amount", "amount > 0"));
        b.Property(x => x.Amount).HasPrecision(19, 4);
        b.Property(x => x.Source).HasMaxLength(50);
        b.Property(x => x.Reference).HasMaxLength(100);
        b.Property(x => x.WorkOrder).HasMaxLength(60);
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.AssetId, x.Date });
        b.HasOne<FixedAsset>().WithMany().HasForeignKey(x => x.AssetId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.JournalId).OnDelete(DeleteBehavior.Restrict);
    }
}
