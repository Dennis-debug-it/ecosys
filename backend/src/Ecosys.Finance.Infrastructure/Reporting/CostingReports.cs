using Ecosys.Finance.Domain.Budgets;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Dimensions;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Reporting;

/// <summary>What profitability is grouped by. Contract and work order are project dimensions of that kind; site is the branch.</summary>
public enum ProfitabilityBy
{
    Customer,
    Project,
    Contract,
    WorkOrder,
    Site,
    CostCentre,
    Department,
}

/// <summary>Costs split by cost type. Unclassified is an expense account with no cost type set.</summary>
public sealed record CostBreakdown(decimal Labour, decimal Materials, decimal Transport, decimal Subcontract, decimal Equipment, decimal Overhead,
    decimal Other, decimal Unclassified)
{
    public static readonly CostBreakdown Zero = new(0, 0, 0, 0, 0, 0, 0, 0);

    public decimal Direct => Labour + Materials + Transport + Subcontract + Equipment + Other + Unclassified;
    public decimal Total => Direct + Overhead;

    public static CostBreakdown From(IEnumerable<(CostType? Type, decimal Amount)> costs)
    {
        decimal Sum(CostType? t) => costs.Where(c => c.Type == t).Sum(c => c.Amount);
        return new CostBreakdown(Sum(CostType.Labour), Sum(CostType.Materials), Sum(CostType.Transport), Sum(CostType.Subcontract),
            Sum(CostType.Equipment), Sum(CostType.Overhead), Sum(CostType.Other), Sum(null));
    }

    public CostBreakdown Add(CostBreakdown o) => new(Labour + o.Labour, Materials + o.Materials, Transport + o.Transport, Subcontract + o.Subcontract,
        Equipment + o.Equipment, Overhead + o.Overhead, Other + o.Other, Unclassified + o.Unclassified);
}

/// <summary>
/// One customer, contract, site or dimension. Gross margin is revenue less direct costs; contribution also takes off the
/// overhead allocated to it.
/// </summary>
public sealed record ProfitabilityRow(
    Guid? Id, string Code, string Name, decimal Revenue, CostBreakdown Costs, decimal DirectCosts, decimal GrossMargin, decimal? GrossMarginPercent,
    decimal Contribution, decimal? ContributionPercent);

public sealed record Profitability(ProfitabilityBy By, DateOnly From, DateOnly To, string Currency, IReadOnlyList<ProfitabilityRow> Rows, ProfitabilityRow Total);

/// <summary>A cost centre's spend against its budget for the periods in the range, with the accounts that ran most over.</summary>
public sealed record CostCentrePerformanceRow(
    Guid? CostCentreId, string Code, string Name, string? ManagerUserId, decimal Income, decimal Expenses, decimal Budget, decimal Variance,
    decimal? UsedPercent, bool OverBudget, IReadOnlyList<CostCentreAccountVariance> Overspends);

public sealed record CostCentreAccountVariance(Guid AccountId, string Code, string Name, decimal Budget, decimal Actual, decimal Variance);

public sealed record CostCentrePerformance(DateOnly From, DateOnly To, Guid? BudgetId, string? BudgetName, string Currency,
    IReadOnlyList<CostCentrePerformanceRow> Rows, decimal Expenses, decimal Budget, decimal Variance);

/// <summary>
/// One contract measured over time by the cost-to-cost input method (IFRS 15.B18). Revenue earned is the share of the
/// contract value that cost to date bears to estimated total cost. More earned than in the ledger is a contract asset
/// (unbilled work); less is a contract liability (billed in advance). A contract expected to make a loss provides for the
/// rest of the loss at once (IAS 37 onerous contract).
/// </summary>
public sealed record ContractWipRow(
    Guid ProjectId, string Code, string Name, Guid? CustomerId, decimal ContractValue, decimal? EstimatedTotalCost, decimal CostToDate,
    decimal? PercentComplete, decimal RevenueEarned, decimal RevenueInLedger, decimal ContractAsset, decimal ContractLiability,
    decimal ExpectedLoss, decimal LossProvision, string? Warning);

public sealed record ContractWip(DateOnly AsOf, string Currency, IReadOnlyList<ContractWipRow> Contracts,
    decimal ContractAssets, decimal ContractLiabilities, decimal LossProvisions);

/// <summary>Accounts for the draft revenue adjustment journal. Loss accounts are needed only when a contract is onerous.</summary>
public sealed record ContractWipJournalRequest(
    DateOnly AsOf,
    Guid ContractAssetAccountId,
    Guid ContractLiabilityAccountId,
    Guid RevenueAccountId,
    Guid? LossExpenseAccountId = null,
    Guid? LossProvisionAccountId = null);

/// <summary>Job and project costing: profitability by customer, contract, site and dimension; cost centre performance; contract WIP.</summary>
public sealed class CostingReports(FinanceDbContext db, CompanyContext companies, JournalService journals)
{
    private sealed record Row(Guid JournalId, Guid AccountId, AccountType Type, CostType? CostType, Guid? BranchId, Guid? CostCentreId,
        Guid? DepartmentId, Guid? ProjectId, DateOnly Date, decimal Amount);

    public async Task<Profitability> ProfitabilityAsync(Guid companyId, ProfitabilityBy by, DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (from > to) throw new DomainException("validation", "The start date must not be after the end date.");
        var company = await companies.GetAsync(companyId, ct);
        var rows = await RowsAsync(companyId, from, to, ct);
        var projects = await db.Dimensions.AsNoTracking().Where(d => d.CompanyId == companyId && d.Type == DimensionType.Project).ToListAsync(ct);

        List<(Guid? Id, string Code, string Name, Func<Row, bool> Match)> groups;
        switch (by)
        {
            case ProfitabilityBy.Customer:
            {
                var customerOf = await CustomerByJournalAsync(companyId, rows.Select(r => r.JournalId).Distinct().ToList(), ct);
                var projectCustomer = projects.Where(p => p.CustomerId != null).ToDictionary(p => p.Id, p => p.CustomerId!.Value);
                // Revenue goes to the customer invoiced; a cost goes to the customer whose project it was posted to.
                Guid? Customer(Row r) => r.Type == AccountType.Revenue && customerOf.TryGetValue(r.JournalId, out var c) ? c
                    : r.ProjectId is { } p && projectCustomer.TryGetValue(p, out var pc) ? pc
                    : customerOf.TryGetValue(r.JournalId, out var c2) ? c2 : null;
                var keyed = rows.Select(r => (Row: r, Customer: Customer(r))).ToList();
                var ids = keyed.Select(k => k.Customer).OfType<Guid>().Distinct().ToList();
                var parties = await db.Parties.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
                var lookup = keyed.ToLookup(k => k.Customer, k => k.Row);
                groups = parties.Values.OrderBy(p => p.Code)
                    .Select(p => ((Guid?)p.Id, p.Code, p.Name, (Func<Row, bool>)(r => lookup[p.Id].Contains(r))))
                    .Append((null, "", "No customer", r => lookup[null].Contains(r)))
                    .ToList();
                break;
            }
            case ProfitabilityBy.Project or ProfitabilityBy.Contract or ProfitabilityBy.WorkOrder:
            {
                var kind = by switch { ProfitabilityBy.Contract => ProjectKind.Contract, ProfitabilityBy.WorkOrder => ProjectKind.WorkOrder, _ => (ProjectKind?)null };
                groups = projects.Where(p => kind is null || p.ProjectKind == kind).OrderBy(p => p.Code)
                    .Select(p =>
                    {
                        var tree = Tree(projects, p.Id);
                        return ((Guid?)p.Id, p.Code, p.Name, (Func<Row, bool>)(r => r.ProjectId is { } id && tree.Contains(id)));
                    }).ToList();
                if (kind is null) groups.Add((null, "", "No project", r => r.ProjectId is null));
                break;
            }
            case ProfitabilityBy.Site:
            {
                var branches = await db.Branches.AsNoTracking().Where(b => b.CompanyId == companyId).OrderBy(b => b.Code).ToListAsync(ct);
                groups = branches.Select(b => ((Guid?)b.Id, b.Code, b.Name, (Func<Row, bool>)(r => r.BranchId == b.Id)))
                    .Append((null, "", "No site", r => r.BranchId is null)).ToList();
                break;
            }
            default:
            {
                var type = by == ProfitabilityBy.CostCentre ? DimensionType.CostCentre : DimensionType.Department;
                var dims = await db.Dimensions.AsNoTracking().Where(d => d.CompanyId == companyId && d.Type == type).ToListAsync(ct);
                Guid? Key(Row r) => type == DimensionType.CostCentre ? r.CostCentreId : r.DepartmentId;
                groups = dims.OrderBy(d => d.Code).Select(d =>
                {
                    var tree = Tree(dims, d.Id);
                    return ((Guid?)d.Id, d.Code, d.Name, (Func<Row, bool>)(r => Key(r) is { } id && tree.Contains(id)));
                }).Append((null, "", $"No {(type == DimensionType.CostCentre ? "cost centre" : "department")}", r => Key(r) is null)).ToList();
                break;
            }
        }

        var result = groups.Select(g => Summarise(g.Id, g.Code, g.Name, rows.Where(g.Match)))
            .Where(r => r.Revenue != 0 || r.Costs.Total != 0 || (r.Id is not null && by is ProfitabilityBy.Contract or ProfitabilityBy.WorkOrder))
            .ToList();
        // Child dimensions are included in their parents, so the total comes from the rows themselves, once each.
        var total = Summarise(null, "", "Total", by is ProfitabilityBy.Customer or ProfitabilityBy.Site ? rows
            : rows.Where(r => groups.Any(g => g.Match(r))));
        return new Profitability(by, from, to, company.BaseCurrency, result, total);
    }

    public async Task<CostCentrePerformance> CostCentrePerformanceAsync(Guid companyId, DateOnly from, DateOnly to, Guid? budgetId, CancellationToken ct)
    {
        if (from > to) throw new DomainException("validation", "The start date must not be after the end date.");
        var company = await companies.GetAsync(companyId, ct);
        var rows = await RowsAsync(companyId, from, to, ct);
        var centres = await db.Dimensions.AsNoTracking().Where(d => d.CompanyId == companyId && d.Type == DimensionType.CostCentre).ToListAsync(ct);

        Budget? budget;
        if (budgetId is { } id)
        {
            budget = await db.Budgets.AsNoTracking().SingleOrDefaultAsync(b => b.Id == id && b.CompanyId == companyId, ct) ?? throw new NotFoundException("Budget", id);
        }
        else
        {
            var year = await db.FiscalYears.AsNoTracking().Where(y => y.CompanyId == companyId && y.StartDate <= to && y.EndDate >= to).Select(y => y.Id).SingleOrDefaultAsync(ct);
            budget = await db.Budgets.AsNoTracking()
                .Where(b => b.CompanyId == companyId && b.FiscalYearId == year && b.Kind == BudgetKind.Budget && b.Status == BudgetStatus.Approved)
                .OrderByDescending(b => b.ApprovedAt).FirstOrDefaultAsync(ct);
        }
        // Budget for the periods that fall wholly within the range.
        var inRange = new List<int>();
        if (budget is not null)
        {
            var periods = await db.AccountingPeriods.AsNoTracking().Where(p => p.FiscalYearId == budget.FiscalYearId).OrderBy(p => p.StartDate).ToListAsync(ct);
            inRange = periods.Select((p, i) => (p, i)).Where(x => x.p.StartDate >= from && x.p.EndDate <= to).Select(x => x.i).ToList();
        }
        var budgetLines = budget?.Lines.Select(l => (l.AccountId, l.CostCentreId, Amount: inRange.Sum(i => l.Amounts[i]))).Where(l => l.Amount != 0).ToList() ?? [];

        var accountIds = rows.Select(r => r.AccountId).Union(budgetLines.Select(l => l.AccountId)).Distinct().ToList();
        var accounts = await db.Accounts.AsNoTracking().Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);

        CostCentrePerformanceRow Build(Guid? centreId, string code, string name, string? manager, Func<Guid?, bool> match)
        {
            var mine = rows.Where(r => match(r.CostCentreId)).ToList();
            var expenses = mine.Where(r => r.Type == AccountType.Expense).Sum(r => r.Amount);
            var income = mine.Where(r => r.Type == AccountType.Revenue).Sum(r => r.Amount);
            var budgeted = budgetLines.Where(l => match(l.CostCentreId) && accounts.TryGetValue(l.AccountId, out var a) && a.Type == AccountType.Expense).ToList();
            var budgetTotal = budgeted.Sum(l => l.Amount);
            var overspends = mine.Where(r => r.Type == AccountType.Expense).GroupBy(r => r.AccountId).Select(g => g.Key)
                .Union(budgeted.Select(l => l.AccountId)).Distinct()
                .Select(a =>
                {
                    var actual = mine.Where(r => r.AccountId == a && r.Type == AccountType.Expense).Sum(r => r.Amount);
                    var b = budgeted.Where(l => l.AccountId == a).Sum(l => l.Amount);
                    return new CostCentreAccountVariance(a, accounts[a].Code, accounts[a].Name, b, actual, actual - b);
                })
                .Where(v => v.Variance > 0).OrderByDescending(v => v.Variance).Take(5).ToList();
            return new CostCentrePerformanceRow(centreId, code, name, manager, income, expenses, budgetTotal, expenses - budgetTotal,
                budgetTotal == 0 ? null : Math.Round(expenses / budgetTotal * 100, 1), expenses > budgetTotal, overspends);
        }

        var result = centres.OrderBy(c => c.Code).Select(c =>
            {
                var tree = Tree(centres, c.Id);
                return Build(c.Id, c.Code, c.Name, c.ManagerUserId, id => id is { } x && tree.Contains(x));
            })
            .Append(Build(null, "", "No cost centre", null, id => id is null))
            .Where(r => r.Expenses != 0 || r.Budget != 0 || r.Income != 0 || r.CostCentreId is not null)
            .ToList();
        var top = Build(null, "", "Total", null, _ => true);
        return new CostCentrePerformance(from, to, budget?.Id, budget?.Name, company.BaseCurrency, result, top.Expenses, top.Budget, top.Variance);
    }

    public async Task<ContractWip> ContractWipAsync(Guid companyId, DateOnly asOf, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var currencies = await companies.CurrenciesAsync(company, ct);
        var projects = await db.Dimensions.AsNoTracking().Where(d => d.CompanyId == companyId && d.Type == DimensionType.Project).ToListAsync(ct);
        var contracts = projects.Where(p => p.ProjectKind == ProjectKind.Contract).OrderBy(p => p.Code).ToList();
        var rows = contracts.Count == 0 ? [] : await RowsAsync(companyId, DateOnly.MinValue, asOf, ct);

        var result = contracts.Select(p =>
        {
            var tree = Tree(projects, p.Id);
            var mine = rows.Where(r => r.ProjectId is { } id && tree.Contains(id)).ToList();
            var cost = mine.Where(r => r.Type == AccountType.Expense).Sum(r => r.Amount);
            var inLedger = mine.Where(r => r.Type == AccountType.Revenue).Sum(r => r.Amount);
            var value = p.ContractValue ?? 0;
            string? warning = null;
            decimal? percent = null;
            decimal earned = inLedger;
            if (value <= 0) warning = "Set the contract value.";
            else if (p.EstimatedTotalCost is not > 0) warning = "Set the estimated total cost to measure progress.";
            else
            {
                var fraction = Math.Min(1m, cost / p.EstimatedTotalCost.Value);
                if (cost > p.EstimatedTotalCost.Value) warning = "Cost to date is above the estimate. Review the estimate.";
                percent = Math.Round(fraction * 100, 2);
                earned = Money.Round(value * fraction, currencies.BaseDecimals);
            }
            var expectedLoss = p.EstimatedTotalCost is { } etc && etc > value && value > 0 ? etc - value : 0;
            // The part of the loss already in the results through earned revenue less cost; provide for the rest.
            var provision = expectedLoss == 0 || percent is null ? 0 : Money.Round(expectedLoss * (1 - percent.Value / 100), currencies.BaseDecimals);
            var gap = earned - inLedger;
            return new ContractWipRow(p.Id, p.Code, p.Name, p.CustomerId, value, p.EstimatedTotalCost, cost, percent, earned, inLedger,
                Math.Max(gap, 0), Math.Max(-gap, 0), expectedLoss, provision, warning);
        }).ToList();
        return new ContractWip(asOf, company.BaseCurrency, result, result.Sum(r => r.ContractAsset), result.Sum(r => r.ContractLiability), result.Sum(r => r.LossProvision));
    }

    /// <summary>
    /// Drafts the month-end revenue adjustment as a manual journal that reverses the next day, so the next month starts from
    /// the invoiced position again. It goes through the usual approval. Revenue lines carry the project, so contract
    /// profitability includes them; the loss provision carries none, so it does not count as cost toward progress.
    /// </summary>
    public async Task<JournalEntry> DraftContractWipJournalAsync(Guid companyId, ContractWipJournalRequest request, CancellationToken ct)
    {
        var wip = await ContractWipAsync(companyId, request.AsOf, ct);
        var lines = new List<JournalLineRequest>();
        foreach (var c in wip.Contracts)
        {
            if (c.ContractAsset > 0)
            {
                lines.Add(new JournalLineRequest(request.ContractAssetAccountId, c.ContractAsset, 0, Description: $"Unbilled work {c.Code}", ProjectId: c.ProjectId));
                lines.Add(new JournalLineRequest(request.RevenueAccountId, 0, c.ContractAsset, Description: $"Revenue earned {c.Code}", ProjectId: c.ProjectId));
            }
            if (c.ContractLiability > 0)
            {
                lines.Add(new JournalLineRequest(request.RevenueAccountId, c.ContractLiability, 0, Description: $"Revenue billed in advance {c.Code}", ProjectId: c.ProjectId));
                lines.Add(new JournalLineRequest(request.ContractLiabilityAccountId, 0, c.ContractLiability, Description: $"Billed in advance {c.Code}", ProjectId: c.ProjectId));
            }
            if (c.LossProvision > 0)
            {
                if (request.LossExpenseAccountId is not { } expense || request.LossProvisionAccountId is not { } provision)
                    throw new DomainException("validation", $"Contract {c.Code} is expected to make a loss. Choose the loss expense and provision accounts.");
                lines.Add(new JournalLineRequest(expense, c.LossProvision, 0, Description: $"Onerous contract provision {c.Code}"));
                lines.Add(new JournalLineRequest(provision, 0, c.LossProvision, Description: $"Onerous contract provision {c.Code}"));
            }
        }
        if (lines.Count == 0) throw new DomainException("nothing_to_adjust", "Every contract's revenue in the ledger already matches the revenue earned.");
        return await journals.CreateDraftAsync(companyId, new JournalDraftRequest(request.AsOf, $"Contract revenue adjustment (IFRS 15) at {request.AsOf:yyyy-MM-dd}",
            "WIP", lines, request.AsOf.AddDays(1)), ct);
    }

    private static ProfitabilityRow Summarise(Guid? id, string code, string name, IEnumerable<Row> rows)
    {
        var list = rows.ToList();
        var revenue = list.Where(r => r.Type == AccountType.Revenue).Sum(r => r.Amount);
        var costs = CostBreakdown.From(list.Where(r => r.Type == AccountType.Expense).Select(r => (r.CostType, r.Amount)).ToList());
        var gross = revenue - costs.Direct;
        var contribution = revenue - costs.Total;
        return new ProfitabilityRow(id, code, name, revenue, costs, costs.Direct, gross, revenue == 0 ? null : Math.Round(gross / revenue * 100, 1),
            contribution, revenue == 0 ? null : Math.Round(contribution / revenue * 100, 1));
    }

    private static HashSet<Guid> Tree(IReadOnlyList<Dimension> all, Guid root)
    {
        var ids = new List<Guid> { root };
        for (var i = 0; i < ids.Count; i++) ids.AddRange(all.Where(d => d.ParentId == ids[i] && !ids.Contains(d.Id)).Select(d => d.Id));
        return ids.ToHashSet();
    }

    /// <summary>The customer behind each journal posted by a sales document, including the reversal of a voided one.</summary>
    private async Task<Dictionary<Guid, Guid>> CustomerByJournalAsync(Guid companyId, List<Guid> journalIds, CancellationToken ct)
    {
        var direct = await db.TradeDocuments.AsNoTracking()
            .Where(d => d.CompanyId == companyId && d.Ledger == TradeLedger.Receivables && d.JournalId != null)
            .Select(d => new { JournalId = d.JournalId!.Value, d.PartyId })
            .ToListAsync(ct);
        var map = direct.ToDictionary(d => d.JournalId, d => d.PartyId);
        var reversals = await db.JournalEntries.AsNoTracking()
            .Where(j => j.CompanyId == companyId && j.ReversesJournalId != null && journalIds.Contains(j.Id))
            .Select(j => new { j.Id, Original = j.ReversesJournalId!.Value })
            .ToListAsync(ct);
        foreach (var r in reversals)
            if (map.TryGetValue(r.Original, out var customer)) map[r.Id] = customer;
        return map;
    }

    /// <summary>Posted income and expense lines between the dates, without year-end closing journals, positive in their normal direction.</summary>
    private async Task<List<Row>> RowsAsync(Guid companyId, DateOnly start, DateOnly end, CancellationToken ct)
    {
        var rows = await (
                from line in db.JournalLines.AsNoTracking()
                join account in db.Accounts on line.AccountId equals account.Id
                where line.CompanyId == companyId && line.IsPosted && !line.IsClosing && line.EntryDate >= start && line.EntryDate <= end
                      && (account.Type == AccountType.Revenue || account.Type == AccountType.Expense)
                select new
                {
                    Id = line.JournalEntryId, line.AccountId, account.Type, account.CostType, line.BranchId, line.CostCentreId, line.DepartmentId, line.ProjectId,
                    line.EntryDate, Net = line.BaseDebit - line.BaseCredit,
                })
            .ToListAsync(ct);
        return rows.Select(r => new Row(r.Id, r.AccountId, r.Type, r.CostType, r.BranchId, r.CostCentreId, r.DepartmentId, r.ProjectId, r.EntryDate,
            r.Type.IsDebitNormal() ? r.Net : -r.Net)).ToList();
    }
}
