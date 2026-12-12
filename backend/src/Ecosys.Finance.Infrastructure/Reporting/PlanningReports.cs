using Ecosys.Finance.Domain.Budgets;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Dimensions;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Domain.Periods;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Reporting;

public sealed record PeriodHeading(int Number, string Name, DateOnly StartDate, DateOnly EndDate);

/// <summary>
/// One account. Variance is actual less budget; it is favourable when income is above budget or expense below it.
/// </summary>
public sealed record BudgetVsActualRow(
    Guid AccountId, string Code, string Name, AccountType Type,
    IReadOnlyList<decimal> Budget, IReadOnlyList<decimal> Actual,
    decimal BudgetTotal, decimal ActualTotal, decimal Variance, decimal? VariancePercent, bool Favourable);

public sealed record BudgetVsActualTotals(decimal Budget, decimal Actual, decimal Variance, bool Favourable);

public sealed record BudgetVsActual(
    Guid BudgetId, string BudgetName, BudgetKind Kind, int Revision, string Currency,
    IReadOnlyList<PeriodHeading> Periods, int ThroughPeriod, LineFilter Filter,
    IReadOnlyList<BudgetVsActualRow> Income, IReadOnlyList<BudgetVsActualRow> Expenses,
    BudgetVsActualTotals TotalIncome, BudgetVsActualTotals TotalExpenses, BudgetVsActualTotals NetProfit);

/// <summary>
/// Actuals for periods ended by the date, the forecast for the rest; the outlook is their sum, compared with the
/// approved budget for the year.
/// </summary>
public sealed record RollingForecastRow(
    Guid AccountId, string Code, string Name, AccountType Type, IReadOnlyList<decimal> Amounts,
    decimal ActualToDate, decimal RemainingForecast, decimal Outlook, decimal Budget, decimal Variance, bool Favourable);

public sealed record RollingForecast(
    Guid ForecastId, string ForecastName, int Revision, Guid? BudgetId, DateOnly AsOf, int ActualPeriods, string Currency,
    IReadOnlyList<PeriodHeading> Periods, IReadOnlyList<RollingForecastRow> Rows,
    decimal IncomeOutlook, decimal ExpenseOutlook, decimal NetProfitOutlook, decimal NetProfitBudget);

public sealed record ProjectProfitabilityRow(
    Guid ProjectId, string Code, string Name, ProjectStatus? Status, Guid? CustomerId, decimal? ContractValue,
    decimal Revenue, decimal Costs, decimal Margin, decimal? MarginPercent, decimal? BilledPercent,
    decimal? BudgetedCosts, decimal? CostToBudgetPercent, decimal Committed, decimal Backlog, decimal? CostToBudgetWithCommittedPercent);

/// <summary>
/// Committed is open purchase orders for the project's cost; backlog is accepted quotations not yet invoiced. Both are as
/// at the report's end date and in base currency.
/// </summary>
public sealed record ProjectProfitability(DateOnly? From, DateOnly To, string Currency, IReadOnlyList<ProjectProfitabilityRow> Projects,
    decimal Revenue, decimal Costs, decimal Margin, decimal Committed, decimal Backlog);

public sealed class PlanningReports(FinanceDbContext db, CompanyContext companies, CommitmentReports commitments)
{
    public async Task<BudgetVsActual> BudgetVsActualAsync(Guid companyId, Guid budgetId, int? throughPeriod, LineFilter? filter, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var budget = await db.Budgets.AsNoTracking().SingleOrDefaultAsync(b => b.Id == budgetId && b.CompanyId == companyId, ct)
            ?? throw new NotFoundException("Budget", budgetId);
        var periods = await PeriodsAsync(companyId, budget.FiscalYearId, ct);
        var through = throughPeriod ?? periods.Count;
        if (through < 1 || through > periods.Count) throw new DomainException("validation", $"throughPeriod must be between 1 and {periods.Count}.");
        filter ??= LineFilter.None;
        var resolved = await filter.ResolveAsync(db, companyId, ct);

        var budgeted = new Dictionary<Guid, decimal[]>();
        foreach (var line in budget.Lines.Where(l => resolved.Matches(l.BranchId, l.CostCentreId, l.DepartmentId, l.ProjectId)))
        {
            var amounts = Slot(budgeted, line.AccountId, periods.Count);
            for (var i = 0; i < periods.Count; i++) amounts[i] += line.Amounts[i];
        }
        var actual = new Dictionary<Guid, decimal[]>();
        foreach (var row in await ProfitAndLossActuals.QueryAsync(db, companyId, periods[0].StartDate, periods[^1].EndDate, ct, resolved))
            Slot(actual, row.AccountId, periods.Count)[periods.FindIndex(p => p.Contains(row.Date))] += row.Amount;

        var ids = budgeted.Keys.Union(actual.Keys).ToList();
        var accounts = await db.Accounts.AsNoTracking().Where(a => ids.Contains(a.Id)).ToListAsync(ct);
        var rows = accounts.OrderBy(a => a.Code).Select(a =>
        {
            var b = budgeted.GetValueOrDefault(a.Id) ?? new decimal[periods.Count];
            var x = actual.GetValueOrDefault(a.Id) ?? new decimal[periods.Count];
            var bt = b.Take(through).Sum();
            var at = x.Take(through).Sum();
            var variance = at - bt;
            return new BudgetVsActualRow(a.Id, a.Code, a.Name, a.Type, b, x, bt, at, variance,
                bt == 0 ? null : Math.Round(variance / Math.Abs(bt) * 100, 1), IsFavourable(a.Type, variance));
        }).Where(r => r.BudgetTotal != 0 || r.ActualTotal != 0 || r.Budget.Any(v => v != 0)).ToList();

        var income = rows.Where(r => r.Type == AccountType.Revenue).ToList();
        var expenses = rows.Where(r => r.Type == AccountType.Expense).ToList();
        var totalIncome = Total(income, AccountType.Revenue);
        var totalExpenses = Total(expenses, AccountType.Expense);
        var net = new BudgetVsActualTotals(totalIncome.Budget - totalExpenses.Budget, totalIncome.Actual - totalExpenses.Actual,
            totalIncome.Variance - totalExpenses.Variance, totalIncome.Variance - totalExpenses.Variance >= 0);
        return new BudgetVsActual(budget.Id, budget.Name, budget.Kind, budget.Revision, company.BaseCurrency, Headings(periods), through, filter,
            income, expenses, totalIncome, totalExpenses, net);
    }

    public async Task<RollingForecast> RollingForecastAsync(Guid companyId, Guid forecastId, DateOnly asOf, Guid? budgetId, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var forecast = await db.Budgets.AsNoTracking().SingleOrDefaultAsync(b => b.Id == forecastId && b.CompanyId == companyId, ct)
            ?? throw new NotFoundException("Forecast", forecastId);
        var periods = await PeriodsAsync(companyId, forecast.FiscalYearId, ct);
        var closed = periods.Count(p => p.EndDate <= asOf);

        Budget? budget;
        if (budgetId is { } id)
        {
            budget = await db.Budgets.AsNoTracking().SingleOrDefaultAsync(b => b.Id == id && b.CompanyId == companyId, ct) ?? throw new NotFoundException("Budget", id);
        }
        else
        {
            budget = await db.Budgets.AsNoTracking()
                .Where(b => b.CompanyId == companyId && b.FiscalYearId == forecast.FiscalYearId && b.Kind == BudgetKind.Budget && b.Status == BudgetStatus.Approved)
                .OrderByDescending(b => b.ApprovedAt).FirstOrDefaultAsync(ct);
        }

        var planned = new Dictionary<Guid, decimal[]>();
        foreach (var line in forecast.Lines)
        {
            var amounts = Slot(planned, line.AccountId, periods.Count);
            for (var i = 0; i < periods.Count; i++) amounts[i] += line.Amounts[i];
        }
        var actual = new Dictionary<Guid, decimal[]>();
        if (closed > 0)
        {
            foreach (var row in await ProfitAndLossActuals.QueryAsync(db, companyId, periods[0].StartDate, periods[closed - 1].EndDate, ct))
                Slot(actual, row.AccountId, periods.Count)[periods.FindIndex(p => p.Contains(row.Date))] += row.Amount;
        }
        var budgeted = budget?.Lines.GroupBy(l => l.AccountId).ToDictionary(g => g.Key, g => g.Sum(l => l.Total)) ?? [];

        var ids = planned.Keys.Union(actual.Keys).Union(budgeted.Keys).ToList();
        var accounts = await db.Accounts.AsNoTracking().Where(a => ids.Contains(a.Id)).ToListAsync(ct);
        var rows = accounts.OrderBy(a => a.Code).Select(a =>
        {
            var p = planned.GetValueOrDefault(a.Id) ?? new decimal[periods.Count];
            var x = actual.GetValueOrDefault(a.Id) ?? new decimal[periods.Count];
            var amounts = Enumerable.Range(0, periods.Count).Select(i => i < closed ? x[i] : p[i]).ToList();
            var toDate = amounts.Take(closed).Sum();
            var remaining = amounts.Skip(closed).Sum();
            var b = budgeted.GetValueOrDefault(a.Id);
            var variance = toDate + remaining - b;
            return new RollingForecastRow(a.Id, a.Code, a.Name, a.Type, amounts, toDate, remaining, toDate + remaining, b, variance, IsFavourable(a.Type, variance));
        }).Where(r => r.Type is AccountType.Revenue or AccountType.Expense).ToList();

        var incomeOutlook = rows.Where(r => r.Type == AccountType.Revenue).Sum(r => r.Outlook);
        var expenseOutlook = rows.Where(r => r.Type == AccountType.Expense).Sum(r => r.Outlook);
        var netBudget = rows.Where(r => r.Type == AccountType.Revenue).Sum(r => r.Budget) - rows.Where(r => r.Type == AccountType.Expense).Sum(r => r.Budget);
        return new RollingForecast(forecast.Id, forecast.Name, forecast.Revision, budget?.Id, asOf, closed, company.BaseCurrency, Headings(periods), rows,
            incomeOutlook, expenseOutlook, incomeOutlook - expenseOutlook, netBudget);
    }

    /// <summary>
    /// Revenue and costs posted to each project (and its sub-projects), the margin, how much of the contract has been
    /// billed, and costs against the approved budgets that name the project.
    /// </summary>
    public async Task<ProjectProfitability> ProjectProfitabilityAsync(Guid companyId, DateOnly? from, DateOnly to, Guid? projectId, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var projects = await db.Dimensions.AsNoTracking().Where(d => d.CompanyId == companyId && d.Type == DimensionType.Project).ToListAsync(ct);
        if (projectId is { } only && projects.All(p => p.Id != only)) throw new NotFoundException("Project", only);

        var rows = await ProfitAndLossActuals.QueryAsync(db, companyId, from ?? DateOnly.MinValue, to, ct,
            new ResolvedLineFilter(null, null, null, projects.Select(p => p.Id).ToList()));
        var approved = await db.Budgets.AsNoTracking()
            .Where(b => b.CompanyId == companyId && b.Kind == BudgetKind.Budget && b.Status == BudgetStatus.Approved).ToListAsync(ct);
        var open = await commitments.OpenByProjectAsync(companyId, to, ct);
        var expenseAccounts = (await db.Accounts.AsNoTracking().Where(a => a.CompanyId == companyId && a.Type == AccountType.Expense).Select(a => a.Id).ToListAsync(ct)).ToHashSet();

        List<Guid> Tree(Guid root)
        {
            var ids = new List<Guid> { root };
            for (var i = 0; i < ids.Count; i++) ids.AddRange(projects.Where(p => p.ParentId == ids[i] && !ids.Contains(p.Id)).Select(p => p.Id));
            return ids;
        }

        var result = projects.Where(p => projectId is null || p.Id == projectId).OrderBy(p => p.Code).Select(p =>
        {
            var tree = Tree(p.Id);
            var mine = rows.Where(r => r.ProjectId is { } id && tree.Contains(id)).ToList();
            var revenue = mine.Where(r => r.Type == AccountType.Revenue).Sum(r => r.Amount);
            var costs = mine.Where(r => r.Type == AccountType.Expense).Sum(r => r.Amount);
            var budgeted = approved.SelectMany(b => b.Lines).Where(l => l.ProjectId is { } id && tree.Contains(id) && expenseAccounts.Contains(l.AccountId)).Sum(l => l.Total);
            // A project approved in Projects carries its own cost budget; a finance budget naming the project takes precedence.
            if (budgeted == 0 && p.EstimatedTotalCost is > 0) budgeted = p.EstimatedTotalCost.Value;
            var committed = tree.Sum(id => open.GetValueOrDefault(id).Committed);
            var backlog = tree.Sum(id => open.GetValueOrDefault(id).Backlog);
            return new ProjectProfitabilityRow(p.Id, p.Code, p.Name, p.ProjectStatus, p.CustomerId, p.ContractValue, revenue, costs, revenue - costs,
                revenue == 0 ? null : Math.Round((revenue - costs) / revenue * 100, 1),
                p.ContractValue is > 0 ? Math.Round(revenue / p.ContractValue.Value * 100, 1) : null,
                budgeted == 0 ? null : budgeted,
                budgeted == 0 ? null : Math.Round(costs / budgeted * 100, 1),
                committed, backlog,
                budgeted == 0 ? null : Math.Round((costs + committed) / budgeted * 100, 1));
        }).Where(r => projectId is not null || r.Revenue != 0 || r.Costs != 0 || r.ContractValue is not null || r.BudgetedCosts is not null
            || r.Committed != 0 || r.Backlog != 0).ToList();

        // Sub-projects are included in their parents; total only the top level so nothing counts twice.
        var top = result.Where(r => projects.Single(p => p.Id == r.ProjectId).ParentId is not { } parent || result.All(x => x.ProjectId != parent)).ToList();
        return new ProjectProfitability(from, to, company.BaseCurrency, result, top.Sum(r => r.Revenue), top.Sum(r => r.Costs), top.Sum(r => r.Margin),
            top.Sum(r => r.Committed), top.Sum(r => r.Backlog));
    }

    private static bool IsFavourable(AccountType type, decimal variance) => type == AccountType.Revenue ? variance >= 0 : variance <= 0;

    private static BudgetVsActualTotals Total(List<BudgetVsActualRow> rows, AccountType type)
    {
        var b = rows.Sum(r => r.BudgetTotal);
        var a = rows.Sum(r => r.ActualTotal);
        return new BudgetVsActualTotals(b, a, a - b, IsFavourable(type, a - b));
    }

    private static decimal[] Slot(Dictionary<Guid, decimal[]> map, Guid key, int count)
    {
        if (!map.TryGetValue(key, out var amounts)) map[key] = amounts = new decimal[count];
        return amounts;
    }

    private static List<PeriodHeading> Headings(List<AccountingPeriod> periods) =>
        periods.Select((p, i) => new PeriodHeading(i + 1, p.Name, p.StartDate, p.EndDate)).ToList();

    private async Task<List<AccountingPeriod>> PeriodsAsync(Guid companyId, Guid fiscalYearId, CancellationToken ct)
    {
        var periods = await db.AccountingPeriods.AsNoTracking().Where(p => p.CompanyId == companyId && p.FiscalYearId == fiscalYearId)
            .OrderBy(p => p.StartDate).ToListAsync(ct);
        return periods.Count > 0 ? periods : throw new NotFoundException("Fiscal year", fiscalYearId);
    }
}
