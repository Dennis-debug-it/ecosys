using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Assets;

/// <summary>An asset's tax position for one year of income.</summary>
public sealed record TaxAllowanceYear(
    DateOnly YearStart, DateOnly YearEnd, decimal OpeningValue, decimal Additions, decimal Allowance, decimal DisposalProceeds,
    decimal BalancingCharge, decimal ClosingValue);

/// <summary>
/// Wear and tear allowances under the Second Schedule to the Income Tax Act: a full year's allowance in the year the
/// asset is first used, whatever the date, on cost (straight line) or on the written down value (reducing balance); none
/// in the year of disposal, when the difference between proceeds (up to cost) and the written down value is a
/// balancing charge (positive) or balancing deduction (negative).
/// </summary>
public static class CapitalAllowances
{
    /// <param name="years">The company's fiscal years in order. Earlier years are assumed to run on the same dates.</param>
    public static List<TaxAllowanceYear> Schedule(FixedAsset asset, AssetCategory category, IReadOnlyList<(DateOnly Start, DateOnly End)> years,
        DateOnly through, int decimals)
    {
        var result = new List<TaxAllowanceYear>();
        if (asset.Status == AssetStatus.Draft || years.Count == 0) return result;

        var windows = new List<(DateOnly Start, DateOnly End)>();
        var firstUse = asset.OpeningTaxValueDate ?? asset.InServiceDate;
        for (var start = years[0].Start; start > firstUse; start = start.AddYears(-1)) windows.Insert(0, (start.AddYears(-1), start.AddDays(-1)));
        windows.AddRange(years);
        for (var end = years[^1].End; end < through; end = end.AddYears(1)) windows.Add((end.AddDays(1), end.AddYears(1)));

        decimal value = 0;
        var started = false;
        foreach (var (start, end) in windows)
        {
            if (start > through) break;
            if (end < firstUse) continue;
            var opening = value;
            decimal additions = 0;
            if (!started)
            {
                started = true;
                if (asset.OpeningTaxWrittenDownValue is { } wdv)
                {
                    opening = value = wdv;
                }
                else
                {
                    additions = asset.TaxCost;
                    value = asset.TaxCost;
                }
            }

            if (asset.DisposalDate is { } disposed && disposed >= start && disposed <= end)
            {
                var proceeds = Math.Min(asset.DisposalProceeds ?? 0m, asset.TaxCost);
                result.Add(new TaxAllowanceYear(start, end, opening, additions, 0m, proceeds, proceeds - value, 0m));
                break;
            }

            var allowance = category.TaxMethod switch
            {
                DepreciationMethod.StraightLine => Math.Min(value, Money.Round(asset.TaxCost * category.TaxRatePercent / 100m, decimals)),
                DepreciationMethod.ReducingBalance => Money.Round(value * category.TaxRatePercent / 100m, decimals),
                _ => 0m,
            };
            value -= allowance;
            result.Add(new TaxAllowanceYear(start, end, opening, additions, allowance, 0m, 0m, value));
        }
        return result;
    }
}
