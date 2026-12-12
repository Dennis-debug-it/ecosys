using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Journals;

/// <summary>The company's base currency and the decimal places of every currency a journal may use.</summary>
public sealed class CurrencyContext
{
    private readonly IReadOnlyDictionary<string, int> _decimalPlaces;

    public CurrencyContext(string baseCurrency, IReadOnlyDictionary<string, int> decimalPlaces)
    {
        BaseCurrency = baseCurrency;
        _decimalPlaces = decimalPlaces;
        BaseDecimals = DecimalsOf(baseCurrency);
    }

    public string BaseCurrency { get; }
    public int BaseDecimals { get; }

    public int DecimalsOf(string currencyCode) =>
        _decimalPlaces.TryGetValue(currencyCode, out var places)
            ? places
            : throw new DomainException("unknown_currency", $"Currency {currencyCode} is not set up.");
}
