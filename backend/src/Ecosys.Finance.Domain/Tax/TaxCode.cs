using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Tax;

public enum TaxKind
{
    /// <summary>Value added tax charged on sales and paid on purchases.</summary>
    Vat,

    /// <summary>VAT withheld by an appointed agent when paying a supplier.</summary>
    WithholdingVat,

    /// <summary>Income tax withheld from payments such as professional or contractual fees.</summary>
    WithholdingIncomeTax,
}

public enum VatTreatment
{
    Standard,
    ZeroRated,

    /// <summary>Outside VAT: no output tax, and related input tax cannot be claimed.</summary>
    Exempt,
}

/// <summary>
/// A configurable tax. Rates are effective-dated, so a change in legislation is a new rate from a date,
/// and documents dated before it keep the old rate.
/// </summary>
public sealed class TaxCode : ITenantOwned
{
    private readonly List<TaxRate> _rates = [];

    private TaxCode() { }

    public static TaxCode Create(
        Guid companyId,
        string code,
        string name,
        TaxKind kind,
        VatTreatment? vatTreatment,
        decimal ratePercent,
        DateOnly effectiveFrom,
        Guid? salesAccountId,
        Guid? purchaseAccountId,
        string? etimsTaxType)
    {
        if (kind == TaxKind.Vat && vatTreatment is null)
            throw new DomainException("validation", "A VAT code needs a treatment: standard, zero-rated or exempt.");
        if (kind != TaxKind.Vat && vatTreatment is not null)
            throw new DomainException("validation", "Only VAT codes have a VAT treatment.");

        var tax = new TaxCode
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            Code = Guard.Required(code, "Tax code", 20).ToUpperInvariant(),
            Name = Guard.Required(name, "Tax name", 100),
            Kind = kind,
            VatTreatment = vatTreatment,
            SalesAccountId = salesAccountId,
            PurchaseAccountId = purchaseAccountId,
            EtimsTaxType = Guard.Optional(etimsTaxType, "eTIMS tax type", 5),
            IsActive = true,
        };
        tax.AddRate(effectiveFrom, ratePercent);
        return tax;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public string Code { get; private set; } = null!;
    public string Name { get; private set; } = null!;
    public TaxKind Kind { get; private set; }
    public VatTreatment? VatTreatment { get; private set; }

    /// <summary>
    /// On sales: output VAT payable, or withholding recoverable when a customer withholds.
    /// </summary>
    public Guid? SalesAccountId { get; private set; }

    /// <summary>
    /// On purchases: input VAT recoverable, or withholding payable to KRA when the company withholds.
    /// </summary>
    public Guid? PurchaseAccountId { get; private set; }

    /// <summary>KRA eTIMS tax category for VAT codes. Confirm against the current eTIMS specification.</summary>
    public string? EtimsTaxType { get; private set; }

    public bool IsActive { get; private set; }

    public IReadOnlyList<TaxRate> Rates => _rates;

    public void AddRate(DateOnly effectiveFrom, decimal ratePercent)
    {
        if (ratePercent is < 0 or > 100)
            throw new DomainException("validation", "A tax rate must be between 0 and 100 percent.");
        if (!Money.HasAtMostDecimals(ratePercent, 4))
            throw new DomainException("validation", "A tax rate allows at most 4 decimal places.");
        if (VatTreatment is Tax.VatTreatment.ZeroRated or Tax.VatTreatment.Exempt && ratePercent != 0)
            throw new DomainException("validation", "Zero-rated and exempt codes have a rate of 0.");
        if (_rates.Any(r => r.EffectiveFrom == effectiveFrom))
            throw new DomainException("duplicate_rate", $"{Code} already has a rate from {effectiveFrom:yyyy-MM-dd}.");

        _rates.Add(new TaxRate(Id, effectiveFrom, ratePercent));
    }

    public void Update(string name, Guid? salesAccountId, Guid? purchaseAccountId, string? etimsTaxType, bool isActive)
    {
        Name = Guard.Required(name, "Tax name", 100);
        SalesAccountId = salesAccountId;
        PurchaseAccountId = purchaseAccountId;
        EtimsTaxType = Guard.Optional(etimsTaxType, "eTIMS tax type", 5);
        IsActive = isActive;
    }

    /// <summary>The rate in force on a date, in percent.</summary>
    public decimal RateOn(DateOnly date) =>
        _rates.Where(r => r.EffectiveFrom <= date).OrderByDescending(r => r.EffectiveFrom).FirstOrDefault()?.RatePercent
        ?? throw new DomainException("no_tax_rate", $"Tax code {Code} has no rate in force on {date:yyyy-MM-dd}.");

    /// <summary>Tax on a base amount, rounded to the currency's decimal places.</summary>
    public decimal Calculate(decimal baseAmount, DateOnly date, int decimalPlaces) =>
        Money.Round(baseAmount * RateOn(date) / 100m, decimalPlaces);

    public void EnsureUsable(TaxKind expectedKind)
    {
        if (!IsActive)
            throw new DomainException("tax_inactive", $"Tax code {Code} is inactive.");
        if (Kind != expectedKind)
            throw new DomainException("validation", $"Tax code {Code} is {Kind}, not {expectedKind}.");
    }
}

public sealed class TaxRate : ITenantOwned
{
    private TaxRate() { }

    internal TaxRate(Guid taxCodeId, DateOnly effectiveFrom, decimal ratePercent)
    {
        Id = Guid.NewGuid();
        TaxCodeId = taxCodeId;
        EffectiveFrom = effectiveFrom;
        RatePercent = ratePercent;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid TaxCodeId { get; private set; }
    public DateOnly EffectiveFrom { get; private set; }
    public decimal RatePercent { get; private set; }
}
