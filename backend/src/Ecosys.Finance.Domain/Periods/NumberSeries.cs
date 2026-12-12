using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Periods;

/// <summary>
/// Gap-free document numbering per company, series and fiscal year. The next number is taken
/// with a row lock inside the posting transaction, so a rolled-back posting never consumes a number.
/// </summary>
public sealed class NumberSeries : ITenantOwned
{
    public const string Journal = "JV";

    private NumberSeries() { }

    public static NumberSeries Create(Guid companyId, Guid fiscalYearId, string code, string fiscalYearName) => new()
    {
        Id = Guid.NewGuid(),
        CompanyId = companyId,
        FiscalYearId = fiscalYearId,
        Code = Guard.Required(code, "Series code", 10).ToUpperInvariant(),
        Prefix = $"{code.ToUpperInvariant()}-{fiscalYearName}-",
        NextNumber = 1,
        Padding = 6,
    };

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public Guid FiscalYearId { get; private set; }
    public string Code { get; private set; } = null!;
    public string Prefix { get; private set; } = null!;
    public long NextNumber { get; private set; }
    public int Padding { get; private set; }

    public static string Format(string prefix, long number, int padding) =>
        prefix + number.ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(padding, '0');
}
