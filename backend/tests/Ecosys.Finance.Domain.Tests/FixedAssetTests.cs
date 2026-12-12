using Ecosys.Finance.Domain.Assets;
using Ecosys.Finance.Domain.Claims;
using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Tests;

public sealed class FixedAssetTests
{
    private static readonly Guid Company = Guid.NewGuid();
    private static readonly AssetLocation Nowhere = new(null, null, null, null, null, null);

    private static AssetCategory Category(DepreciationMethod method = DepreciationMethod.StraightLine, int life = 36, decimal rate = 0m,
        decimal taxRate = 25m, DepreciationMethod taxMethod = DepreciationMethod.StraightLine) =>
        AssetCategory.Create(Company, "IT", new AssetCategorySettings("Computers", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), method, life, rate, 0m, taxRate, taxMethod));

    private static FixedAsset Active(AssetCategory category, decimal cost, DateOnly inService, decimal? residual = null)
    {
        var asset = FixedAsset.Register(Company, category, "Laptop", null, null, inService, inService, cost, 2, Nowhere, null, null, null, residual, "u", DateTimeOffset.UtcNow);
        asset.Capitalise("FA-1", null);
        return asset;
    }

    [Fact]
    public void Straight_line_charges_a_full_first_month_and_ends_exactly_at_residual_value()
    {
        var asset = Active(Category(), 100_000m, new DateOnly(2026, 1, 20));
        var first = asset.Depreciate(new DateOnly(2026, 1, 31), 2);
        Assert.Equal(2_777.78m, first.Single().Amount);

        var rest = asset.Depreciate(new DateOnly(2029, 6, 30), 2);
        Assert.Equal(35, rest.Count);
        Assert.Equal(100_000m, asset.AccumulatedDepreciation);
        Assert.Equal(0m, asset.CarryingAmount);
        Assert.Equal(new DateOnly(2029, 6, 30), asset.DepreciatedThrough);
    }

    [Fact]
    public void Reducing_balance_charges_the_annual_rate_monthly_on_carrying_amount()
    {
        var asset = Active(Category(DepreciationMethod.ReducingBalance, 0, 25m), 120_000m, new DateOnly(2026, 3, 1));
        var charges = asset.Depreciate(new DateOnly(2026, 4, 30), 2);
        Assert.Equal(2_500m, charges[0].Amount);
        Assert.Equal(2_447.92m, charges[1].Amount);
    }

    [Fact]
    public void Revaluation_increase_goes_to_surplus_and_a_later_decrease_uses_it_first()
    {
        var asset = Active(Category(life: 60), 60_000m, new DateOnly(2026, 1, 1));
        asset.Depreciate(new DateOnly(2026, 12, 31), 2);
        Assert.Equal(48_000m, asset.CarryingAmount);

        var up = asset.Revalue(54_000m, 60, null);
        Assert.Equal((12_000m, 6_000m, 6_000m, 0m), (up.Eliminated, up.Change, up.ToSurplus, up.ToProfit));
        Assert.Equal((54_000m, 0m, 6_000m, 72), (asset.Cost, asset.AccumulatedDepreciation, asset.RevaluationSurplus, asset.UsefulLifeMonths));

        var down = asset.Revalue(45_000m, null, null);
        Assert.Equal((-6_000m, -3_000m), (down.ToSurplus, down.ToProfit));
        Assert.Equal(0m, asset.RevaluationSurplus);

        // An increase now first reverses the 3,000 taken to profit.
        var back = asset.Revalue(50_000m, null, null);
        Assert.Equal((3_000m, 2_000m), (back.ToProfit, back.ToSurplus));
    }

    [Fact]
    public void Impairment_of_a_revalued_asset_reduces_the_surplus_first()
    {
        var asset = Active(Category(life: 60), 60_000m, new DateOnly(2026, 1, 1));
        asset.Revalue(70_000m, null, null);
        var (fromSurplus, toProfit) = asset.Impair(55_000m);
        Assert.Equal((10_000m, 5_000m), (fromSurplus, toProfit));
        Assert.Equal(55_000m, asset.CarryingAmount);
        Assert.Throws<DomainException>(() => asset.Impair(60_000m));
    }

    [Fact]
    public void Disposal_gain_is_proceeds_less_carrying_amount()
    {
        var asset = Active(Category(), 36_000m, new DateOnly(2026, 1, 1));
        asset.Depreciate(new DateOnly(2026, 12, 31), 2);
        Assert.Equal(-4_000m, asset.Dispose(new DateOnly(2027, 1, 15), 20_000m));
        Assert.Equal(AssetStatus.Disposed, asset.Status);
        Assert.Throws<DomainException>(() => asset.Depreciate(new DateOnly(2027, 1, 31), 2));
    }

    [Fact]
    public void Capital_allowances_give_a_full_year_when_first_used_and_a_balancing_charge_on_disposal()
    {
        var category = Category(taxRate: 25m);
        var asset = Active(category, 100_000m, new DateOnly(2026, 11, 30));
        asset.Dispose(new DateOnly(2028, 5, 1), 60_000m);
        var years = new List<(DateOnly, DateOnly)> { (new(2026, 1, 1), new(2026, 12, 31)), (new(2027, 1, 1), new(2027, 12, 31)) };

        var schedule = CapitalAllowances.Schedule(asset, category, years, new DateOnly(2028, 12, 31), 2);
        Assert.Equal(3, schedule.Count);
        Assert.Equal((100_000m, 25_000m, 75_000m), (schedule[0].Additions, schedule[0].Allowance, schedule[0].ClosingValue));
        Assert.Equal((25_000m, 50_000m), (schedule[1].Allowance, schedule[1].ClosingValue));
        Assert.Equal((0m, 60_000m, 10_000m), (schedule[2].Allowance, schedule[2].DisposalProceeds, schedule[2].BalancingCharge));
    }

    [Fact]
    public void Expense_claim_needs_two_different_approvers_neither_the_claimant()
    {
        var claim = ExpenseClaim.Create(Company, "staff@x", "Staff", "Client visit", DateTimeOffset.UtcNow);
        claim.Update("Client visit", [new ExpenseClaimLine(new DateOnly(2026, 1, 5), Guid.NewGuid(), "Taxi", 1_160m)], 2);
        Assert.Throws<DomainException>(() => claim.Submit("someone@x", DateTimeOffset.UtcNow));
        claim.Submit("staff@x", DateTimeOffset.UtcNow);
        Assert.Equal("segregation_of_duties", Assert.Throws<DomainException>(() => claim.ApproveAsManager("STAFF@x", DateTimeOffset.UtcNow)).Code);
        claim.ApproveAsManager("manager@x", DateTimeOffset.UtcNow);
        Assert.Equal("segregation_of_duties", Assert.Throws<DomainException>(() => claim.EnsureFinanceCanAct("manager@x")).Code);
        claim.EnsureFinanceCanAct("finance@x");

        var vat = ExpenseClaim.Create(Company, "staff@x", "Staff", "Lunch", DateTimeOffset.UtcNow);
        Assert.Throws<DomainException>(() => vat.Update("Lunch", [new ExpenseClaimLine(new DateOnly(2026, 1, 5), Guid.NewGuid(), "Meal", 1_160m, Guid.NewGuid(), 160m)], 2));
    }
}
