using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Assets;

public enum AssetStatus
{
    Draft,
    Active,
    Disposed,
}

public enum AssetEventType
{
    Acquisition,
    Depreciation,
    Impairment,
    Revaluation,
    Transfer,
    Disposal,
}

/// <summary>Where an asset sits for reporting: its lines in the ledger carry these.</summary>
public sealed record AssetLocation(Guid? BranchId, Guid? CostCentreId, Guid? DepartmentId, Guid? ProjectId, string? Location, string? CustodianUserId);

/// <summary>
/// An item of property, plant and equipment (IAS 16) in the register. Carrying amount is cost less accumulated
/// depreciation and impairment. Depreciation is monthly: a full month in the month the asset comes into use and
/// none in the month it is disposed of.
/// </summary>
public sealed class FixedAsset : ITenantOwned
{
    private FixedAsset() { }

    public static FixedAsset Register(Guid companyId, AssetCategory category, string name, string? description, string? serialNumber,
        DateOnly acquisitionDate, DateOnly inServiceDate, decimal cost, int decimals, AssetLocation location,
        DepreciationMethod? method, int? usefulLifeMonths, decimal? reducingRatePercent, decimal? residualValue, string userId, DateTimeOffset now)
    {
        if (!category.IsActive) throw new DomainException("validation", $"Asset category {category.Code} is inactive.");
        var asset = new FixedAsset
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            CategoryId = category.Id,
            Status = AssetStatus.Draft,
            CreatedBy = userId,
            CreatedAt = now,
        };
        asset.UpdateDraft(category, name, description, serialNumber, acquisitionDate, inServiceDate, cost, decimals, location,
            method, usefulLifeMonths, reducingRatePercent, residualValue);
        return asset;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }

    /// <summary>Assigned when the asset is capitalised.</summary>
    public string? Number { get; private set; }

    public Guid CategoryId { get; private set; }
    public string Name { get; private set; } = null!;
    public string? Description { get; private set; }
    public string? SerialNumber { get; private set; }
    public AssetStatus Status { get; private set; }
    public DateOnly AcquisitionDate { get; private set; }
    public DateOnly InServiceDate { get; private set; }

    public Guid? BranchId { get; private set; }
    public Guid? CostCentreId { get; private set; }
    public Guid? DepartmentId { get; private set; }
    public Guid? ProjectId { get; private set; }
    public string? Location { get; private set; }
    public string? CustodianUserId { get; private set; }

    public DepreciationMethod Method { get; private set; }

    /// <summary>Total useful life, including months already depreciated.</summary>
    public int UsefulLifeMonths { get; private set; }

    public decimal ReducingRatePercent { get; private set; }
    public decimal ResidualValue { get; private set; }

    public decimal Cost { get; private set; }
    public decimal AccumulatedDepreciation { get; private set; }
    public decimal AccumulatedImpairment { get; private set; }
    public decimal RevaluationSurplus { get; private set; }

    /// <summary>Revaluation decreases taken to profit or loss, which a later increase reverses first (IAS 16.39).</summary>
    public decimal RevaluationLossInProfit { get; private set; }

    public int MonthsDepreciated { get; private set; }

    /// <summary>The last month end depreciated, or null before the first charge.</summary>
    public DateOnly? DepreciatedThrough { get; private set; }

    /// <summary>Tax cost for capital allowances; the cost at acquisition, not changed by revaluation.</summary>
    public decimal TaxCost { get; private set; }

    /// <summary>For an asset brought in from another system: tax written down value at the start of the first fiscal year in Ecosys.</summary>
    public decimal? OpeningTaxWrittenDownValue { get; private set; }
    public DateOnly? OpeningTaxValueDate { get; private set; }

    public DateOnly? DisposalDate { get; private set; }
    public decimal? DisposalProceeds { get; private set; }
    public decimal? DisposalGain { get; private set; }

    public Guid? AcquisitionJournalId { get; private set; }

    /// <summary>The supplier bill the asset was bought on, when its cost was posted there.</summary>
    public Guid? SourceDocumentId { get; private set; }

    /// <summary>The label fixed to the asset (barcode or QR code), unique in the company, for physical verification.</summary>
    public string? TagNumber { get; private set; }

    /// <summary>Free labels for grouping and search, such as "IT", "leased" or "insured".</summary>
    public List<string> Tags { get; private set; } = [];

    /// <summary>Tags are descriptive, not financial, so they can change at any status.</summary>
    public void SetTags(string? tagNumber, IEnumerable<string>? tags)
    {
        var number = string.IsNullOrWhiteSpace(tagNumber) ? null : tagNumber.Trim();
        if (number is { Length: > 50 }) throw new DomainException("validation", "An asset tag number has at most 50 characters.");
        var list = (tags ?? []).Select(t => t.Trim()).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count > 20 || list.Any(t => t.Length > 50))
            throw new DomainException("validation", "An asset has at most 20 tags of up to 50 characters each.");
        TagNumber = number;
        Tags = list;
    }

    public string CreatedBy { get; private set; } = null!;
    public DateTimeOffset CreatedAt { get; private set; }
    public uint Version { get; private set; }

    public decimal CarryingAmount => Cost - AccumulatedDepreciation - AccumulatedImpairment;

    public DateOnly DepreciationStart => new(InServiceDate.Year, InServiceDate.Month, 1);

    public void UpdateDraft(AssetCategory category, string name, string? description, string? serialNumber, DateOnly acquisitionDate,
        DateOnly inServiceDate, decimal cost, int decimals, AssetLocation location, DepreciationMethod? method, int? usefulLifeMonths,
        decimal? reducingRatePercent, decimal? residualValue)
    {
        EnsureStatus(AssetStatus.Draft, "Only a draft asset can be edited; use transfer, revaluation or impairment instead.");
        if (category.CompanyId != CompanyId) throw new DomainException("validation", "The category belongs to another company.");
        if (cost <= 0 || !Money.HasAtMostDecimals(cost, decimals)) throw new DomainException("validation", $"Cost must be positive, with at most {decimals} decimals.");
        if (inServiceDate < acquisitionDate) throw new DomainException("validation", "An asset comes into use on or after the date it is acquired.");
        CategoryId = category.Id;
        Name = Guard.Required(name, "Name", 200);
        Description = Guard.Optional(description, "Description", 1000);
        SerialNumber = Guard.Optional(serialNumber, "Serial number", 100);
        AcquisitionDate = acquisitionDate;
        InServiceDate = inServiceDate;
        Cost = cost;
        TaxCost = cost;
        SetLocation(location);
        Method = method ?? category.Method;
        UsefulLifeMonths = usefulLifeMonths ?? category.UsefulLifeMonths;
        ReducingRatePercent = reducingRatePercent ?? category.ReducingRatePercent;
        AssetRules.ValidateMethod(Method, UsefulLifeMonths, ReducingRatePercent);
        ResidualValue = residualValue ?? Money.Round(cost * category.ResidualPercent / 100m, decimals);
        if (ResidualValue < 0 || ResidualValue >= cost) throw new DomainException("validation", "Residual value is from zero to below cost.");
    }

    /// <summary>
    /// Brings an existing asset in from another system with the depreciation it already has. Its ledger balances come
    /// from the opening balances import.
    /// </summary>
    public void SetOpeningPosition(decimal accumulatedDepreciation, DateOnly depreciatedThrough, int monthsDepreciated,
        decimal? taxWrittenDownValue, DateOnly? taxValueDate)
    {
        EnsureStatus(AssetStatus.Draft, "Opening depreciation is set on a draft.");
        if (accumulatedDepreciation < 0 || accumulatedDepreciation > Cost - ResidualValue)
            throw new DomainException("validation", "Opening accumulated depreciation is from zero to cost less residual value.");
        if (depreciatedThrough.AddDays(1).Day != 1 || depreciatedThrough < DepreciationStart)
            throw new DomainException("validation", "Depreciated through is a month end on or after the asset came into use.");
        if (monthsDepreciated < 0 || monthsDepreciated > MonthsBetween(DepreciationStart, depreciatedThrough))
            throw new DomainException("validation", "Months depreciated cannot exceed the months since the asset came into use.");
        if (taxWrittenDownValue is < 0) throw new DomainException("validation", "The tax written down value cannot be negative.");
        AccumulatedDepreciation = accumulatedDepreciation;
        DepreciatedThrough = depreciatedThrough;
        MonthsDepreciated = monthsDepreciated;
        OpeningTaxWrittenDownValue = taxWrittenDownValue;
        OpeningTaxValueDate = taxWrittenDownValue is null ? null : taxValueDate ?? throw new DomainException("validation", "Give the date of the tax written down value.");
    }

    public void LinkSourceDocument(Guid? documentId) => SourceDocumentId = documentId;

    public void Capitalise(string number, Guid? journalId)
    {
        EnsureStatus(AssetStatus.Draft, "The asset is already capitalised.");
        Number = number;
        AcquisitionJournalId = journalId;
        Status = AssetStatus.Active;
    }

    /// <summary>
    /// The depreciation for each month after the last one charged, through the month end given (catching up any months
    /// missed). Applies the charges.
    /// </summary>
    public List<(DateOnly MonthEnd, decimal Amount)> Depreciate(DateOnly throughMonthEnd, int decimals)
    {
        EnsureStatus(AssetStatus.Active, "Only an active asset is depreciated.");
        var charges = new List<(DateOnly, decimal)>();
        var month = DepreciatedThrough is { } done ? done.AddDays(1) : DepreciationStart;
        while (MonthEnd(month) <= throughMonthEnd)
        {
            var amount = MonthlyCharge(decimals);
            if (amount > 0)
            {
                AccumulatedDepreciation += amount;
                charges.Add((MonthEnd(month), amount));
            }
            if (Method != DepreciationMethod.None) MonthsDepreciated++;
            DepreciatedThrough = MonthEnd(month);
            month = month.AddMonths(1);
        }
        return charges;
    }

    private decimal MonthlyCharge(int decimals)
    {
        var depreciable = CarryingAmount - ResidualValue;
        if (depreciable <= 0) return 0m;
        return Method switch
        {
            DepreciationMethod.StraightLine => UsefulLifeMonths - MonthsDepreciated <= 1
                ? depreciable
                : Math.Min(depreciable, Money.Round(depreciable / (UsefulLifeMonths - MonthsDepreciated), decimals)),
            DepreciationMethod.ReducingBalance => Math.Min(depreciable, Money.Round(CarryingAmount * ReducingRatePercent / 1200m, decimals)),
            _ => 0m,
        };
    }

    /// <summary>
    /// Impairment to the recoverable amount (IAS 36). Returns the part charged against the revaluation surplus and the
    /// part taken to profit or loss.
    /// </summary>
    public (decimal FromSurplus, decimal ToProfit) Impair(decimal recoverableAmount)
    {
        EnsureStatus(AssetStatus.Active, "Only an active asset can be impaired.");
        var loss = CarryingAmount - recoverableAmount;
        if (recoverableAmount < 0 || loss <= 0) throw new DomainException("validation", "The recoverable amount must be below the carrying amount, and not negative.");
        var fromSurplus = Math.Min(loss, RevaluationSurplus);
        RevaluationSurplus -= fromSurplus;
        AccumulatedImpairment += loss;
        if (ResidualValue > recoverableAmount) ResidualValue = recoverableAmount;
        return (fromSurplus, loss - fromSurplus);
    }

    /// <summary>
    /// Revalues to fair value by eliminating accumulated depreciation and impairment against cost (IAS 16.35(b)).
    /// An increase first reverses earlier decreases taken to profit; a decrease first reduces the surplus.
    /// </summary>
    public AssetRevaluation Revalue(decimal fairValue, int? remainingLifeMonths, decimal? residualValue)
    {
        EnsureStatus(AssetStatus.Active, "Only an active asset can be revalued.");
        if (fairValue < 0) throw new DomainException("validation", "Fair value cannot be negative.");
        var eliminated = AccumulatedDepreciation + AccumulatedImpairment;
        var change = fairValue - CarryingAmount;
        decimal toSurplus = 0, toProfit = 0;
        if (change > 0)
        {
            var reversal = Math.Min(change, RevaluationLossInProfit);
            RevaluationLossInProfit -= reversal;
            toProfit = reversal;
            toSurplus = change - reversal;
        }
        else if (change < 0)
        {
            var fromSurplus = Math.Min(-change, RevaluationSurplus);
            toSurplus = -fromSurplus;
            toProfit = change + fromSurplus;
            RevaluationLossInProfit += -toProfit;
        }
        RevaluationSurplus += toSurplus;
        Cost = fairValue;
        AccumulatedDepreciation = 0;
        AccumulatedImpairment = 0;
        if (remainingLifeMonths is { } remaining)
        {
            if (remaining < 1 || remaining > AssetRules.MaxLifeMonths) throw new DomainException("validation", "Remaining life is from 1 to 1,200 months.");
            UsefulLifeMonths = MonthsDepreciated + remaining;
        }
        if (residualValue is { } residual)
        {
            if (residual < 0 || residual > fairValue) throw new DomainException("validation", "Residual value is from zero to the fair value.");
            ResidualValue = residual;
        }
        else if (ResidualValue > fairValue)
        {
            ResidualValue = fairValue;
        }
        return new AssetRevaluation(eliminated, change, toSurplus, toProfit);
    }

    public AssetLocation CurrentLocation => new(BranchId, CostCentreId, DepartmentId, ProjectId, Location, CustodianUserId);

    public void Transfer(AssetLocation to)
    {
        if (Status == AssetStatus.Disposed) throw new DomainException("asset_disposed", "The asset has been disposed of.");
        SetLocation(to);
    }

    /// <summary>Derecognises the asset (IAS 16.67). Returns the gain (negative for a loss).</summary>
    public decimal Dispose(DateOnly date, decimal proceeds)
    {
        EnsureStatus(AssetStatus.Active, "Only an active asset can be disposed of.");
        if (proceeds < 0) throw new DomainException("validation", "Proceeds cannot be negative.");
        if (date < InServiceDate) throw new DomainException("validation", "An asset cannot be disposed of before it came into use.");
        var gain = proceeds - CarryingAmount;
        DisposalDate = date;
        DisposalProceeds = proceeds;
        DisposalGain = gain;
        Status = AssetStatus.Disposed;
        return gain;
    }

    public static DateOnly MonthEnd(DateOnly date) => new DateOnly(date.Year, date.Month, 1).AddMonths(1).AddDays(-1);

    private static int MonthsBetween(DateOnly startMonth, DateOnly endMonth) =>
        (endMonth.Year - startMonth.Year) * 12 + endMonth.Month - startMonth.Month + 1;

    private void SetLocation(AssetLocation l)
    {
        BranchId = l.BranchId;
        CostCentreId = l.CostCentreId;
        DepartmentId = l.DepartmentId;
        ProjectId = l.ProjectId;
        Location = Guard.Optional(l.Location, "Location", 200);
        CustodianUserId = Guard.Optional(l.CustodianUserId, "Custodian", 100);
    }

    private void EnsureStatus(AssetStatus status, string message)
    {
        if (Status != status) throw new DomainException(Status == AssetStatus.Disposed ? "asset_disposed" : "asset_state", message);
    }
}

/// <summary>What a revaluation changed: accumulated depreciation and impairment eliminated, and the change in value split.</summary>
public sealed record AssetRevaluation(decimal Eliminated, decimal Change, decimal ToSurplus, decimal ToProfit);

/// <summary>
/// A movement in the register, kept for the movement schedule and the asset's history. Amounts are signed changes:
/// cost, accumulated depreciation, accumulated impairment and revaluation surplus.
/// </summary>
public sealed class AssetEvent : ITenantOwned
{
    private AssetEvent() { }

    public AssetEvent(Guid companyId, Guid assetId, AssetEventType type, DateOnly date, decimal cost, decimal depreciation, decimal impairment,
        decimal surplus, Guid? journalEntryId, string? notes, string userId, DateTimeOffset now)
    {
        Id = Guid.NewGuid();
        CompanyId = companyId;
        AssetId = assetId;
        Type = type;
        Date = date;
        CostChange = cost;
        DepreciationChange = depreciation;
        ImpairmentChange = impairment;
        SurplusChange = surplus;
        JournalEntryId = journalEntryId;
        Notes = notes;
        CreatedBy = userId;
        CreatedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public Guid AssetId { get; private set; }
    public AssetEventType Type { get; private set; }
    public DateOnly Date { get; private set; }
    public decimal CostChange { get; private set; }
    public decimal DepreciationChange { get; private set; }
    public decimal ImpairmentChange { get; private set; }
    public decimal SurplusChange { get; private set; }
    public Guid? JournalEntryId { get; private set; }
    public string? Notes { get; private set; }
    public string CreatedBy { get; private set; } = null!;
    public DateTimeOffset CreatedAt { get; private set; }
}
