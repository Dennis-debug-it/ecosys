using System.Security.Cryptography;
using System.Text;
using Ecosys.Finance.Domain.Banking;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Ecosys.Finance.Infrastructure.Services.Banking;

public sealed record ImportResult(BankStatementImport Import, int Matched);

/// <summary>
/// A bank account's cut-over to Ecosys Finance: the last day in the old system, and the migrated opening balances
/// journal, which is dated the first day in Ecosys Finance but belongs to the old system's position.
/// </summary>
public sealed record CutOver(DateOnly Date, Guid? OpeningJournalId)
{
    /// <summary>True for a ledger line the opening position already accounts for.</summary>
    public bool Covers(BookLine line) => !line.IsOpeningItem && (line.Date <= Date || line.JournalId == OpeningJournalId);
}

/// <summary>A posted ledger line on a bank account's ledger account, with its journal's details.</summary>
/// <remarks>An item uncleared at cut-over is shown as a book line too, with <see cref="IsOpeningItem"/> set and its own id.</remarks>
public sealed record BookLine(Guid JournalLineId, Guid JournalId, string? Number, DateOnly Date, string? Reference, string Description,
    decimal Amount, Guid? ReversesJournalId, bool IsReversed, bool IsOpeningItem)
{
    /// <summary>A voided item: the original or its reversal. Real bank lines rarely belong to these.</summary>
    public bool IsVoidPair => IsReversed || ReversesJournalId is not null;
}

/// <summary>Statement import, matching statement lines to ledger lines, and booking bank-only items.</summary>
public sealed class StatementService(
    FinanceDbContext db,
    BankAccountService banks,
    CashService cash,
    ICurrentUser user,
    TimeProvider clock)
{
    /// <summary>How far apart the statement date and the ledger date may be for an automatic match on amount alone.</summary>
    public const int MatchWindowDays = 7;

    /// <summary>The window when the reference also matches, long enough for a cheque to clear.</summary>
    public const int ReferenceWindowDays = 90;

    public async Task<ImportResult> ImportAsync(Guid companyId, Guid bankAccountId, string fileName, string content, CancellationToken ct)
    {
        var bank = await banks.GetAsync(companyId, bankAccountId, ct);
        var parsed = StatementCsv.Parse(content);

        // Identical rows in one file (two equal M-Pesa charges on a day) stay distinct by their occurrence.
        var seen = new Dictionary<string, int>();
        var hashed = parsed.Select(p =>
        {
            var key = $"{p.Date:yyyy-MM-dd}|{p.Amount:0.####}|{p.Reference}|{p.Description}|{p.Balance:0.####}";
            seen[key] = seen.GetValueOrDefault(key) + 1;
            return (Line: p, Hash: Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{key}|{seen[key]}"))));
        }).ToList();

        var hashes = hashed.Select(h => h.Hash).ToList();
        var existing = (await db.BankStatementLines.AsNoTracking()
            .Where(l => l.BankAccountId == bank.Id && hashes.Contains(l.Hash)).Select(l => l.Hash).ToListAsync(ct)).ToHashSet();
        var fresh = hashed.Where(h => !existing.Contains(h.Hash)).ToList();

        var import = BankStatementImport.Create(bank, fileName, fresh.Count, hashed.Count - fresh.Count, user.UserId, clock.GetUtcNow());
        db.BankStatementImports.Add(import);
        db.BankStatementLines.AddRange(fresh.Select(h =>
            BankStatementLine.Create(bank, import.Id, h.Line.Date, h.Line.Description, h.Line.Reference, h.Line.Amount, h.Line.Balance, h.Hash)));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new ConflictException("concurrent_import", "The same statement is being imported at the same time. Try again.");
        }

        var matched = await AutoMatchAsync(companyId, bankAccountId, ct);
        return new ImportResult(import, matched);
    }

    public async Task<List<BankStatementLine>> ListLinesAsync(Guid companyId, Guid bankAccountId, bool? matched, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        await banks.GetAsync(companyId, bankAccountId, ct);
        var query = db.BankStatementLines.AsNoTracking().Where(l => l.BankAccountId == bankAccountId);
        if (matched is { } m)
            query = m ? query.Where(l => l.MatchedJournalLineId != null || l.MatchedOpeningItemId != null)
                : query.Where(l => l.MatchedJournalLineId == null && l.MatchedOpeningItemId == null);
        if (from is { } f) query = query.Where(l => l.Date >= f);
        if (to is { } t) query = query.Where(l => l.Date <= t);
        return await query.OrderBy(l => l.Date).ThenBy(l => l.Amount).Take(2000).ToListAsync(ct);
    }

    /// <summary>
    /// Matches unmatched statement lines to unmatched ledger lines of the same amount and direction within
    /// <see cref="MatchWindowDays"/> days. A reference found on both sides wins; then the closest date.
    /// </summary>
    public async Task<int> AutoMatchAsync(Guid companyId, Guid bankAccountId, CancellationToken ct)
    {
        var bank = await banks.GetAsync(companyId, bankAccountId, ct);
        var cutOver = await CutOverAsync(companyId, bank.Id, ct);
        var cutOverDate = cutOver?.Date;
        var statement = await db.BankStatementLines
            .Where(l => l.BankAccountId == bank.Id && l.MatchedJournalLineId == null && l.MatchedOpeningItemId == null && l.ReconciliationId == null)
            .Where(l => cutOverDate == null || l.Date > cutOverDate)
            .OrderBy(l => l.Date).ToListAsync(ct);
        if (statement.Count == 0) return 0;

        var from = statement.Min(l => l.Date).AddDays(-ReferenceWindowDays);
        var to = statement.Max(l => l.Date).AddDays(ReferenceWindowDays);
        var candidates = (await UnmatchedBookLinesAsync(companyId, bank, from, to, ct)).ToList();
        var openingItems = new Dictionary<Guid, BankOpeningItem>();
        if (cutOver is not null)
        {
            // Ledger lines up to the cut-over are represented by the opening position; its open items take their place.
            candidates.RemoveAll(cutOver.Covers);
            openingItems = (await UnmatchedOpeningItemsAsync(bank.Id, ct)).ToDictionary(i => i.Id);
            candidates.AddRange(openingItems.Values.Select(OpeningLine));
        }

        var matched = 0;
        foreach (var line in statement)
        {
            var text = $"{line.Reference} {line.Description}";
            bool Referenced(BookLine c) => Mentions(text, c.Reference) || Mentions(text, c.Number) || Mentions(c.Reference, line.Reference);
            var best = candidates
                .Where(c => c.Amount == line.Amount)
                .Select(c => (Line: c, Days: Math.Abs(c.Date.DayNumber - line.Date.DayNumber), Referenced: Referenced(c)))
                .Where(c => c.Days <= MatchWindowDays || (c.Referenced && c.Days <= ReferenceWindowDays))
                .OrderByDescending(c => c.Referenced)
                .ThenBy(c => c.Line.IsVoidPair)
                .ThenBy(c => c.Days)
                .Select(c => c.Line)
                .FirstOrDefault();
            if (best is null) continue;
            if (best.IsOpeningItem) line.MatchOpening(openingItems[best.JournalLineId], user.UserId, clock.GetUtcNow());
            else line.Match(best.JournalLineId, Math.Max(best.Amount, 0), Math.Max(-best.Amount, 0), user.UserId, clock.GetUtcNow());
            candidates.Remove(best);
            matched++;
        }
        await SaveAsync(ct);
        return matched;
    }

    public async Task<BankStatementLine> MatchAsync(Guid companyId, Guid bankAccountId, Guid lineId, MatchRequest request, CancellationToken ct)
    {
        var bank = await banks.GetAsync(companyId, bankAccountId, ct);
        var line = await LineAsync(bank, lineId, ct);
        bank.EnsureNotReconciled(line.Date);
        if ((request.JournalLineId is null) == (request.OpeningItemId is null))
            throw new DomainException("validation", "Give either a ledger line or an opening item to match.");
        if (request.OpeningItemId is { } itemId)
        {
            var item = await db.BankOpeningItems.SingleOrDefaultAsync(i => i.Id == itemId && i.BankAccountId == bank.Id, ct)
                ?? throw new NotFoundException("Opening item on this bank account", itemId);
            if (await db.BankStatementLines.AnyAsync(l => l.MatchedOpeningItemId == item.Id, ct))
                throw new ConflictException("already_matched", "That opening item is already matched to a statement line.");
            line.MatchOpening(item, user.UserId, clock.GetUtcNow());
            await SaveAsync(ct);
            return line;
        }
        var book = await BookLinesQuery(companyId, bank, null, null).SingleOrDefaultAsync(b => b.JournalLineId == request.JournalLineId!.Value, ct)
            ?? throw new NotFoundException("Ledger line on this bank account", request.JournalLineId!.Value);
        if (await db.BankStatementLines.AnyAsync(l => l.MatchedJournalLineId == book.JournalLineId, ct))
            throw new ConflictException("already_matched", "That ledger line is already matched to a statement line.");
        line.Match(book.JournalLineId, Math.Max(book.Amount, 0), Math.Max(-book.Amount, 0), user.UserId, clock.GetUtcNow());
        await SaveAsync(ct);
        return line;
    }

    public async Task<BankStatementLine> UnmatchAsync(Guid companyId, Guid bankAccountId, Guid lineId, CancellationToken ct)
    {
        var bank = await banks.GetAsync(companyId, bankAccountId, ct);
        var line = await LineAsync(bank, lineId, ct);
        line.Unmatch(bank);
        await SaveAsync(ct);
        return line;
    }

    /// <summary>Books a statement line that is not in the ledger (bank charges, interest) as a cashbook entry, and matches it.</summary>
    public async Task<CashbookEntry> BookLineAsync(Guid companyId, Guid bankAccountId, Guid lineId, StatementLineEntryRequest request, CancellationToken ct)
    {
        var bank = await banks.GetAsync(companyId, bankAccountId, ct);
        var line = await LineAsync(bank, lineId, ct);
        if (line.IsMatched) throw new ConflictException("already_matched", "This statement line is already matched.");

        var description = request.Description ?? line.Description ?? "Bank statement item";
        var entryRequest = new CashbookEntryRequest(bank.Id, line.Amount > 0 ? CashDirection.Receipt : CashDirection.Payment, line.Date,
            description, [new CashbookLineRequest(request.AccountId, description, Math.Abs(line.Amount), null, request.BranchId)], line.Reference);

        var entry = await cash.CreateEntryAsync(companyId, entryRequest, ct);
        var bankLine = await db.JournalLines.AsNoTracking().SingleAsync(l => l.JournalEntryId == entry.JournalId && l.AccountId == bank.GlAccountId, ct);
        line.Match(bankLine.Id, bankLine.Debit, bankLine.Credit, user.UserId, clock.GetUtcNow());
        await SaveAsync(ct);
        return entry;
    }

    /// <summary>Ledger lines on the bank's ledger account, in its currency, not yet matched to a statement line.</summary>
    internal async Task<List<BookLine>> UnmatchedBookLinesAsync(Guid companyId, BankAccount bank, DateOnly? from, DateOnly to, CancellationToken ct)
    {
        return await BookLinesQuery(companyId, bank, from, to, unmatchedOnly: true).ToListAsync(ct);
    }

    internal IQueryable<BookLine> BookLinesQuery(Guid companyId, BankAccount bank, DateOnly? from, DateOnly? to, bool unmatchedOnly = false)
    {
        var query =
            from line in db.JournalLines.AsNoTracking()
            join journal in db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
            where journal.CompanyId == companyId && journal.Status == JournalStatus.Posted
                && line.AccountId == bank.GlAccountId && line.CurrencyCode == bank.CurrencyCode && !line.IsBaseOnly
            select new { line, journal };
        if (from is { } f) query = query.Where(x => x.journal.EntryDate >= f);
        if (to is { } t) query = query.Where(x => x.journal.EntryDate <= t);
        if (unmatchedOnly) query = query.Where(x => !db.BankStatementLines.Any(s => s.MatchedJournalLineId == x.line.Id));
        return query.Select(x => new BookLine(x.line.Id, x.journal.Id, x.journal.Number, x.journal.EntryDate, x.journal.Reference,
            x.journal.Description, x.line.Debit - x.line.Credit, x.journal.ReversesJournalId,
            db.JournalEntries.Any(r => r.ReversesJournalId == x.journal.Id), false));
    }

    /// <summary>The bank account's cut-over, when an opening position is recorded.</summary>
    internal async Task<CutOver?> CutOverAsync(Guid companyId, Guid bankAccountId, CancellationToken ct)
    {
        var date = await db.BankOpeningPositions.AsNoTracking().Where(p => p.BankAccountId == bankAccountId)
            .Select(p => (DateOnly?)p.CutOverDate).SingleOrDefaultAsync(ct);
        return date is { } d ? new CutOver(d, await OpeningJournalIdAsync(companyId, ct)) : null;
    }

    internal async Task<Guid?> OpeningJournalIdAsync(Guid companyId, CancellationToken ct)
    {
        var key = Migration.ImportService.OpeningBalancesKey(companyId);
        return await db.JournalEntries.AsNoTracking()
            .Where(j => j.CompanyId == companyId && j.IdempotencyKey == key && j.Status == JournalStatus.Posted)
            .Select(j => (Guid?)j.Id).FirstOrDefaultAsync(ct);
    }

    /// <summary>Opening items that no statement line has cleared yet.</summary>
    internal async Task<List<BankOpeningItem>> UnmatchedOpeningItemsAsync(Guid bankAccountId, CancellationToken ct) =>
        await db.BankOpeningItems.Where(i => i.BankAccountId == bankAccountId && !db.BankStatementLines.Any(s => s.MatchedOpeningItemId == i.Id))
            .OrderBy(i => i.LineNumber).ToListAsync(ct);

    internal static BookLine OpeningLine(BankOpeningItem i) =>
        new(i.Id, Guid.Empty, null, i.Date, i.Reference, i.Description, i.Amount, null, false, true);

    private static bool Mentions(string? text, string? token) =>
        !string.IsNullOrWhiteSpace(text) && !string.IsNullOrWhiteSpace(token) && token.Trim().Length >= 4
        && text.Contains(token.Trim(), StringComparison.OrdinalIgnoreCase);

    private async Task<BankStatementLine> LineAsync(BankAccount bank, Guid lineId, CancellationToken ct) =>
        await db.BankStatementLines.SingleOrDefaultAsync(l => l.Id == lineId && l.BankAccountId == bank.Id, ct)
        ?? throw new NotFoundException("Statement line", lineId);

    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new ConflictException("already_matched", "A ledger line was matched by someone else at the same time. Reload and try again.");
        }
    }
}
