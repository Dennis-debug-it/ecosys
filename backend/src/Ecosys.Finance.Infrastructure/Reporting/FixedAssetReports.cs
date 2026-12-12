using Ecosys.Finance.Domain.Assets;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Reporting;

public sealed record AssetRegisterRow(
    Guid AssetId, string Number, string Name, string Category, DateOnly InServiceDate, string? Location, Guid? BranchId, Guid? CostCentreId,
    decimal Cost, decimal AccumulatedDepreciation, decimal AccumulatedImpairment, decimal CarryingAmount, decimal RevaluationSurplus, bool Disposed);

public sealed record AssetRegister(DateOnly AsOf, string Currency, IReadOnlyList<AssetRegisterRow> Assets,
    decimal Cost, decimal AccumulatedDepreciation, decimal AccumulatedImpairment, decimal CarryingAmount);

/// <summary>The IAS 16.73(e) reconciliation of cost and accumulated depreciation for one category.</summary>
public sealed record AssetMovementRow(
    Guid CategoryId, string Code, string Name,
    decimal OpeningCost, decimal Additions, decimal RevaluationOfCost, decimal DisposalsCost, decimal ClosingCost,
    decimal OpeningDepreciation, decimal Charge, decimal Impairment, decimal RevaluationOfDepreciation, decimal DisposalsDepreciation, decimal ClosingDepreciation,
    decimal OpeningCarrying, decimal ClosingCarrying);

public sealed record AssetMovementSchedule(DateOnly From, DateOnly To, string Currency, IReadOnlyList<AssetMovementRow> Categories, AssetMovementRow Total);

public sealed record AssetLedgerCheck(Guid AccountId, string Code, string Name, string Measure, decimal Register, decimal Ledger, decimal Difference);

public sealed record AssetReconciliation(DateOnly AsOf, IReadOnlyList<AssetLedgerCheck> Accounts, bool Reconciled);

public sealed record CapitalAllowanceRow(
    Guid AssetId, string Number, string Name, string Category, decimal RatePercent, DepreciationMethod Method,
    decimal OpeningValue, decimal Additions, decimal Allowance, decimal DisposalProceeds, decimal BalancingCharge, decimal ClosingValue,
    decimal CarryingAmount, decimal TemporaryDifference);

/// <summary>
/// Wear and tear for a year of income, with the difference between carrying amount and tax written down value and the
/// deferred tax on it at the rate given (IAS 12).
/// </summary>
public sealed record CapitalAllowanceSchedule(
    Guid FiscalYearId, DateOnly YearStart, DateOnly YearEnd, string Currency, IReadOnlyList<CapitalAllowanceRow> Assets,
    decimal Allowances, decimal BalancingCharges, decimal ClosingValue, decimal CarryingAmount, decimal TemporaryDifference,
    decimal TaxRatePercent, decimal DeferredTaxLiability);

public sealed record AssetMaintenanceRow(
    Guid AssetId, string Number, string Name, string Category, string? TagNumber, decimal Maintenance, int Jobs, DateOnly? LastMaintained,
    decimal Depreciation, decimal CostOfOwnership, decimal CarryingAmount, decimal? MaintenanceToCarryingPercent);

/// <summary>
/// Maintenance recorded against each asset (from CMMS) and depreciation for the same dates: what the asset cost to keep in
/// use. Maintenance whose journal was reversed is left out. Assets with neither are left out.
/// </summary>
public sealed record AssetMaintenanceReport(DateOnly From, DateOnly To, string Currency, IReadOnlyList<AssetMaintenanceRow> Assets,
    decimal Maintenance, decimal Depreciation, decimal CostOfOwnership);

public sealed class FixedAssetReports(FinanceDbContext db, CompanyContext companies)
{
    public async Task<AssetMaintenanceReport> MaintenanceAsync(Guid companyId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (to < from) throw new DomainException("validation", "The end date is before the start date.");
        var company = await companies.GetAsync(companyId, ct);
        var maintenance = await db.AssetMaintenance.AsNoTracking()
            .Where(m => m.CompanyId == companyId && m.Date >= from && m.Date <= to && !db.JournalEntries.Any(j => j.ReversesJournalId == m.JournalId))
            .GroupBy(m => m.AssetId)
            .Select(g => new { g.Key, Amount = g.Sum(m => m.Amount), Jobs = g.Select(m => m.Reference).Distinct().Count(), Last = g.Max(m => m.Date) })
            .ToDictionaryAsync(x => x.Key, ct);
        var depreciation = await db.AssetEvents.AsNoTracking()
            .Where(e => e.CompanyId == companyId && e.Type == AssetEventType.Depreciation && e.Date >= from && e.Date <= to)
            .GroupBy(e => e.AssetId)
            .ToDictionaryAsync(g => g.Key, g => g.Sum(e => e.DepreciationChange), ct);
        var ids = maintenance.Keys.Union(depreciation.Keys).ToList();
        var assets = await db.FixedAssets.AsNoTracking().Where(a => ids.Contains(a.Id)).ToListAsync(ct);
        var categories = await db.AssetCategories.AsNoTracking().Where(c => c.CompanyId == companyId).ToDictionaryAsync(c => c.Id, c => c.Code, ct);
        var totals = await TotalsAsync(companyId, null, to, ct);

        var rows = assets.Select(a =>
        {
            var m = maintenance.GetValueOrDefault(a.Id);
            var dep = depreciation.GetValueOrDefault(a.Id);
            var t = totals.GetValueOrDefault(a.Id);
            var carrying = t.Cost - t.Depreciation - t.Impairment;
            var spent = m?.Amount ?? 0m;
            return new AssetMaintenanceRow(a.Id, a.Number!, a.Name, categories[a.CategoryId], a.TagNumber, spent, m?.Jobs ?? 0, m?.Last,
                dep, spent + dep, carrying, carrying > 0 && spent > 0 ? Math.Round(spent / carrying * 100, 1) : null);
        }).Where(r => r.Maintenance != 0 || r.Depreciation != 0).OrderByDescending(r => r.CostOfOwnership).ThenBy(r => r.Number).ToList();
        return new AssetMaintenanceReport(from, to, company.BaseCurrency, rows, rows.Sum(r => r.Maintenance), rows.Sum(r => r.Depreciation),
            rows.Sum(r => r.CostOfOwnership));
    }

    public async Task<AssetRegister> RegisterAsync(Guid companyId, DateOnly asOf, Guid? categoryId, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var assets = await db.FixedAssets.AsNoTracking()
            .Where(a => a.CompanyId == companyId && a.Status != AssetStatus.Draft && a.AcquisitionDate <= asOf && (categoryId == null || a.CategoryId == categoryId))
            .ToListAsync(ct);
        var categories = await db.AssetCategories.AsNoTracking().Where(c => c.CompanyId == companyId).ToDictionaryAsync(c => c.Id, c => c.Code, ct);
        var totals = await TotalsAsync(companyId, null, asOf, ct);
        var rows = assets
            .Where(a => a.DisposalDate is null || a.DisposalDate > asOf)
            .Select(a =>
            {
                var t = totals.GetValueOrDefault(a.Id);
                return new AssetRegisterRow(a.Id, a.Number!, a.Name, categories[a.CategoryId], a.InServiceDate, a.Location, a.BranchId, a.CostCentreId,
                    t.Cost, t.Depreciation, t.Impairment, t.Cost - t.Depreciation - t.Impairment, t.Surplus, false);
            })
            .OrderBy(r => r.Category).ThenBy(r => r.Number).ToList();
        return new AssetRegister(asOf, company.BaseCurrency, rows, rows.Sum(r => r.Cost), rows.Sum(r => r.AccumulatedDepreciation),
            rows.Sum(r => r.AccumulatedImpairment), rows.Sum(r => r.CarryingAmount));
    }

    public async Task<AssetMovementSchedule> MovementsAsync(Guid companyId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (from > to) throw new DomainException("validation", "The start date must not be after the end date.");
        var company = await companies.GetAsync(companyId, ct);
        var events = await (
                from e in db.AssetEvents.AsNoTracking()
                join a in db.FixedAssets on e.AssetId equals a.Id
                where e.CompanyId == companyId && e.Date <= to
                select new Movement(a.CategoryId, e.Type, e.Date, e.CostChange, e.DepreciationChange, e.ImpairmentChange))
            .ToListAsync(ct);
        var categories = await db.AssetCategories.AsNoTracking().Where(c => c.CompanyId == companyId).OrderBy(c => c.Code).ToListAsync(ct);

        AssetMovementRow Row(Guid id, string code, string name, IEnumerable<Movement> source)
        {
            var list = source.ToList();
            var before = list.Where(e => e.Date < from).ToList();
            var during = list.Where(e => e.Date >= from).ToList();
            static decimal Sum(IEnumerable<Movement> xs, Func<Movement, decimal> f) => xs.Sum(f);
            var openingCost = Sum(before, e => e.CostChange);
            var openingDep = Sum(before, e => e.DepreciationChange + e.ImpairmentChange);
            decimal Of(AssetEventType t, Func<Movement, decimal> f) => Sum(during.Where(e => e.Type == t), f);
            var additions = Of(AssetEventType.Acquisition, e => e.CostChange);
            var revalCost = Of(AssetEventType.Revaluation, e => e.CostChange);
            var disposalsCost = Of(AssetEventType.Disposal, e => e.CostChange);
            // Depreciation brought in with migrated assets counts as an addition to accumulated depreciation.
            var charge = Of(AssetEventType.Depreciation, e => e.DepreciationChange) + Of(AssetEventType.Acquisition, e => e.DepreciationChange);
            var impairment = Of(AssetEventType.Impairment, e => e.ImpairmentChange);
            var revalDep = Of(AssetEventType.Revaluation, e => e.DepreciationChange + e.ImpairmentChange);
            var disposalsDep = Of(AssetEventType.Disposal, e => e.DepreciationChange + e.ImpairmentChange);
            var closingCost = openingCost + additions + revalCost + disposalsCost;
            var closingDep = openingDep + charge + impairment + revalDep + disposalsDep;
            return new AssetMovementRow(id, code, name, openingCost, additions, revalCost, disposalsCost, closingCost,
                openingDep, charge, impairment, revalDep, disposalsDep, closingDep, openingCost - openingDep, closingCost - closingDep);
        }

        var rows = categories.Select(c => Row(c.Id, c.Code, c.Name, events.Where(e => e.CategoryId == c.Id)))
            .Where(r => r.OpeningCost != 0 || r.ClosingCost != 0 || r.Additions != 0).ToList();
        return new AssetMovementSchedule(from, to, company.BaseCurrency, rows, Row(Guid.Empty, "TOTAL", "Total", events));
    }

    /// <summary>The register against the general ledger, account by account.</summary>
    public async Task<AssetReconciliation> ReconcileAsync(Guid companyId, DateOnly asOf, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var categories = await db.AssetCategories.AsNoTracking().Where(c => c.CompanyId == companyId).ToListAsync(ct);
        var register = await RegisterAsync(companyId, asOf, null, ct);
        var byCategory = (await db.FixedAssets.AsNoTracking().Where(a => a.CompanyId == companyId).Select(a => new { a.Id, a.CategoryId }).ToListAsync(ct))
            .ToDictionary(a => a.Id, a => a.CategoryId);

        var costs = new Dictionary<Guid, decimal>();
        var depreciation = new Dictionary<Guid, decimal>();
        foreach (var c in categories)
        {
            costs.TryAdd(c.CostAccountId, 0);
            depreciation.TryAdd(c.AccumulatedDepreciationAccountId, 0);
        }
        foreach (var row in register.Assets)
        {
            var c = categories.Single(x => x.Id == byCategory[row.AssetId]);
            costs[c.CostAccountId] += row.Cost;
            depreciation[c.AccumulatedDepreciationAccountId] += row.AccumulatedDepreciation + row.AccumulatedImpairment;
        }

        var ids = costs.Keys.Concat(depreciation.Keys).Distinct().ToList();
        var balances = await (
                from l in db.JournalLines
                join j in db.JournalEntries on l.JournalEntryId equals j.Id
                where j.CompanyId == companyId && j.Status == JournalStatus.Posted && j.EntryDate <= asOf && ids.Contains(l.AccountId)
                group l by l.AccountId into g
                select new { AccountId = g.Key, Net = g.Sum(l => l.BaseDebit - l.BaseCredit) })
            .ToDictionaryAsync(x => x.AccountId, x => x.Net, ct);
        var accounts = await db.Accounts.AsNoTracking().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);

        var checks = costs.Select(c => Check(c.Key, "Cost", c.Value, balances.GetValueOrDefault(c.Key)))
            .Concat(depreciation.Select(d => Check(d.Key, "Accumulated depreciation and impairment", d.Value, -balances.GetValueOrDefault(d.Key))))
            .OrderBy(c => c.Code).ToList();
        return new AssetReconciliation(asOf, checks, checks.All(c => c.Difference == 0));

        AssetLedgerCheck Check(Guid id, string measure, decimal reg, decimal ledger) =>
            new(id, accounts[id].Code, accounts[id].Name, measure, reg, ledger, ledger - reg);
    }

    public async Task<CapitalAllowanceSchedule> CapitalAllowancesAsync(Guid companyId, Guid fiscalYearId, decimal taxRatePercent, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var decimals = (await companies.CurrenciesAsync(company, ct)).BaseDecimals;
        var years = await db.FiscalYears.AsNoTracking().Where(y => y.CompanyId == companyId).OrderBy(y => y.StartDate)
            .Select(y => new { y.Id, y.StartDate, y.EndDate }).ToListAsync(ct);
        var year = years.SingleOrDefault(y => y.Id == fiscalYearId) ?? throw new NotFoundException("Fiscal year", fiscalYearId);
        var windows = years.Select(y => (y.StartDate, y.EndDate)).ToList();
        var assets = await db.FixedAssets.AsNoTracking().Where(a => a.CompanyId == companyId && a.Status != AssetStatus.Draft && a.InServiceDate <= year.EndDate)
            .ToListAsync(ct);
        var categories = await db.AssetCategories.AsNoTracking().Where(c => c.CompanyId == companyId).ToDictionaryAsync(c => c.Id, ct);
        var register = (await RegisterAsync(companyId, year.EndDate, null, ct)).Assets.ToDictionary(r => r.AssetId, r => r.CarryingAmount);

        var rows = new List<CapitalAllowanceRow>();
        foreach (var asset in assets.OrderBy(a => a.Number))
        {
            var category = categories[asset.CategoryId];
            var entry = CapitalAllowances.Schedule(asset, category, windows, year.EndDate, decimals).SingleOrDefault(y => y.YearStart == year.StartDate);
            if (entry is null) continue;
            var carrying = register.GetValueOrDefault(asset.Id);
            rows.Add(new CapitalAllowanceRow(asset.Id, asset.Number!, asset.Name, category.Code, category.TaxRatePercent, category.TaxMethod,
                entry.OpeningValue, entry.Additions, entry.Allowance, entry.DisposalProceeds, entry.BalancingCharge, entry.ClosingValue,
                carrying, carrying - entry.ClosingValue));
        }
        var difference = rows.Sum(r => r.TemporaryDifference);
        return new CapitalAllowanceSchedule(year.Id, year.StartDate, year.EndDate, company.BaseCurrency, rows, rows.Sum(r => r.Allowance),
            rows.Sum(r => r.BalancingCharge), rows.Sum(r => r.ClosingValue), rows.Sum(r => r.CarryingAmount), difference, taxRatePercent,
            Money.Round(difference * taxRatePercent / 100m, decimals));
    }

    private sealed record Movement(Guid CategoryId, AssetEventType Type, DateOnly Date, decimal CostChange, decimal DepreciationChange, decimal ImpairmentChange);

    private readonly record struct Totals(decimal Cost, decimal Depreciation, decimal Impairment, decimal Surplus);

    private async Task<Dictionary<Guid, Totals>> TotalsAsync(Guid companyId, DateOnly? from, DateOnly to, CancellationToken ct) =>
        await db.AssetEvents.AsNoTracking()
            .Where(e => e.CompanyId == companyId && e.Date <= to && (from == null || e.Date >= from))
            .GroupBy(e => e.AssetId)
            .Select(g => new { g.Key, Cost = g.Sum(e => e.CostChange), Dep = g.Sum(e => e.DepreciationChange), Imp = g.Sum(e => e.ImpairmentChange), Sur = g.Sum(e => e.SurplusChange) })
            .ToDictionaryAsync(x => x.Key, x => new Totals(x.Cost, x.Dep, x.Imp, x.Sur), ct);
}
