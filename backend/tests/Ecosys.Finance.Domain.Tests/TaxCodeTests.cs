using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Tax;
using static Ecosys.Finance.Domain.Tests.TestData;

namespace Ecosys.Finance.Domain.Tests;

public class TaxCodeTests
{
    private static TaxCode Vat16() => TaxCode.Create(CompanyId, "VAT16", "VAT", TaxKind.Vat, VatTreatment.Standard, 16m,
        new DateOnly(2021, 1, 1), Guid.NewGuid(), Guid.NewGuid(), "B");

    [Fact]
    public void Rate_follows_its_effective_dates()
    {
        var vat = Vat16();
        vat.AddRate(new DateOnly(2027, 7, 1), 17m);

        Assert.Equal(16m, vat.RateOn(new DateOnly(2027, 6, 30)));
        Assert.Equal(17m, vat.RateOn(new DateOnly(2027, 7, 1)));
        Assert.Equal("no_tax_rate", Assert.ThrowsAny<DomainException>(() => vat.RateOn(new DateOnly(2020, 12, 31))).Code);
    }

    [Fact]
    public void Tax_is_rounded_half_away_from_zero_to_the_currency()
    {
        var vat = Vat16();
        Assert.Equal(16.00m, vat.Calculate(100.03m, new DateOnly(2026, 1, 1), 2)); // 16.0048
        Assert.Equal(16.01m, vat.Calculate(100.05m, new DateOnly(2026, 1, 1), 2)); // 16.008
        Assert.Equal(0.08m, vat.Calculate(0.50m, new DateOnly(2026, 1, 1), 2));   // 0.08 exactly
        Assert.Equal(1m, vat.Calculate(3.125m, new DateOnly(2026, 1, 1), 0));    // 0.5 rounds up
    }

    [Fact]
    public void Zero_rated_and_exempt_codes_must_have_zero_rate() =>
        Assert.ThrowsAny<DomainException>(() => TaxCode.Create(CompanyId, "VAT0", "Zero", TaxKind.Vat, VatTreatment.ZeroRated, 16m,
            new DateOnly(2021, 1, 1), null, null, "C"));

    [Fact]
    public void Withholding_codes_have_no_vat_treatment() =>
        Assert.ThrowsAny<DomainException>(() => TaxCode.Create(CompanyId, "WHT", "WHT", TaxKind.WithholdingIncomeTax, VatTreatment.Standard, 5m,
            new DateOnly(2021, 1, 1), null, null, null));

    [Fact]
    public void A_rate_date_can_be_used_once()
    {
        var vat = Vat16();
        Assert.Equal("duplicate_rate", Assert.ThrowsAny<DomainException>(() => vat.AddRate(new DateOnly(2021, 1, 1), 14m)).Code);
    }
}
