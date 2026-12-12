using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Reporting;

public sealed record TrialBalanceRow(
    Guid AccountId,
    string Code,
    string Name,
    AccountType Type,
    decimal PeriodDebit,
    decimal PeriodCredit,
    decimal Debit,
    decimal Credit);

/// <summary>
/// Trial balance in base currency. Debit and Credit show each account's closing balance on its side;
/// PeriodDebit and PeriodCredit show movements between From and AsOf.
/// </summary>
public sealed record TrialBalance(
    Guid CompanyId,
    string Currency,
    DateOnly? From,
    DateOnly AsOf,
    IReadOnlyList<TrialBalanceRow> Rows,
    decimal TotalDebit,
    decimal TotalCredit)
{
    public bool IsBalanced => TotalDebit == TotalCredit;
}

public sealed record LedgerLine(
    Guid JournalId,
    string? JournalNumber,
    DateOnly EntryDate,
    JournalType JournalType,
    string Description,
    string? Reference,
    string? SourceSystem,
    string? SourceReference,
    string CurrencyCode,
    decimal ExchangeRate,
    decimal Debit,
    decimal Credit,
    decimal BaseDebit,
    decimal BaseCredit,
    decimal RunningBalance);

/// <summary>
/// An account's postings with running balance: the drill-down from the trial balance to source journals. A busy account
/// can have tens of thousands of lines a month, so lines come a page at a time, in date and journal order. OpeningBalance
/// and ClosingBalance are for the whole range; PageOpeningBalance is the balance before the page's first line, and
/// NextCursor fetches the following page (null on the last).
/// </summary>
public sealed record AccountLedger(
    Guid AccountId,
    string Code,
    string Name,
    string Currency,
    DateOnly From,
    DateOnly To,
    decimal OpeningBalance,
    IReadOnlyList<LedgerLine> Lines,
    decimal ClosingBalance,
    decimal PageOpeningBalance,
    string? NextCursor);

public sealed class LedgerReports(FinanceDbContext db, CompanyContext companies)
{
    public const int MaxLedgerLines = 5000;
    public const int DefaultLedgerPage = 1000;
    public const int MaxExportLines = 200_000;

    public async Task<TrialBalance> TrialBalanceAsync(Guid companyId, DateOnly asOf, DateOnly? from, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        if (from > asOf)
            throw new DomainException("validation", "The start date must not be after the as-of date.");

        var postedLines =
            from line in db.JournalLines
            where line.CompanyId == companyId && line.IsPosted && line.EntryDate <= asOf
            select new { line.AccountId, line.EntryDate, line.BaseDebit, line.BaseCredit };

        var totals = await postedLines
            .GroupBy(l => l.AccountId)
            .Select(g => new
            {
                AccountId = g.Key,
                Debit = g.Sum(l => l.BaseDebit),
                Credit = g.Sum(l => l.BaseCredit),
                PeriodDebit = g.Sum(l => from == null || l.EntryDate >= from ? l.BaseDebit : 0m),
                PeriodCredit = g.Sum(l => from == null || l.EntryDate >= from ? l.BaseCredit : 0m),
            })
            .ToListAsync(ct);

        var accountIds = totals.Select(t => t.AccountId).ToList();
        var accounts = await db.Accounts.AsNoTracking()
            .Where(a => accountIds.Contains(a.Id))
            .ToDictionaryAsync(a => a.Id, ct);

        var rows = totals
            .Select(t =>
            {
                var account = accounts[t.AccountId];
                var net = t.Debit - t.Credit;
                return new TrialBalanceRow(account.Id, account.Code, account.Name, account.Type,
                    t.PeriodDebit, t.PeriodCredit, net > 0 ? net : 0m, net < 0 ? -net : 0m);
            })
            .Where(r => r.Debit != 0 || r.Credit != 0 || r.PeriodDebit != 0 || r.PeriodCredit != 0)
            .OrderBy(r => r.Code, StringComparer.Ordinal)
            .ToList();

        return new TrialBalance(companyId, company.BaseCurrency, from, asOf, rows, rows.Sum(r => r.Debit), rows.Sum(r => r.Credit));
    }

    public async Task<AccountLedger> AccountLedgerAsync(Guid companyId, Guid accountId, DateOnly from, DateOnly to, CancellationToken ct,
        string? after = null, int limit = DefaultLedgerPage)
    {
        var company = await companies.GetAsync(companyId, ct);
        if (from > to)
            throw new DomainException("validation", "The start date must not be after the end date.");
        if (limit < 1 || limit > MaxLedgerLines)
            throw new DomainException("validation", $"limit must be between 1 and {MaxLedgerLines}.");
        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == accountId && a.CompanyId == companyId, ct)
            ?? throw new NotFoundException("Account", accountId);

        var posted =
            from line in db.JournalLines
            join journal in db.JournalEntries on line.JournalEntryId equals journal.Id
            where line.AccountId == accountId && line.CompanyId == companyId && line.IsPosted && journal.CompanyId == companyId
            select new { line, journal };
        var inRange = posted.Where(x => x.line.EntryDate >= from && x.line.EntryDate <= to);

        // Balances need only the lines themselves, not their journals.
        var accountLines = db.JournalLines.Where(l => l.AccountId == accountId && l.CompanyId == companyId && l.IsPosted);
        var opening = await accountLines.Where(l => l.EntryDate < from).SumAsync(l => l.BaseDebit - l.BaseCredit, ct);
        var closing = opening + await accountLines.Where(l => l.EntryDate >= from && l.EntryDate <= to).SumAsync(l => l.BaseDebit - l.BaseCredit, ct);

        // Keyset paging: the page starts after the last line of the previous one, in (date, journal number, line number) order.
        var page = inRange;
        var pageOpening = opening;
        if (Cursor.Read(after) is var (date, number, lineNumber))
        {
            var before = inRange.Where(x => x.line.EntryDate < date
                || (x.line.EntryDate == date && (string.Compare(x.journal.Number, number) < 0
                    || (x.journal.Number == number && x.line.LineNumber <= lineNumber))));
            pageOpening += await before.SumAsync(x => x.line.BaseDebit - x.line.BaseCredit, ct);
            page = inRange.Where(x => x.line.EntryDate > date
                || (x.line.EntryDate == date && (string.Compare(x.journal.Number, number) > 0
                    || (x.journal.Number == number && x.line.LineNumber > lineNumber))));
        }

        var rows = await page
            .OrderBy(x => x.line.EntryDate).ThenBy(x => x.journal.Number).ThenBy(x => x.line.LineNumber)
            .Take(limit + 1)
            .Select(x => new
            {
                x.journal.Id, x.journal.Number, x.line.EntryDate, x.journal.Type, x.journal.Description, x.journal.Reference,
                x.journal.SourceSystem, x.journal.SourceReference, x.line.LineNumber,
                x.line.CurrencyCode, x.line.ExchangeRate, x.line.Debit, x.line.Credit, x.line.BaseDebit, x.line.BaseCredit,
                LineDescription = x.line.Description,
            })
            .ToListAsync(ct);
        var more = rows.Count > limit;
        if (more) rows.RemoveAt(rows.Count - 1);

        var running = pageOpening;
        var lines = rows.Select(r =>
        {
            running += r.BaseDebit - r.BaseCredit;
            return new LedgerLine(r.Id, r.Number, r.EntryDate, r.Type, r.LineDescription ?? r.Description, r.Reference,
                r.SourceSystem, r.SourceReference, r.CurrencyCode, r.ExchangeRate, r.Debit, r.Credit, r.BaseDebit, r.BaseCredit, running);
        }).ToList();
        var next = more ? Cursor.Write(rows[^1].EntryDate, rows[^1].Number!, rows[^1].LineNumber) : null;

        return new AccountLedger(account.Id, account.Code, account.Name, company.BaseCurrency, from, to, opening, lines, closing, pageOpening, next);
    }

    /// <summary>Every line of the range, page by page, for exports. Refused above the limit, so an export stays a sensible size.</summary>
    public async Task<AccountLedger> FullAccountLedgerAsync(Guid companyId, Guid accountId, DateOnly from, DateOnly to, int maxLines, CancellationToken ct)
    {
        var first = await AccountLedgerAsync(companyId, accountId, from, to, ct, null, MaxLedgerLines);
        var lines = first.Lines.ToList();
        for (var cursor = first.NextCursor; cursor is not null;)
        {
            if (lines.Count >= maxLines)
                throw new DomainException("too_many_lines", $"More than {maxLines:N0} postings in this range. Narrow the dates.");
            var page = await AccountLedgerAsync(companyId, accountId, from, to, ct, cursor, MaxLedgerLines);
            lines.AddRange(page.Lines);
            cursor = page.NextCursor;
        }
        return first with { Lines = lines, PageOpeningBalance = first.OpeningBalance, NextCursor = null };
    }

    /// <summary>An opaque position in a ledger: the date, journal number and line number of the last line shown.</summary>
    private static class Cursor
    {
        public static string Write(DateOnly date, string number, int lineNumber) =>
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{date:yyyy-MM-dd}|{number}|{lineNumber}"))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');

        public static (DateOnly Date, string Number, int LineNumber)? Read(string? cursor)
        {
            if (string.IsNullOrEmpty(cursor)) return null;
            try
            {
                var padded = cursor.Replace('-', '+').Replace('_', '/');
                padded += new string('=', (4 - padded.Length % 4) % 4);
                var parts = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(padded)).Split('|');
                return (DateOnly.ParseExact(parts[0], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), parts[1],
                    int.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture));
            }
            catch (Exception ex) when (ex is FormatException or IndexOutOfRangeException or ArgumentException)
            {
                throw new DomainException("validation", "The ledger cursor is not valid. Start again from the first page.");
            }
        }
    }
}
