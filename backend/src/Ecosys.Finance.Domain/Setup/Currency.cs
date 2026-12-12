using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Setup;

/// <summary>ISO 4217 currency. Shared reference data, not owned by a tenant.</summary>
public sealed class Currency
{
    private Currency() { }

    public Currency(string code, string name, int decimalPlaces)
    {
        Code = Guard.CurrencyCode(code);
        Name = Guard.Required(name, "Currency name", 100);
        if (decimalPlaces is < 0 or > 4)
            throw new DomainException("validation", "Decimal places must be between 0 and 4.");
        DecimalPlaces = decimalPlaces;
    }

    public string Code { get; private set; } = null!;
    public string Name { get; private set; } = null!;
    public int DecimalPlaces { get; private set; }
}
