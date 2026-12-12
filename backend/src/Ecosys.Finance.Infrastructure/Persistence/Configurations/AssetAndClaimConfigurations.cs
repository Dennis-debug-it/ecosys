using Ecosys.Finance.Domain.Assets;
using Ecosys.Finance.Domain.Claims;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Dimensions;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Domain.Setup;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ecosys.Finance.Infrastructure.Persistence.Configurations;

internal sealed class AssetCategoryConfiguration : IEntityTypeConfiguration<AssetCategory>
{
    public void Configure(EntityTypeBuilder<AssetCategory> b)
    {
        b.Property(x => x.Code).HasMaxLength(20);
        b.Property(x => x.Name).HasMaxLength(200);
        b.Property(x => x.Method).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.TaxMethod).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.ReducingRatePercent).HasPrecision(7, 4);
        b.Property(x => x.ResidualPercent).HasPrecision(7, 4);
        b.Property(x => x.TaxRatePercent).HasPrecision(7, 4);
        b.Property(x => x.Version).IsRowVersion();
        b.HasIndex(x => new { x.CompanyId, x.Code }).IsUnique();
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        foreach (var account in new[] { nameof(AssetCategory.CostAccountId), nameof(AssetCategory.AccumulatedDepreciationAccountId),
                     nameof(AssetCategory.DepreciationExpenseAccountId), nameof(AssetCategory.DisposalAccountId), nameof(AssetCategory.ImpairmentAccountId),
                     nameof(AssetCategory.RevaluationSurplusAccountId) })
            b.HasOne<Account>().WithMany().HasForeignKey(account).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class FixedAssetConfiguration : IEntityTypeConfiguration<FixedAsset>
{
    public void Configure(EntityTypeBuilder<FixedAsset> b)
    {
        b.Property(x => x.Number).HasMaxLength(30);
        b.Property(x => x.Name).HasMaxLength(200);
        b.Property(x => x.Description).HasMaxLength(1000);
        b.Property(x => x.SerialNumber).HasMaxLength(100);
        b.Property(x => x.TagNumber).HasMaxLength(50);
        b.HasIndex(x => new { x.CompanyId, x.TagNumber }).IsUnique().HasFilter("tag_number IS NOT NULL");
        b.HasIndex(x => x.Tags).HasMethod("gin");
        b.Property(x => x.Location).HasMaxLength(200);
        b.Property(x => x.CustodianUserId).HasMaxLength(100);
        b.Property(x => x.CreatedBy).HasMaxLength(100);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Method).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.ReducingRatePercent).HasPrecision(7, 4);
        foreach (var money in new[] { nameof(FixedAsset.Cost), nameof(FixedAsset.ResidualValue), nameof(FixedAsset.AccumulatedDepreciation),
                     nameof(FixedAsset.AccumulatedImpairment), nameof(FixedAsset.RevaluationSurplus), nameof(FixedAsset.RevaluationLossInProfit),
                     nameof(FixedAsset.TaxCost), nameof(FixedAsset.OpeningTaxWrittenDownValue), nameof(FixedAsset.DisposalProceeds), nameof(FixedAsset.DisposalGain) })
            b.Property(money).HasPrecision(Money.StoragePrecision, Money.StorageScale);
        b.Property(x => x.Version).IsRowVersion();
        b.Ignore(x => x.CarryingAmount);
        b.Ignore(x => x.DepreciationStart);
        b.Ignore(x => x.CurrentLocation);
        b.HasIndex(x => new { x.CompanyId, x.Number }).IsUnique().HasFilter("number IS NOT NULL");
        b.HasIndex(x => new { x.CompanyId, x.Status, x.CategoryId });
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<AssetCategory>().WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Dimension>().WithMany().HasForeignKey(x => x.CostCentreId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Dimension>().WithMany().HasForeignKey(x => x.DepartmentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Dimension>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.AcquisitionJournalId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Domain.Trade.TradeDocument>().WithMany().HasForeignKey(x => x.SourceDocumentId).OnDelete(DeleteBehavior.Restrict);
        b.ToTable(t => t.HasCheckConstraint("ck_fixed_assets_amounts",
            "cost >= 0 AND accumulated_depreciation >= 0 AND accumulated_impairment >= 0 AND revaluation_surplus >= 0 AND residual_value >= 0"));
    }
}

internal sealed class AssetEventConfiguration : IEntityTypeConfiguration<AssetEvent>
{
    public void Configure(EntityTypeBuilder<AssetEvent> b)
    {
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Notes).HasMaxLength(500);
        b.Property(x => x.CreatedBy).HasMaxLength(100);
        foreach (var money in new[] { nameof(AssetEvent.CostChange), nameof(AssetEvent.DepreciationChange), nameof(AssetEvent.ImpairmentChange), nameof(AssetEvent.SurplusChange) })
            b.Property(money).HasPrecision(Money.StoragePrecision, Money.StorageScale);
        b.HasIndex(x => new { x.CompanyId, x.Date });
        b.HasIndex(x => x.AssetId);
        b.HasOne<FixedAsset>().WithMany().HasForeignKey(x => x.AssetId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ExpenseClaimConfiguration : IEntityTypeConfiguration<ExpenseClaim>
{
    public void Configure(EntityTypeBuilder<ExpenseClaim> b)
    {
        b.Property(x => x.Number).HasMaxLength(30);
        b.Property(x => x.ClaimantId).HasMaxLength(100);
        b.Property(x => x.ClaimantName).HasMaxLength(200);
        b.Property(x => x.Purpose).HasMaxLength(500);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Lines).AsJson();
        b.Property(x => x.Total).HasPrecision(Money.StoragePrecision, Money.StorageScale);
        b.Property(x => x.TaxTotal).HasPrecision(Money.StoragePrecision, Money.StorageScale);
        b.Property(x => x.ManagerApprovedBy).HasMaxLength(100);
        b.Property(x => x.FinanceApprovedBy).HasMaxLength(100);
        b.Property(x => x.ReturnReason).HasMaxLength(500);
        b.Property(x => x.RejectionReason).HasMaxLength(500);
        b.Property(x => x.PaymentReference).HasMaxLength(100);
        b.Property(x => x.Version).IsRowVersion();
        b.HasIndex(x => new { x.CompanyId, x.Number }).IsUnique().HasFilter("number IS NOT NULL");
        b.HasIndex(x => new { x.CompanyId, x.ClaimantId, x.Status });
        b.HasIndex(x => new { x.CompanyId, x.Status, x.PostingDate });
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.PaymentJournalId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ExpenseClaimSettingsConfiguration : IEntityTypeConfiguration<ExpenseClaimSettings>
{
    public void Configure(EntityTypeBuilder<ExpenseClaimSettings> b)
    {
        b.Property(x => x.ReceiptRequiredAbove).HasPrecision(Money.StoragePrecision, Money.StorageScale);
        b.Property(x => x.Version).IsRowVersion();
        b.HasIndex(x => x.CompanyId).IsUnique();
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Account>().WithMany().HasForeignKey(x => x.PayableAccountId).OnDelete(DeleteBehavior.Restrict);
    }
}
