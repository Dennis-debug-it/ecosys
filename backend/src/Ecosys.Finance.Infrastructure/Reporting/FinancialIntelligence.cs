using Ecosys.Finance.Domain.Claims;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Reporting;

public enum FindingSeverity
{
    Low,
    Medium,
    High,
}

/// <summary>Something worth a second look. Not proof of an error: each says why it was raised.</summary>
public sealed record Finding(string Kind, FindingSeverity Severity, string Title, string Detail, DateOnly? Date, decimal? Amount, string? EntityType, Guid? EntityId);

/// <summary>
/// First-digit test (Benford's law) on expense postings. MAD is the mean absolute deviation from the expected
/// proportions; Nigrini's thresholds: under 0.006 close conformity, to 0.012 acceptable, to 0.015 marginal, above that nonconformity.
/// </summary>
public sealed record BenfordTest(int Count, IReadOnlyList<decimal> Observed, IReadOnlyList<decimal> Expected, decimal? Mad, string Conformity);

public sealed record AnomalyReport(DateOnly From, DateOnly To, IReadOnlyList<Finding> Findings, BenfordTest Benford);

public sealed record CashForecastWeek(int Week, DateOnly Start, DateOnly End, decimal Opening, decimal Receipts, decimal Payments, decimal Closing);

/// <summary>
/// A 13-week cash forecast from what is already known: open customer invoices by due date (more than 90 days overdue
/// shown as at risk, not counted), open supplier bills by due date, approved expense claims not yet paid, and invoices
/// recurring templates will raise. Overdue items fall in the first week.
/// </summary>
public sealed record CashForecast(DateOnly AsOf, string Currency, decimal OpeningCash, IReadOnlyList<CashForecastWeek> Weeks, decimal ReceivablesAtRisk,
    decimal LowestBalance, DateOnly? FirstShortfallWeek);

/// <summary>Ratios at a date; income and expenses over the twelve months to it.</summary>
public sealed record KeyIndicators(DateOnly AsOf, string Currency, decimal Cash, decimal CurrentAssets, decimal CurrentLiabilities, decimal? CurrentRatio,
    decimal? QuickRatio, decimal Revenue, decimal GrossProfit, decimal? GrossMarginPercent, decimal NetProfit, decimal? NetMarginPercent,
    decimal? DebtorDays, decimal? CreditorDays, decimal? MonthlyNetCashBurn, decimal? CashRunwayMonths);

public sealed class FinancialIntelligence(FinanceDbContext db, CompanyContext companies, TradeReports trade, FinancialStatements statements,
    JournalLineResolver resolver)
{
    private static readonly decimal[] BenfordExpected = Enumerable.Range(1, 9).Select(d => (decimal)Math.Round(Math.Log10(1 + 1.0 / d), 4)).ToArray();

    public async Task<AnomalyReport> AnomaliesAsync(Guid companyId, DateOnly start, DateOnly end, CancellationToken ct)
    {
        if (start > end) throw new DomainException("validation", "The start date must not be after the end date.");
        var company = await companies.GetAsync(companyId, ct);
        var findings = new List<Finding>();

        // Supplier bills that look like the same invoice entered twice.
        var bills = await db.TradeDocuments.AsNoTracking()
            .Where(d => d.CompanyId == companyId && d.Ledger == TradeLedger.Payables && d.Kind == TradeDocumentKind.Invoice && d.Status == DocumentStatus.Posted
                        && d.Date >= start.AddDays(-30) && d.Date <= end)
            .Select(d => new { d.Id, d.PartyId, d.Number, d.Reference, d.Date, d.Total, d.BaseTotal }).ToListAsync(ct);
        var parties = await db.Parties.AsNoTracking().Where(p => p.CompanyId == companyId && p.Ledger == TradeLedger.Payables).ToDictionaryAsync(p => p.Id, p => p.Name, ct);
        foreach (var g in bills.GroupBy(b => b.PartyId))
        {
            var list = g.OrderBy(b => b.Date).ToList();
            for (var i = 0; i < list.Count; i++)
            for (var j = i + 1; j < list.Count; j++)
            {
                var (a, b) = (list[i], list[j]);
                if (b.Date < start) continue;
                var sameReference = a.Reference is not null && string.Equals(Normalise(a.Reference), Normalise(b.Reference), StringComparison.Ordinal);
                var sameAmountClose = a.Total == b.Total && b.Date.DayNumber - a.Date.DayNumber <= 7;
                if (!sameReference && !sameAmountClose) continue;
                findings.Add(new Finding("duplicate-bill", sameReference ? FindingSeverity.High : FindingSeverity.Medium,
                    $"Possible duplicate bill from {parties.GetValueOrDefault(g.Key)}",
                    sameReference ? $"{b.Number} has the same supplier invoice number ({b.Reference}) as {a.Number}."
                                  : $"{b.Number} is for the same amount as {a.Number}, {b.Date.DayNumber - a.Date.DayNumber} days apart.",
                    b.Date, b.BaseTotal, "documents", b.Id));
            }
        }

        // Manual journals dated on a weekend, or posted at night (East Africa Time).
        var manual = await db.JournalEntries.AsNoTracking()
            .Where(j => j.CompanyId == companyId && j.Type == JournalType.Manual && j.Status == JournalStatus.Posted && j.EntryDate >= start && j.EntryDate <= end)
            .Select(j => new { j.Id, j.Number, j.EntryDate, j.PostedAt, j.PostedBy, Total = j.Lines.Sum(l => l.BaseDebit) }).ToListAsync(ct);
        foreach (var j in manual)
        {
            if (j.EntryDate.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
                findings.Add(new Finding("weekend-journal", FindingSeverity.Low, $"Manual journal {j.Number} dated on a {j.EntryDate.DayOfWeek}",
                    "Entries dated on non-working days are a common audit sample.", j.EntryDate, j.Total, "journals", j.Id));
            if (j.PostedAt is { } at && at.ToOffset(TimeSpan.FromHours(3)).Hour is < 6 or >= 21)
                findings.Add(new Finding("night-posting", FindingSeverity.Medium, $"Manual journal {j.Number} posted at {at.ToOffset(TimeSpan.FromHours(3)):HH:mm}",
                    $"Posted by {j.PostedBy} outside 06:00 to 21:00.", j.EntryDate, j.Total, "journals", j.Id));
        }

        // Large round-sum manual entries.
        var lines = await (
                from l in db.JournalLines
                join j in db.JournalEntries on l.JournalEntryId equals j.Id
                join a in db.Accounts on l.AccountId equals a.Id
                where j.CompanyId == companyId && j.Status == JournalStatus.Posted && j.Type != JournalType.Closing && j.EntryDate >= start && j.EntryDate <= end
                select new { JournalId = j.Id, j.Number, j.Type, j.EntryDate, l.AccountId, a.Code, a.Name, AccountType = a.Type, Amount = l.BaseDebit + l.BaseCredit, IsDebit = l.BaseDebit > 0 })
            .ToListAsync(ct);
        foreach (var l in lines.Where(l => l.Type == JournalType.Manual && l.Amount >= 100_000m && l.Amount % 10_000m == 0).DistinctBy(l => l.JournalId))
            findings.Add(new Finding("round-amount", FindingSeverity.Low, $"Round amount of {l.Amount:N0} in manual journal {l.Number}",
                $"Account {l.Code} {l.Name}. Round sums in manual entries are often estimates; check the support.", l.EntryDate, l.Amount, "journals", l.JournalId));

        // Amounts far above an account's usual size (more than four standard deviations above the past year's mean).
        var history = await (
                from l in db.JournalLines
                join j in db.JournalEntries on l.JournalEntryId equals j.Id
                where j.CompanyId == companyId && j.Status == JournalStatus.Posted && j.Type != JournalType.Closing
                      && j.EntryDate >= start.AddYears(-1) && j.EntryDate < start
                group l by l.AccountId into g
                select new { g.Key, Count = g.Count(), Sum = g.Sum(x => x.BaseDebit + x.BaseCredit), SumSq = g.Sum(x => (x.BaseDebit + x.BaseCredit) * (x.BaseDebit + x.BaseCredit)) })
            .ToDictionaryAsync(x => x.Key, ct);
        foreach (var l in lines)
        {
            if (!history.TryGetValue(l.AccountId, out var h) || h.Count < 20) continue;
            var mean = h.Sum / h.Count;
            var variance = Math.Max(h.SumSq / h.Count - mean * mean, 0m);
            var sd = (decimal)Math.Sqrt((double)variance);
            if (sd > 0 && l.Amount > mean + 4 * sd)
                findings.Add(new Finding("outlier", FindingSeverity.Medium, $"Unusually large amount on {l.Code} {l.Name}",
                    $"{l.Amount:N2} in {l.Number}, against a past-year average of {mean:N2} over {h.Count} entries.", l.EntryDate, l.Amount, "journals", l.JournalId));
        }

        // Accounts with no activity for a year, used again by a manual journal.
        var manualAccounts = lines.Where(l => l.Type == JournalType.Manual).Select(l => l.AccountId).Distinct().ToList();
        var dormant = await db.JournalLines.AsNoTracking()
            .Where(l => manualAccounts.Contains(l.AccountId))
            .Join(db.JournalEntries, l => l.JournalEntryId, j => j.Id, (l, j) => new { l.AccountId, j.EntryDate, j.Status })
            .Where(x => x.Status == JournalStatus.Posted && x.EntryDate < start)
            .GroupBy(x => x.AccountId).Select(g => new { g.Key, Last = g.Max(x => x.EntryDate) })
            .Where(x => x.Last < start.AddYears(-1)).ToListAsync(ct);
        foreach (var d in dormant)
        {
            var first = lines.Where(l => l.AccountId == d.Key && l.Type == JournalType.Manual).OrderBy(l => l.EntryDate).First();
            findings.Add(new Finding("dormant-account", FindingSeverity.Low, $"Dormant account {first.Code} {first.Name} used again",
                $"Last used {d.Last:d MMM yyyy}; now in manual journal {first.Number}.", first.EntryDate, first.Amount, "journals", first.JournalId));
        }

        var expenseDebits = lines.Where(l => l.AccountType == AccountType.Expense && l.IsDebit && l.Amount >= 10m).Select(l => l.Amount).ToList();
        var benford = Benford(expenseDebits);
        if (benford.Mad is > 0.015m)
            findings.Add(new Finding("benford", FindingSeverity.Medium, "Expense amounts do not follow the expected first-digit pattern",
                $"Mean absolute deviation {benford.Mad:0.0000} over {benford.Count} expense postings (above 0.015 is nonconformity). Look for split purchases or invented amounts.",
                null, null, null, null));

        return new AnomalyReport(start, end, findings.OrderByDescending(f => f.Severity).ThenBy(f => f.Date).ToList(), benford);
        static string? Normalise(string? s) => s?.Replace(" ", "").Replace("-", "").ToUpperInvariant();
    }

    public static BenfordTest Benford(IReadOnlyCollection<decimal> amounts)
    {
        var counts = new int[9];
        foreach (var amount in amounts)
        {
            var digit = amount.ToString(System.Globalization.CultureInfo.InvariantCulture).TrimStart('0', '.').FirstOrDefault(char.IsAsciiDigit);
            if (digit is >= '1' and <= '9') counts[digit - '1']++;
        }
        var n = counts.Sum();
        var observed = counts.Select(c => n == 0 ? 0m : Math.Round((decimal)c / n, 4)).ToList();
        if (n < 300) return new BenfordTest(n, observed, BenfordExpected, null, "Too few postings to test (300 needed)");
        var mad = Math.Round(observed.Zip(BenfordExpected, (o, e) => Math.Abs(o - e)).Average(), 4);
        var label = mad switch { < 0.006m => "Close conformity", < 0.012m => "Acceptable conformity", <= 0.015m => "Marginal conformity", _ => "Nonconformity" };
        return new BenfordTest(n, observed, BenfordExpected, mad, label);
    }

    public async Task<CashForecast> CashForecastAsync(Guid companyId, DateOnly asOf, int weeks, CancellationToken ct)
    {
        if (weeks is < 1 or > 52) throw new DomainException("validation", "Forecast from 1 to 52 weeks.");
        var company = await companies.GetAsync(companyId, ct);
        var decimals = (await companies.CurrenciesAsync(company, ct)).BaseDecimals;
        var bankAccounts = await db.BankAccounts.AsNoTracking().Where(b => b.CompanyId == companyId).Select(b => b.GlAccountId).ToListAsync(ct);
        var balances = await statements.BalancesAsync(companyId, null, asOf, excludeClosing: false, ct);
        var opening = bankAccounts.Distinct().Sum(a => balances.GetValueOrDefault(a));

        var flows = new List<(DateOnly Date, decimal Amount)>();
        DateOnly Expected(DateOnly due) => due <= asOf ? asOf.AddDays(1) : due;
        decimal atRisk = 0;
        foreach (var item in await trade.SnapshotAsync(companyId, TradeLedger.Receivables, asOf, null, ct))
        {
            if (item.IsCredit) continue;
            if (asOf.DayNumber - item.DueDate.DayNumber > 90) atRisk += item.BaseOutstanding;
            else flows.Add((Expected(item.DueDate), item.BaseOutstanding));
        }
        foreach (var item in await trade.SnapshotAsync(companyId, TradeLedger.Payables, asOf, null, ct))
        {
            if (!item.IsCredit) flows.Add((Expected(item.DueDate), -item.BaseOutstanding));
        }
        var claims = await db.ExpenseClaims.AsNoTracking().Where(c => c.CompanyId == companyId && c.Status == ExpenseClaimStatus.Posted).SumAsync(c => c.Total, ct);
        if (claims > 0) flows.Add((asOf.AddDays(1), -claims));

        var horizon = asOf.AddDays(7 * weeks);
        var templates = await db.RecurringInvoices.AsNoTracking()
            .Where(r => r.CompanyId == companyId && r.Status == Domain.Journals.RecurringStatus.Active && r.NextRunDate != null && r.NextRunDate <= horizon).ToListAsync(ct);
        var customerIds = templates.Select(t => t.CustomerId).Distinct().ToList();
        var customers = await db.Parties.AsNoTracking().Where(p => customerIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var taxIds = templates.SelectMany(t => t.Lines).Select(l => l.TaxCodeId).OfType<Guid>().Distinct().ToList();
        var taxes = await db.TaxCodes.AsNoTracking().Where(t => taxIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        foreach (var t in templates)
        {
            var customer = customers[t.CustomerId];
            var rate = await resolver.ExchangeRateAsync(company, customer.CurrencyCode, asOf, ct);
            var run = t.NextRunDate!.Value;
            var produced = 0;
            while (run <= horizon && (t.EndDate is null || run <= t.EndDate) && (t.Occurrences is null || t.PostedCount + produced < t.Occurrences))
            {
                var amount = t.Lines.Sum(l =>
                {
                    var net = l.Quantity * l.UnitPrice * (1 - l.DiscountPercent / 100m);
                    return net + (l.TaxCodeId is { } tax && taxes.TryGetValue(tax, out var code) && code.Kind == Domain.Tax.TaxKind.Vat ? net * code.RateOn(run) / 100m : 0m);
                });
                flows.Add((run.AddDays(customer.PaymentTermsDays), Money.Round(amount * rate, decimals)));
                produced++;
                run = Recurrence.Occurrence(t.StartDate, t.Frequency, t.Interval, t.PostedCount + produced);
            }
        }

        var result = new List<CashForecastWeek>();
        var balance = opening;
        for (var w = 0; w < weeks; w++)
        {
            var start = asOf.AddDays(1 + 7 * w);
            var end = start.AddDays(6);
            var inWeek = flows.Where(f => f.Date >= start && f.Date <= end).ToList();
            var receipts = inWeek.Where(f => f.Amount > 0).Sum(f => f.Amount);
            var payments = -inWeek.Where(f => f.Amount < 0).Sum(f => f.Amount);
            result.Add(new CashForecastWeek(w + 1, start, end, balance, receipts, payments, balance + receipts - payments));
            balance += receipts - payments;
        }
        var shortfall = result.FirstOrDefault(w => w.Closing < 0);
        return new CashForecast(asOf, company.BaseCurrency, opening, result, atRisk, result.Min(w => w.Closing), shortfall?.Start);
    }

    public async Task<KeyIndicators> KeyIndicatorsAsync(Guid companyId, DateOnly asOf, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var accounts = await db.Accounts.AsNoTracking().Where(a => a.CompanyId == companyId).ToDictionaryAsync(a => a.Id, a => a.Category, ct);
        var position = await statements.BalancesAsync(companyId, null, asOf, excludeClosing: false, ct);
        var yearStart = asOf.AddYears(-1).AddDays(1);
        var results = await statements.BalancesAsync(companyId, yearStart, asOf, excludeClosing: true, ct);
        decimal Of(Dictionary<Guid, decimal> source, params AccountCategory[] categories) =>
            source.Where(b => accounts.TryGetValue(b.Key, out var c) && categories.Contains(c)).Sum(b => b.Value);

        var cash = Of(position, AccountCategory.CashAndBank);
        var receivables = Of(position, AccountCategory.Receivables);
        var inventory = Of(position, AccountCategory.Inventory);
        var currentAssets = cash + receivables + inventory + Of(position, AccountCategory.OtherCurrentAsset);
        var payables = -Of(position, AccountCategory.Payables);
        var currentLiabilities = payables - Of(position, AccountCategory.TaxLiability, AccountCategory.OtherCurrentLiability);
        var revenue = -Of(results, AccountCategory.Revenue);
        var otherIncome = -Of(results, AccountCategory.OtherIncome);
        var costOfSales = Of(results, AccountCategory.CostOfSales);
        var operating = Of(results, AccountCategory.OperatingExpense);
        var expenses = results.Where(b => accounts.TryGetValue(b.Key, out var c) && c is AccountCategory.CostOfSales or AccountCategory.OperatingExpense
            or AccountCategory.FinanceCost or AccountCategory.IncomeTaxExpense).Sum(b => b.Value);
        var netProfit = revenue + otherIncome - expenses;
        var gross = revenue - costOfSales;

        // Net cash burn: average monthly fall in cash over the year, when cash fell.
        var cashYearAgo = Of(await statements.BalancesAsync(companyId, null, yearStart.AddDays(-1), excludeClosing: false, ct), AccountCategory.CashAndBank);
        decimal? burn = cash < cashYearAgo ? Math.Round((cashYearAgo - cash) / 12m, 2) : null;

        decimal? Ratio(decimal a, decimal b, int digits = 2) => b == 0 ? null : Math.Round(a / b, digits);
        return new KeyIndicators(asOf, company.BaseCurrency, cash, currentAssets, currentLiabilities, Ratio(currentAssets, currentLiabilities),
            Ratio(currentAssets - inventory, currentLiabilities), revenue, gross, Ratio(gross * 100, revenue, 1), netProfit, Ratio(netProfit * 100, revenue, 1),
            Ratio(receivables * 365, revenue, 0), Ratio(payables * 365, costOfSales + operating, 0), burn, burn is > 0 ? Math.Round(cash / burn.Value, 1) : null);
    }
}
