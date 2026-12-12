namespace Ecosys.Finance.Domain.Common;

/// <summary>
/// Money rules. Amounts are decimals, never floating point. They are stored as numeric(19,4)
/// and rounded half away from zero to the currency's number of decimal places.
/// </summary>
public static class Money
{
    public const int StoragePrecision = 19;
    public const int StorageScale = 4;
    public const int RatePrecision = 18;
    public const int RateScale = 8;

    public static decimal Round(decimal amount, int decimalPlaces) =>
        Math.Round(amount, decimalPlaces, MidpointRounding.AwayFromZero);

    public static bool HasAtMostDecimals(decimal amount, int decimalPlaces) =>
        Round(amount, decimalPlaces) == amount;

    /// <summary>The smallest unit of a currency, such as 0.01 for KES.</summary>
    public static decimal MinorUnit(int decimalPlaces)
    {
        var unit = 1m;
        for (var i = 0; i < decimalPlaces; i++) unit /= 10m;
        return unit;
    }
}
