using System.Globalization;
using Ecosys.Finance.Domain.Budgets;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Dimensions;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Domain.Periods;
using Ecosys.Finance.Domain.Setup;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services.Planning;

/// <summary>
/// A budget line as requested: either the amount for each period, or an annual amount spread evenly (the rounding
/// difference goes to the last period).
/// </summary>
public sealed record BudgetLineRequest(
    Guid AccountId,
    IReadOnlyList<decimal>? Amounts = null,
    decimal? Annual = null,
    Guid? BranchId = null,
    Guid? CostCentreId = null,
    Guid? DepartmentId = null,
    Guid? ProjectId = null);

/// <summary>
/// SeedFromFiscalYearId starts the lines from that year's actual income and expenses, period by period, increased by
/// GrowthPercent. Lines given as well are added on top.
/// </summary>
public sealed record BudgetRequest(
    Guid FiscalYearId,
    BudgetKind Kind,
    string Name,
    string? Notes = null,
    IReadOnlyList<BudgetLineRequest>? Lines = null,
    Guid? SeedFromFiscalYearId = null,
    decimal GrowthPercent = 0m);

public sealed record BudgetUpdateRequest(string Name, string? Notes, IReadOnlyList<BudgetLineRequest> Lines);

public sealed class BudgetService(
    FinanceDbContext db,
    CompanyContext companies,
    ICurrentUser user,
    TimeProvider clock,
    Messaging.Notifier notifier)
{
    public async Task<List<Budget>> ListAsync(Guid companyId, Guid? fiscalYearId, BudgetKind? kind, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var query = db.Budgets.AsNoTracking().Where(b => b.CompanyId == companyId);
        if (fiscalYearId is { } fy) query = query.Where(b => b.FiscalYearId == fy);
        if (kind is { } k) query = query.Where(b => b.Kind == k);
        return await query.OrderByDescending(b => b.CreatedAt).Take(200).ToListAsync(ct);
    }

    public async Task<Budget> GetAsync(Guid companyId, Guid id, CancellationToken ct) =>
        await db.Budgets.SingleOrDefaultAsync(b => b.Id == id && b.CompanyId == companyId, ct)
        ?? throw new NotFoundException("Budget", id);

    public async Task<Budget> CreateAsync(Guid companyId, BudgetRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var periods = await PeriodsAsync(companyId, request.FiscalYearId, ct);
        var budget = Budget.Create(companyId, request.FiscalYearId, request.Kind, request.Name, periods.Count, request.Notes, user.UserId, clock.GetUtcNow());
        var decimals = (await companies.CurrenciesAsync(company, ct)).BaseDecimals;

        var lines = new List<BudgetLine>();
        if (request.SeedFromFiscalYearId is { } seed)
            lines.AddRange(await SeedAsync(companyId, seed, periods.Count, request.GrowthPercent, decimals, ct));
        var requested = await ResolveLinesAsync(companyId, request.Lines ?? [], periods.Count, decimals, ct);
        foreach (var line in requested)
        {
            var i = lines.FindIndex(l => l.Key == line.Key);
            if (i < 0) lines.Add(line);
            else lines[i] = lines[i] with { Amounts = lines[i].Amounts.Zip(line.Amounts, (a, b) => a + b).ToList() };
        }
        budget.SetLines(lines, decimals);
        db.Budgets.Add(budget);
        await db.SaveChangesAsync(ct);
        return budget;
    }

    public async Task<Budget> UpdateAsync(Guid companyId, Guid id, BudgetUpdateRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var budget = await GetAsync(companyId, id, ct);
        budget.Update(request.Name, request.Notes);
        var decimals = (await companies.CurrenciesAsync(company, ct)).BaseDecimals;
        budget.SetLines(await ResolveLinesAsync(companyId, request.Lines, budget.PeriodCount, decimals, ct), decimals);
        await db.SaveChangesAsync(ct);
        return budget;
    }

    /// <summary>
    /// Replaces the lines from a CSV with columns account_code, then optional branch_code, cost_centre, department and
    /// project (codes), then either one column per period (p1 … p12) or annual.
    /// </summary>
    public async Task<Budget> ImportLinesAsync(Guid companyId, Guid id, string csv, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var budget = await GetAsync(companyId, id, ct);
        budget.EnsureDraft();
        var rows = Csv.ReadRows(csv);
        if (rows.Count < 2) throw new DomainException("validation", "The file has a heading row but no data.");
        var header = rows[0].Select(h => h.Trim().ToLowerInvariant().Replace(' ', '_')).ToList();
        int Col(string name) => header.IndexOf(name);
        if (Col("account_code") < 0) throw new DomainException("validation", "Missing column: account_code.");
        var periodCols = Enumerable.Range(1, budget.PeriodCount).Select(n => Col($"p{n}")).ToList();
        var annualCol = Col("annual");
        if (annualCol < 0 && periodCols.Any(c => c < 0))
            throw new DomainException("validation", $"Give either an annual column or columns p1 to p{budget.PeriodCount}.");

        var accounts = await db.Accounts.AsNoTracking().Where(a => a.CompanyId == companyId).ToDictionaryAsync(a => a.Code, a => a.Id, ct);
        var branches = await db.Branches.AsNoTracking().Where(b => b.CompanyId == companyId).ToDictionaryAsync(b => b.Code, b => b.Id, ct);
        var dims = await db.Dimensions.AsNoTracking().Where(d => d.CompanyId == companyId).ToListAsync(ct);
        var requests = new List<BudgetLineRequest>();
        var errors = new List<string>();
        for (var r = 1; r < rows.Count; r++)
        {
            var cells = rows[r];
            if (cells.All(string.IsNullOrWhiteSpace)) continue;
            string? Cell(int c) => c >= 0 && c < cells.Count && !string.IsNullOrWhiteSpace(cells[c]) ? cells[c].Trim() : null;
            try
            {
                var code = Cell(Col("account_code")) ?? throw new DomainException("validation", "account_code is required.");
                var account = accounts.TryGetValue(code, out var a) ? a : throw new DomainException("validation", $"Account {code} does not exist.");
                Guid? Dim(string column, DimensionType type) => Cell(Col(column)) is { } c
                    ? dims.FirstOrDefault(d => d.Type == type && d.Code == c.ToUpperInvariant())?.Id ?? throw new DomainException("validation", $"{column} {c} does not exist.")
                    : null;
                Guid? branch = Cell(Col("branch_code")) is { } b ? branches.TryGetValue(b, out var bid) ? bid : throw new DomainException("validation", $"Branch {b} does not exist.") : null;
                var amounts = annualCol >= 0 && Cell(annualCol) is { } annual
                    ? null
                    : periodCols.Select(c => Csv.Amount(Cell(c)) ?? 0m).ToList();
                requests.Add(new BudgetLineRequest(account, amounts, amounts is null ? Csv.Amount(Cell(annualCol)) : null, branch,
                    Dim("cost_centre", DimensionType.CostCentre), Dim("department", DimensionType.Department), Dim("project", DimensionType.Project)));
            }
            catch (Exception ex) when (ex is DomainException or FormatException)
            {
                errors.Add($"Row {r + 1}: {ex.Message}");
                if (errors.Count >= 50) break;
            }
        }
        if (errors.Count > 0) throw new DomainException("import_invalid", string.Join(" ", errors));

        var decimals = (await companies.CurrenciesAsync(company, ct)).BaseDecimals;
        budget.SetLines(await ResolveLinesAsync(companyId, requests, budget.PeriodCount, decimals, ct), decimals);
        await db.SaveChangesAsync(ct);
        return budget;
    }

    public async Task<Budget> SubmitAsync(Guid companyId, Guid id, CancellationToken ct)
    {
        var budget = await GetAsync(companyId, id, ct);
        budget.Submit(user.UserId, clock.GetUtcNow());
        notifier.ToAudience(companyId, Messaging.Audiences.BudgetApprovers, "Budget", $"{budget.Kind} awaiting approval", $"{budget.Name}, revision {budget.Revision}", Link(budget));
        await db.SaveChangesAsync(ct);
        return budget;
    }

    public async Task<Budget> ReturnAsync(Guid companyId, Guid id, string reason, CancellationToken ct)
    {
        var budget = await GetAsync(companyId, id, ct);
        var submitter = budget.SubmittedBy;
        budget.Return(reason);
        if (submitter is not null) notifier.ToUser(companyId, submitter, "Budget", $"{budget.Kind} returned", reason, Link(budget));
        await db.SaveChangesAsync(ct);
        return budget;
    }

    /// <summary>Approves it, and supersedes the version it revises (or any other approved one of the same name and year).</summary>
    public async Task<Budget> ApproveAsync(Guid companyId, Guid id, CancellationToken ct)
    {
        var budget = await GetAsync(companyId, id, ct);
        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        budget.Approve(user.UserId, now);
        var previous = await db.Budgets.Where(b => b.CompanyId == companyId && b.Id != id && b.FiscalYearId == budget.FiscalYearId
                                                    && b.Kind == budget.Kind && b.Name == budget.Name && b.Status == BudgetStatus.Approved)
            .ToListAsync(ct);
        if (previous.Count > 0)
        {
            // The partial unique index allows one approved version per name: write the supersession first.
            var approval = db.Entry(budget);
            approval.State = EntityState.Unchanged;
            foreach (var p in previous) p.Supersede(now);
            await db.SaveChangesAsync(ct);
            approval.State = EntityState.Modified;
        }
        notifier.ToUser(companyId, budget.CreatedBy, "Budget", $"{budget.Kind} approved", $"{budget.Name}, revision {budget.Revision}", Link(budget));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return budget;
    }

    public async Task<Budget> ReviseAsync(Guid companyId, Guid id, CancellationToken ct)
    {
        var budget = await GetAsync(companyId, id, ct);
        if (await db.Budgets.AnyAsync(b => b.CompanyId == companyId && b.RevisionOf == id && (b.Status == BudgetStatus.Draft || b.Status == BudgetStatus.Submitted), ct))
            throw new ConflictException("revision_open", "A revision of this version is already in progress.");
        var revision = budget.Revise(user.UserId, clock.GetUtcNow());
        db.Budgets.Add(revision);
        await db.SaveChangesAsync(ct);
        return revision;
    }

    public async Task DeleteAsync(Guid companyId, Guid id, CancellationToken ct)
    {
        var budget = await GetAsync(companyId, id, ct);
        budget.EnsureDraft();
        db.Budgets.Remove(budget);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// A forecast revision whose periods ending on or before the date hold the actual results, so the forecast for the
    /// rest of the year can be revised on top of what has happened.
    /// </summary>
    public async Task<Budget> RollForwardAsync(Guid companyId, Guid id, DateOnly actualsThrough, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var source = await GetAsync(companyId, id, ct);
        if (source.Kind != BudgetKind.Forecast) throw new DomainException("validation", "Only a forecast is rolled forward.");
        var periods = await PeriodsAsync(companyId, source.FiscalYearId, ct);
        var closedCount = periods.Count(p => p.EndDate <= actualsThrough);
        if (closedCount == 0) throw new DomainException("validation", "No period of the year has ended by that date.");

        var revision = source.Status is BudgetStatus.Draft or BudgetStatus.Submitted ? throw new DomainException("validation", "Roll forward an approved forecast.")
            : source.Revise(user.UserId, clock.GetUtcNow());
        var actuals = await ActualsByLineAsync(company, periods.Take(closedCount).ToList(), ct);
        var lines = revision.Lines.Select(l => l with
        {
            Amounts = l.Amounts.Select((a, i) => i < closedCount ? actuals.GetValueOrDefault(l.Key)?[i] ?? 0m : a).ToList(),
        }).ToList();
        foreach (var (key, amounts) in actuals.Where(a => lines.All(l => l.Key != a.Key)))
        {
            lines.Add(new BudgetLine(key.Item1, [.. amounts, .. Enumerable.Repeat(0m, periods.Count - closedCount)],
                key.Item2, key.Item3, key.Item4, key.Item5));
        }
        revision.SetLines(lines, (await companies.CurrenciesAsync(company, ct)).BaseDecimals);
        revision.SetActualsThrough(periods[closedCount - 1].EndDate);
        db.Budgets.Add(revision);
        await db.SaveChangesAsync(ct);
        return revision;
    }


    private static string Link(Budget b) => $"/budgets/{b.Id}";

    internal async Task<List<AccountingPeriod>> PeriodsAsync(Guid companyId, Guid fiscalYearId, CancellationToken ct)
    {
        var periods = await db.AccountingPeriods.AsNoTracking().Where(p => p.CompanyId == companyId && p.FiscalYearId == fiscalYearId)
            .OrderBy(p => p.StartDate).ToListAsync(ct);
        return periods.Count > 0 ? periods : throw new NotFoundException("Fiscal year", fiscalYearId);
    }

    private async Task<List<BudgetLine>> ResolveLinesAsync(Guid companyId, IReadOnlyList<BudgetLineRequest> requests, int periodCount, int decimals,
        CancellationToken ct)
    {
        var accountIds = requests.Select(r => r.AccountId).Distinct().ToList();
        var accounts = await db.Accounts.AsNoTracking().Where(a => a.CompanyId == companyId && accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        var dimIds = requests.SelectMany(r => new[] { r.CostCentreId, r.DepartmentId, r.ProjectId }).OfType<Guid>().Distinct().ToList();
        var dims = await db.Dimensions.AsNoTracking().Where(d => d.CompanyId == companyId && dimIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.Type, ct);
        var branchIds = requests.Select(r => r.BranchId).OfType<Guid>().Distinct().ToList();
        var branches = await db.Branches.AsNoTracking().Where(b => b.CompanyId == companyId && branchIds.Contains(b.Id)).Select(b => b.Id).ToListAsync(ct);

        var lines = new List<BudgetLine>();
        foreach (var (r, i) in requests.Select((r, i) => (r, i + 1)))
        {
            if (!accounts.TryGetValue(r.AccountId, out var account)) throw new NotFoundException("Account", r.AccountId);
            if (!account.IsPostable) throw new DomainException("validation", $"Line {i}: account {account.Code} is a heading; budget postable accounts.");
            void Dim(Guid? id, DimensionType type)
            {
                if (id is { } d && (!dims.TryGetValue(d, out var t) || t != type)) throw new NotFoundException(type.ToString(), d);
            }
            Dim(r.CostCentreId, DimensionType.CostCentre);
            Dim(r.DepartmentId, DimensionType.Department);
            Dim(r.ProjectId, DimensionType.Project);
            if (r.BranchId is { } br && !branches.Contains(br)) throw new NotFoundException("Branch", br);

            List<decimal> amounts;
            if (r.Amounts is { } given)
            {
                if (r.Annual is not null) throw new DomainException("validation", $"Line {i}: give period amounts or an annual amount, not both.");
                amounts = [.. given];
            }
            else
            {
                amounts = Spread(r.Annual ?? throw new DomainException("validation", $"Line {i}: give period amounts or an annual amount."), periodCount, decimals);
            }
            lines.Add(new BudgetLine(r.AccountId, amounts, r.BranchId, r.CostCentreId, r.DepartmentId, r.ProjectId));
        }
        return lines;
    }

    /// <summary>Even spread, rounded per period; the last period takes the rounding difference.</summary>
    public static List<decimal> Spread(decimal annual, int periods, int decimals)
    {
        var each = Money.Round(annual / periods, decimals);
        var amounts = Enumerable.Repeat(each, periods).ToList();
        amounts[^1] = annual - each * (periods - 1);
        return amounts;
    }

    /// <summary>Last year's income and expenses per account, period by period, with growth applied.</summary>
    private async Task<List<BudgetLine>> SeedAsync(Guid companyId, Guid fiscalYearId, int periodCount, decimal growthPercent, int decimals, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var periods = await PeriodsAsync(companyId, fiscalYearId, ct);
        var actuals = await ActualsByLineAsync(company, periods, ct, accountOnly: true);
        var factor = 1m + growthPercent / 100m;
        return actuals.Select(a =>
        {
            var amounts = Enumerable.Range(0, periodCount).Select(i => i < a.Value.Length ? Money.Round(a.Value[i] * factor, decimals) : 0m).ToList();
            return new BudgetLine(a.Key.Item1, amounts);
        }).Where(l => l.Amounts.Any(x => x != 0)).OrderBy(l => l.AccountId).ToList();
    }

    /// <summary>
    /// Actual income and expenses per account and dimensions, by period, in the budget's sign (positive in the account's
    /// normal direction). Year-end closing journals are left out.
    /// </summary>
    internal async Task<Dictionary<(Guid, Guid?, Guid?, Guid?, Guid?), decimal[]>> ActualsByLineAsync(Company company, List<AccountingPeriod> periods,
        CancellationToken ct, bool accountOnly = false)
    {
        var rows = await Reporting.ProfitAndLossActuals.QueryAsync(db, company.Id, periods[0].StartDate, periods[^1].EndDate, ct);
        var result = new Dictionary<(Guid, Guid?, Guid?, Guid?, Guid?), decimal[]>();
        foreach (var r in rows)
        {
            var key = accountOnly ? (r.AccountId, (Guid?)null, (Guid?)null, (Guid?)null, (Guid?)null) : (r.AccountId, r.BranchId, r.CostCentreId, r.DepartmentId, r.ProjectId);
            if (!result.TryGetValue(key, out var amounts)) result[key] = amounts = new decimal[periods.Count];
            amounts[periods.FindIndex(p => p.Contains(r.Date))] += r.Amount;
        }
        return result;
    }
}
