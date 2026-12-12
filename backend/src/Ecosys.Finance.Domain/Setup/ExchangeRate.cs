using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Setup;

/// <summary>
/// Rate to convert one unit of <see cref="FromCurrency"/> into the company's base currency,
/// effective from <see cref="RateDate"/> until the next stored rate.
/// </summary>
public sealed class ExchangeRate : ITenantOwned
{
    private ExchangeRate() { }

    public static ExchangeRate Create(Guid companyId, string fromCurrency, string toCurrency, DateOnly rateDate, decimal rate, string source)
    {
        var from = Guard.CurrencyCode(fromCurrency);
        var to = Guard.CurrencyCode(toCurrency);
        if (from == to)
            throw new DomainException("validation", "An exchange rate needs two different currencies.");
        if (rate <= 0)
            throw new DomainException("validation", "Exchange rate must be greater than zero.");
        if (!Money.HasAtMostDecimals(rate, Money.RateScale))
            throw new DomainException("validation", $"Exchange rate allows at most {Money.RateScale} decimal places.");

        return new ExchangeRate
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            FromCurrency = from,
            ToCurrency = to,
            RateDate = rateDate,
            Rate = rate,
            Source = Guard.Required(source, "Rate source", 50),
        };
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public string FromCurrency { get; private set; } = null!;
    public string ToCurrency { get; private set; } = null!;
    public DateOnly RateDate { get; private set; }
    public decimal Rate { get; private set; }

    /// <summary>Where the rate came from, for example "CBK" or "manual".</summary>
    public string Source { get; private set; } = null!;
}
