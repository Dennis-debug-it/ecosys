using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Assets;

public enum DepreciationMethod
{
    /// <summary>Equal monthly charges over the useful life, down to the residual value.</summary>
    StraightLine,

    /// <summary>A fixed annual percentage of the carrying amount, charged monthly.</summary>
    ReducingBalance,

    /// <summary>Not depreciated, such as freehold land.</summary>
    None,
}

/// <summary>
/// A class of assets with its ledger accounts, book depreciation defaults and Kenyan capital allowance (wear and tear)
/// rate under the Second Schedule to the Income Tax Act.
/// </summary>
public sealed class AssetCategory : ITenantOwned
{
    private AssetCategory() { }

    public static AssetCategory Create(Guid companyId, string code, AssetCategorySettings settings)
    {
        var category = new AssetCategory { Id = Guid.NewGuid(), CompanyId = companyId, Code = Guard.Required(code, "Code", 20).ToUpperInvariant(), IsActive = true };
        category.Update(settings, true);
        return category;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public string Code { get; private set; } = null!;
    public string Name { get; private set; } = null!;
    public Guid CostAccountId { get; private set; }
    public Guid AccumulatedDepreciationAccountId { get; private set; }
    public Guid DepreciationExpenseAccountId { get; private set; }

    /// <summary>Gains and losses on disposal.</summary>
    public Guid DisposalAccountId { get; private set; }

    /// <summary>Impairment losses and revaluation decreases not covered by the revaluation surplus.</summary>
    public Guid ImpairmentAccountId { get; private set; }

    /// <summary>Equity account for revaluation increases (IAS 16.39). Required before revaluing.</summary>
    public Guid? RevaluationSurplusAccountId { get; private set; }

    public DepreciationMethod Method { get; private set; }
    public int UsefulLifeMonths { get; private set; }
    public decimal ReducingRatePercent { get; private set; }
    public decimal ResidualPercent { get; private set; }

    /// <summary>Annual wear and tear rate for tax.</summary>
    public decimal TaxRatePercent { get; private set; }
    public DepreciationMethod TaxMethod { get; private set; }
    public bool IsActive { get; private set; }
    public uint Version { get; private set; }

    public void Update(AssetCategorySettings s, bool isActive)
    {
        Name = Guard.Required(s.Name, "Name", 200);
        CostAccountId = s.CostAccountId;
        AccumulatedDepreciationAccountId = s.AccumulatedDepreciationAccountId;
        DepreciationExpenseAccountId = s.DepreciationExpenseAccountId;
        DisposalAccountId = s.DisposalAccountId;
        ImpairmentAccountId = s.ImpairmentAccountId;
        RevaluationSurplusAccountId = s.RevaluationSurplusAccountId;
        AssetRules.ValidateMethod(s.Method, s.UsefulLifeMonths, s.ReducingRatePercent);
        if (s.ResidualPercent is < 0 or >= 100) throw new DomainException("validation", "Residual value is a percentage from 0 to under 100.");
        if (s.TaxRatePercent is < 0 or > 100) throw new DomainException("validation", "Tax rate is a percentage from 0 to 100.");
        if (s.TaxMethod == DepreciationMethod.ReducingBalance && s.TaxRatePercent == 0)
            throw new DomainException("validation", "Give the reducing balance tax rate.");
        Method = s.Method;
        UsefulLifeMonths = s.UsefulLifeMonths;
        ReducingRatePercent = s.ReducingRatePercent;
        ResidualPercent = s.ResidualPercent;
        TaxRatePercent = s.TaxRatePercent;
        TaxMethod = s.TaxMethod;
        IsActive = isActive;
    }
}

public sealed record AssetCategorySettings(
    string Name,
    Guid CostAccountId,
    Guid AccumulatedDepreciationAccountId,
    Guid DepreciationExpenseAccountId,
    Guid DisposalAccountId,
    Guid ImpairmentAccountId,
    Guid? RevaluationSurplusAccountId,
    DepreciationMethod Method,
    int UsefulLifeMonths,
    decimal ReducingRatePercent,
    decimal ResidualPercent,
    decimal TaxRatePercent,
    DepreciationMethod TaxMethod);

internal static class AssetRules
{
    public const int MaxLifeMonths = 100 * 12;

    public static void ValidateMethod(DepreciationMethod method, int lifeMonths, decimal reducingRate)
    {
        switch (method)
        {
            case DepreciationMethod.StraightLine when lifeMonths is < 1 or > MaxLifeMonths:
                throw new DomainException("validation", "Useful life is from 1 to 1,200 months.");
            case DepreciationMethod.ReducingBalance when reducingRate is <= 0 or > 100:
                throw new DomainException("validation", "The reducing balance rate is a percentage above 0, up to 100.");
        }
    }
}
