using System.Globalization;
using System.Text.RegularExpressions;
using Ecosys.Finance.Domain.Budgets;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Reporting;

public enum DriverKind
{
    New,
    Increased,
    Decreased,
    Stopped,
    Unchanged,
}

/// <summary>A customer, supplier or recurring item behind the movement, this period against the same period last year.</summary>
public sealed record VarianceDriver(string Label, decimal Actual, decimal PriorYear, decimal Change, DriverKind Kind);

public sealed record VarianceItem(Guid JournalId, DateOnly Date, string Description, decimal Amount);

/// <summary>
/// Why an income or expense account differs from its budget and from the same period last year. Amounts are in the
/// account's normal direction (income as credit, expense as debit), in the base currency. The narrative is built from
/// the figures by rule, not by a model, so it can be relied on as written.
/// </summary>
public sealed record VarianceExplanation(Guid AccountId, string Code, string Name, AccountType Type, DateOnly From, DateOnly To, string Currency,
    LineFilter Filter, decimal Actual, decimal? Budget, Guid? BudgetId, decimal PriorYear, decimal? VsBudget, decimal? VsBudgetPercent, bool? Favourable,
    decimal VsPriorYear, decimal? VsPriorYearPercent, IReadOnlyList<VarianceDriver> Drivers, IReadOnlyList<VarianceItem> LargestItems,
    IReadOnlyList<string> Narrative);

public sealed partial class VarianceExplainer(FinanceDbContext db, CompanyContext companies)
{
    private const int MaxDrivers = 8;

    public async Task<VarianceExplanation> ExplainAsync(Guid companyId, Guid accountId, DateOnly from, DateOnly to, LineFilter? filter, Guid? budgetId,
        CancellationToken ct)
    {
        if (from > to) throw new DomainException("validation", "The start date must not be after the end date.");
        if (to.DayNumber - from.DayNumber > 366) throw new DomainException("validation", "Explain at most one year at a time.");
        var company = await companies.GetAsync(companyId, ct);
        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == accountId && a.CompanyId == companyId, ct)
            ?? throw new NotFoundException("Account", accountId);
        if (account.Type is not (AccountType.Revenue or AccountType.Expense))
            throw new DomainException("validation", "Variances are explained for income and expense accounts.");
        filter ??= LineFilter.None;
        var resolved = await filter.ResolveAsync(db, companyId, ct);

        var current = await LinesAsync(companyId, account, from, to, resolved, ct);
        var prior = await LinesAsync(companyId, account, from.AddYears(-1), to.AddYears(-1), resolved, ct);
        var labels = await LabelsAsync(current.Concat(prior).ToList(), ct);
        var actual = current.Sum(l => l.Amount);
        var priorYear = prior.Sum(l => l.Amount);
        var (budget, chosen) = await BudgetAsync(companyId, account.Id, from, to, resolved, budgetId, ct);

        var drivers = current.GroupBy(l => labels[l.JournalId] ?? Label(l.Description)).Select(g => (g.Key, Now: g.Sum(l => l.Amount)))
            .FullJoin(prior.GroupBy(l => labels[l.JournalId] ?? Label(l.Description)).Select(g => (g.Key, Then: g.Sum(l => l.Amount))))
            .Select(x => new VarianceDriver(x.Key, x.Now, x.Then, x.Now - x.Then, x switch
            {
                { Then: 0, Now: not 0 } => DriverKind.New,
                { Now: 0, Then: not 0 } => DriverKind.Stopped,
                _ when x.Now > x.Then => DriverKind.Increased,
                _ when x.Now < x.Then => DriverKind.Decreased,
                _ => DriverKind.Unchanged,
            }))
            .Where(d => d.Change != 0).OrderByDescending(d => Math.Abs(d.Change)).ThenBy(d => d.Label).Take(MaxDrivers).ToList();
        var largest = current.GroupBy(l => l.JournalId)
            .Select(g => new VarianceItem(g.Key, g.First().Date, g.First().Description, g.Sum(l => l.Amount)))
            .OrderByDescending(i => Math.Abs(i.Amount)).Take(5).ToList();

        decimal? vsBudget = budget is { } b ? actual - b : null;
        bool? favourable = vsBudget is { } v ? account.Type == AccountType.Revenue ? v >= 0 : v <= 0 : null;
        var vsPrior = actual - priorYear;
        return new VarianceExplanation(account.Id, account.Code, account.Name, account.Type, from, to, company.BaseCurrency, filter, actual, budget, chosen,
            priorYear, vsBudget, budget is { } bb && bb != 0 ? Math.Round(vsBudget!.Value / Math.Abs(bb) * 100, 1) : null, favourable,
            vsPrior, priorYear != 0 ? Math.Round(vsPrior / Math.Abs(priorYear) * 100, 1) : null, drivers, largest,
            Narrative(account, company.BaseCurrency, actual, budget, vsBudget, favourable, priorYear, vsPrior, drivers));
    }

    private sealed record Line(Guid JournalId, DateOnly Date, string Description, string? Key, decimal Amount);

    private async Task<List<Line>> LinesAsync(Guid companyId, Account account, DateOnly start, DateOnly end, ResolvedLineFilter filter, CancellationToken ct)
    {
        var rows = await (
                from line in filter.Apply(db.JournalLines.AsNoTracking())
                join journal in db.JournalEntries on line.JournalEntryId equals journal.Id
                where line.CompanyId == companyId && line.AccountId == account.Id && line.IsPosted && !line.IsClosing
                      && line.EntryDate >= start && line.EntryDate <= end && journal.CompanyId == companyId
                select new { journal.Id, journal.EntryDate, Description = line.Description ?? journal.Description, journal.IdempotencyKey, Net = line.BaseDebit - line.BaseCredit })
            .ToListAsync(ct);
        return rows.Select(r => new Line(r.Id, r.EntryDate, r.Description, r.IdempotencyKey, account.Type.IsDebitNormal() ? r.Net : -r.Net)).ToList();
    }

    /// <summary>Lines from sales and supplier documents are labelled with the customer or supplier.</summary>
    private async Task<Dictionary<Guid, string?>> LabelsAsync(List<Line> lines, CancellationToken ct)
    {
        var documentIds = lines.Select(l => (l.JournalId, Document: DocumentId(l.Key))).Where(x => x.Document is not null).Distinct().ToList();
        var ids = documentIds.Select(x => x.Document!.Value).Distinct().ToList();
        var parties = await (from d in db.TradeDocuments.AsNoTracking()
                             join p in db.Parties.AsNoTracking() on d.PartyId equals p.Id
                             where ids.Contains(d.Id)
                             select new { d.Id, p.Name }).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var result = lines.Select(l => l.JournalId).Distinct().ToDictionary(id => id, _ => (string?)null);
        foreach (var (journal, document) in documentIds)
            if (parties.TryGetValue(document!.Value, out var name)) result[journal] = name;
        return result;
    }

    private static Guid? DocumentId(string? key) =>
        key is not null && (key.StartsWith("ar:", StringComparison.Ordinal) || key.StartsWith("ap:", StringComparison.Ordinal))
        && key.Split(':') is [_, _, var id] && Guid.TryParse(id, out var guid) ? guid : null;

    /// <summary>A description with dates, numbers and month names taken out, so "Rent January 2026" and "Rent Feb 2026" group together.</summary>
    public static string Label(string description)
    {
        var cleaned = Spaces().Replace(Noise().Replace(description, " "), " ").Trim(' ', '-', ':', '/', ',', '.');
        if (cleaned.Length == 0) return "Other";
        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase((cleaned.Length > 60 ? cleaned[..60] : cleaned).ToLowerInvariant());
    }

    private async Task<(decimal? Amount, Guid? BudgetId)> BudgetAsync(Guid companyId, Guid accountId, DateOnly from, DateOnly to, ResolvedLineFilter filter,
        Guid? budgetId, CancellationToken ct)
    {
        Budget? budget;
        if (budgetId is { } id)
        {
            budget = await db.Budgets.AsNoTracking().SingleOrDefaultAsync(b => b.Id == id && b.CompanyId == companyId, ct) ?? throw new NotFoundException("Budget", id);
        }
        else
        {
            var year = await db.FiscalYears.AsNoTracking().Where(y => y.CompanyId == companyId && y.StartDate <= to && y.EndDate >= to).Select(y => (Guid?)y.Id)
                .SingleOrDefaultAsync(ct);
            budget = year is null ? null : await db.Budgets.AsNoTracking()
                .Where(b => b.CompanyId == companyId && b.FiscalYearId == year && b.Kind == BudgetKind.Budget && b.Status == BudgetStatus.Approved)
                .OrderByDescending(b => b.ApprovedAt).FirstOrDefaultAsync(ct);
        }
        if (budget is null) return (null, null);

        // Periods wholly inside the range; a range that cuts a period has no like-for-like budget.
        var periods = await db.AccountingPeriods.AsNoTracking().Where(p => p.FiscalYearId == budget.FiscalYearId).OrderBy(p => p.StartDate).ToListAsync(ct);
        var inRange = periods.Select((p, i) => (p, i)).Where(x => x.p.StartDate >= from && x.p.EndDate <= to).Select(x => x.i).ToList();
        if (inRange.Count == 0) return (null, budget.Id);
        return (budget.Lines.Where(l => l.AccountId == accountId && filter.Matches(l.BranchId, l.CostCentreId, l.DepartmentId, l.ProjectId))
            .Sum(l => inRange.Sum(i => l.Amounts[i])), budget.Id);
    }

    private static List<string> Narrative(Account account, string currency, decimal actual, decimal? budget, decimal? vsBudget, bool? favourable,
        decimal priorYear, decimal vsPrior, List<VarianceDriver> drivers)
    {
        string Money(decimal amount) => $"{currency} {Math.Abs(amount):N0}";
        string Percent(decimal change, decimal basis) => basis == 0 ? "" : $" ({Math.Abs(change / basis * 100):N0}%)";
        var name = $"{account.Code} {account.Name}";
        var lines = new List<string>();

        if (budget is { } b && vsBudget is { } v)
            lines.Add(v == 0 ? $"{name} is on budget at {Money(actual)}."
                : $"{name} is {Money(v)}{Percent(v, b)} {(v > 0 ? "above" : "below")} budget ({Money(actual)} against {Money(b)}), which is {(favourable == true ? "favourable" : "adverse")}.");
        else
            lines.Add($"{name} is {Money(actual)}; there is no approved budget covering these periods.");

        lines.Add(priorYear == 0 && actual == 0 ? "There was nothing in the same period last year either."
            : vsPrior == 0 ? $"That is the same as the same period last year."
            : $"Against the same period last year it is {(vsPrior > 0 ? "up" : "down")} {Money(vsPrior)}{Percent(vsPrior, priorYear)}.");

        var news = drivers.Where(d => d.Kind == DriverKind.New).Take(3).ToList();
        var ups = drivers.Where(d => d.Kind == DriverKind.Increased).Take(3).ToList();
        var downs = drivers.Where(d => d.Kind is DriverKind.Decreased or DriverKind.Stopped).Take(3).ToList();
        if (ups.Count > 0) lines.Add("Higher: " + string.Join("; ", ups.Select(d => $"{d.Label} +{Money(d.Change)}")) + ".");
        if (news.Count > 0) lines.Add("New this period: " + string.Join("; ", news.Select(d => $"{d.Label} {Money(d.Actual)}")) + ".");
        if (downs.Count > 0) lines.Add("Lower or stopped: " + string.Join("; ", downs.Select(d => $"{d.Label} -{Money(d.Change)}")) + ".");
        return lines;
    }

    [GeneratedRegex(@"\b(\d[\d,./-]*|jan(uary)?|feb(ruary)?|mar(ch)?|apr(il)?|may|jun(e)?|jul(y)?|aug(ust)?|sep(t(ember)?)?|oct(ober)?|nov(ember)?|dec(ember)?|[A-Z]{2,5}-\d+)\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex Noise();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}

internal static class FullJoinExtensions
{
    /// <summary>Joins two keyed sequences, with zero where one side has no entry.</summary>
    public static IEnumerable<(string Key, decimal Now, decimal Then)> FullJoin(this IEnumerable<(string Key, decimal Now)> now, IEnumerable<(string Key, decimal Then)> then)
    {
        var a = now.ToDictionary(x => x.Key, x => x.Now);
        var b = then.ToDictionary(x => x.Key, x => x.Then);
        return a.Keys.Union(b.Keys).Select(k => (k, a.GetValueOrDefault(k), b.GetValueOrDefault(k)));
    }
}
