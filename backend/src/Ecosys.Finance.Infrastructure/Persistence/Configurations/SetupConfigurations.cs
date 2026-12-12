using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Setup;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ecosys.Finance.Infrastructure.Persistence.Configurations;

internal sealed class CurrencyConfiguration : IEntityTypeConfiguration<Currency>
{
    public void Configure(EntityTypeBuilder<Currency> b)
    {
        b.HasKey(x => x.Code);
        b.Property(x => x.Code).HasMaxLength(3).IsFixedLength();
        b.Property(x => x.Name).HasMaxLength(100);

        // ISO 4217 minor units for the currencies an East African business most often meets.
        b.HasData(
            new Currency("KES", "Kenyan Shilling", 2),
            new Currency("UGX", "Ugandan Shilling", 0),
            new Currency("TZS", "Tanzanian Shilling", 2),
            new Currency("RWF", "Rwandan Franc", 0),
            new Currency("ETB", "Ethiopian Birr", 2),
            new Currency("ZAR", "South African Rand", 2),
            new Currency("USD", "US Dollar", 2),
            new Currency("EUR", "Euro", 2),
            new Currency("GBP", "Pound Sterling", 2),
            new Currency("AED", "UAE Dirham", 2),
            new Currency("CNY", "Chinese Yuan", 2),
            new Currency("INR", "Indian Rupee", 2));
    }
}

internal sealed class CompanyConfiguration : IEntityTypeConfiguration<Company>
{
    public void Configure(EntityTypeBuilder<Company> b)
    {
        b.Property(x => x.Code).HasMaxLength(20);
        b.Property(x => x.Name).HasMaxLength(200);
        b.Property(x => x.BaseCurrency).HasMaxLength(3).IsFixedLength();
        b.Property(x => x.TaxPin).HasMaxLength(20);
        b.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
        b.HasOne<Currency>().WithMany().HasForeignKey(x => x.BaseCurrency).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Domain.Ledger.Account>().WithMany().HasForeignKey(x => x.RoundingAccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Domain.Ledger.Account>().WithMany().HasForeignKey(x => x.ReceivablesAccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Domain.Ledger.Account>().WithMany().HasForeignKey(x => x.PayablesAccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Domain.Ledger.Account>().WithMany().HasForeignKey(x => x.RetainedEarningsAccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Domain.Ledger.Account>().WithMany().HasForeignKey(x => x.ExchangeGainLossAccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Domain.Ledger.Account>().WithMany().HasForeignKey(x => x.SuspenseAccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Domain.Tax.TaxCode>().WithMany().HasForeignKey(x => x.WithholdingVatTaxCodeId).OnDelete(DeleteBehavior.Restrict);
        b.Ignore(x => x.Accounts);
    }
}

internal sealed class BranchConfiguration : IEntityTypeConfiguration<Branch>
{
    public void Configure(EntityTypeBuilder<Branch> b)
    {
        b.Property(x => x.Code).HasMaxLength(20);
        b.Property(x => x.Name).HasMaxLength(200);
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.Code }).IsUnique();
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ExchangeRateConfiguration : IEntityTypeConfiguration<ExchangeRate>
{
    public void Configure(EntityTypeBuilder<ExchangeRate> b)
    {
        b.Property(x => x.FromCurrency).HasMaxLength(3).IsFixedLength();
        b.Property(x => x.ToCurrency).HasMaxLength(3).IsFixedLength();
        b.Property(x => x.Rate).HasPrecision(Money.RatePrecision, Money.RateScale);
        b.Property(x => x.Source).HasMaxLength(50);
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.FromCurrency, x.ToCurrency, x.RateDate }).IsUnique();
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Currency>().WithMany().HasForeignKey(x => x.FromCurrency).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Currency>().WithMany().HasForeignKey(x => x.ToCurrency).OnDelete(DeleteBehavior.Restrict);
    }
}
