using System.Text.RegularExpressions;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services.Insights;

/// <summary>Where a line is being entered: a sales or supplier document, or a cashbook entry.</summary>
public enum SuggestionContext
{
    Sales,
    Purchases,
    Cashbook,
}

/// <summary>An account (with the tax code and dimensions most used with it) and why it is suggested.</summary>
public sealed record AccountSuggestion(Guid AccountId, Guid? TaxCodeId, Guid? CostCentreId, Guid? DepartmentId, Guid? ProjectId,
    decimal Confidence, int Uses, DateOnly LastUsed, string Reason);

/// <summary>
/// Suggests how to code a line from how this company coded similar lines before: the same supplier or customer, and
/// descriptions sharing words. It only proposes; the person entering the line chooses. Nothing leaves the database.
/// </summary>
public sealed partial class CategorisationService(FinanceDbContext db, CompanyContext companies, TimeProvider clock)
{
    /// <summary>History older than this is not consulted.</summary>
    public const int LookbackDays = 730;

    private const int MaxLines = 3000;
    private const double HalfLifeDays = 180;

    private static readonly HashSet<string> StopWords =
        ["the", "and", "for", "from", "with", "ltd", "limited", "plc", "inv", "invoice", "bill", "payment", "paid", "being", "ref", "kes", "usd", "per"];

    private sealed record History(Guid AccountId, Guid? TaxCodeId, Guid? CostCentreId, Guid? DepartmentId, Guid? ProjectId, string Description, DateOnly Date, bool SameParty);

    public async Task<List<AccountSuggestion>> SuggestAsync(Guid companyId, SuggestionContext context, string? description, Guid? partyId,
        CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var words = Words(description);
        if (words.Count == 0 && partyId is null) return [];
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var since = today.AddDays(-LookbackDays);
        var patterns = words.OrderByDescending(w => w.Length).Take(3).Select(w => $"%{w}%").ToList();

        var history = new List<History>();
        if (context == SuggestionContext.Cashbook)
        {
            var query = from l in db.CashbookLines.AsNoTracking()
                        join e in db.CashbookEntries.AsNoTracking() on l.EntryId equals e.Id
                        where e.CompanyId == companyId && e.JournalId != null && e.VoidDate == null && e.Date >= since
                        select new { l, e.Date };
            query = patterns.Count == 0 ? query.Where(_ => false)
                : query.Where(x => patterns.Any(p => EF.Functions.ILike(x.l.Description, p)));
            history.AddRange((await query.OrderByDescending(x => x.Date).Take(MaxLines).ToListAsync(ct))
                .Select(x => new History(x.l.AccountId, x.l.TaxCodeId, x.l.CostCentreId, x.l.DepartmentId, x.l.ProjectId, x.l.Description, x.Date, false)));
        }
        else
        {
            var ledger = context == SuggestionContext.Sales ? TradeLedger.Receivables : TradeLedger.Payables;
            var query = from l in db.TradeDocumentLines.AsNoTracking()
                        join d in db.TradeDocuments.AsNoTracking() on l.DocumentId equals d.Id
                        where d.CompanyId == companyId && d.Ledger == ledger && d.Kind == TradeDocumentKind.Invoice
                              && d.Status != DocumentStatus.Draft && d.Status != DocumentStatus.Voided && d.Date >= since
                        select new { l, d.Date, d.PartyId };
            query = query.Where(x => (partyId != null && x.PartyId == partyId) || patterns.Any(p => EF.Functions.ILike(x.l.Description, p)));
            history.AddRange((await query.OrderByDescending(x => x.Date).Take(MaxLines).ToListAsync(ct))
                .Select(x => new History(x.l.AccountId, x.l.TaxCodeId, x.l.CostCentreId, x.l.DepartmentId, x.l.ProjectId, x.l.Description, x.Date, x.PartyId == partyId)));
        }

        return Rank(history, words, today);
    }

    private static List<AccountSuggestion> Rank(List<History> history, HashSet<string> words, DateOnly today)
    {
        var scored = history.Select(h =>
        {
            var theirs = Words(h.Description);
            var overlap = words.Count == 0 || theirs.Count == 0 ? 0d : (double)words.Intersect(theirs).Count() / words.Union(theirs).Count();
            var similarity = (h.SameParty ? 0.6 : 0d) + overlap;
            var recency = Math.Pow(0.5, (today.DayNumber - h.Date.DayNumber) / HalfLifeDays);
            return (h, Score: similarity * recency);
        }).Where(x => x.Score > 0.01).ToList();
        var total = scored.Sum(x => x.Score);
        if (total == 0) return [];

        return scored.GroupBy(x => x.h.AccountId).Select(g =>
        {
            var lines = g.Select(x => x.h).ToList();
            T? Commonest<T>(Func<History, T?> pick) where T : struct =>
                lines.GroupBy(pick).OrderByDescending(x => x.Count()).ThenByDescending(x => x.Max(l => l.Date)).First().Key;
            var sameParty = lines.Count(l => l.SameParty);
            var reason = sameParty > 0
                ? $"Used on {sameParty} of this party's past line{(sameParty == 1 ? "" : "s")}" + (lines.Count > sameParty ? $" and {lines.Count - sameParty} similar line{(lines.Count - sameParty == 1 ? "" : "s")}" : "")
                : $"Used on {lines.Count} past line{(lines.Count == 1 ? "" : "s")} with similar descriptions";
            return new AccountSuggestion(g.Key, Commonest(l => l.TaxCodeId), Commonest(l => l.CostCentreId), Commonest(l => l.DepartmentId),
                Commonest(l => l.ProjectId), Math.Round((decimal)(g.Sum(x => x.Score) / total), 2), lines.Count, lines.Max(l => l.Date), reason);
        }).OrderByDescending(s => s.Confidence).ThenByDescending(s => s.LastUsed).Take(3).ToList();
    }

    /// <summary>Lower-case words of three letters or more, without numbers (invoice numbers, dates, amounts) and filler.</summary>
    public static HashSet<string> Words(string? text) =>
        string.IsNullOrWhiteSpace(text) ? []
            : WordPattern().Matches(text.ToLowerInvariant()).Select(m => m.Value).Where(w => w.Length >= 3 && !StopWords.Contains(w)).ToHashSet();

    [GeneratedRegex("[a-z]+")]
    private static partial Regex WordPattern();
}
