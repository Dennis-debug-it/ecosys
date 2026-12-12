using Ecosys.Finance.Domain.Banking;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services.Banking;

/// <summary>An uncleared or unmatched item. <see cref="IsOpeningItem"/> marks an item uncleared at cut-over; match to it with its id as the opening item.</summary>
public sealed record ReconciliationItem(Guid Id, DateOnly Date, string? Number, string? Reference, string? Description, decimal Amount, bool IsOpeningItem = false);

/// <summary>
/// The reconciliation as at a statement date. Adjusted book balance = book balance − receipts not yet in the
/// bank + payments not yet through the bank + bank-only items. It must equal the statement balance.
/// </summary>
public sealed record ReconciliationPreview(
    Guid BankAccountId, string CurrencyCode, DateOnly AsOf, decimal BookBalance,
    IReadOnlyList<ReconciliationItem> UnclearedReceipts, IReadOnlyList<ReconciliationItem> UnclearedPayments,
    IReadOnlyList<ReconciliationItem> UnmatchedStatementLines, IReadOnlyList<ReconciliationItem> BankOnlyItems,
    decimal AdjustedBookBalance, decimal? StatementBalance, decimal? Difference);

public sealed class BankReconciliationService(
    FinanceDbContext db,
    BankAccountService banks,
    StatementService statements,
    ICurrentUser user,
    TimeProvider clock)
{
    public async Task<ReconciliationPreview> PreviewAsync(Guid companyId, Guid bankAccountId, DateOnly asOf, decimal? statementBalance, CancellationToken ct)
    {
        var bank = await banks.GetAsync(companyId, bankAccountId, ct);
        var book = await statements.BookLinesQuery(companyId, bank, null, asOf).ToListAsync(ct);
        var cutOver = await statements.CutOverAsync(companyId, bank.Id, ct);
        var cutOverDate = cutOver?.Date;
        // With an opening position, statement lines up to the cut-over are history the opening statement balance already covers.
        var statement = await db.BankStatementLines.AsNoTracking()
            .Where(l => l.BankAccountId == bank.Id && l.Date <= asOf && (cutOverDate == null || l.Date > cutOverDate)).ToListAsync(ct);

        var clearedIds = statement.Where(l => l.MatchedJournalLineId is not null).Select(l => l.MatchedJournalLineId!.Value).ToHashSet();
        var uncleared = book.Where(b => !clearedIds.Contains(b.JournalLineId)).ToList();
        if (cutOver is not null)
        {
            // Ledger lines up to the cut-over count as cleared; the opening items still waiting for the bank take their place.
            uncleared.RemoveAll(cutOver.Covers);
            var clearedItems = statement.Where(l => l.MatchedOpeningItemId is not null).Select(l => l.MatchedOpeningItemId!.Value).ToHashSet();
            var items = await db.BankOpeningItems.AsNoTracking().Where(i => i.BankAccountId == bank.Id && i.Date <= asOf).ToListAsync(ct);
            uncleared.AddRange(items.Where(i => !clearedItems.Contains(i.Id)).Select(StatementService.OpeningLine));
        }

        // A voided receipt or payment that never reached the bank: the original and its reversal cancel out.
        var unclearedJournals = uncleared.Select(b => b.JournalId).ToHashSet();
        var netted = uncleared.Where(b => b.ReversesJournalId is { } original && unclearedJournals.Contains(original))
            .SelectMany(b => new[] { b.JournalId, b.ReversesJournalId!.Value }).ToHashSet();
        uncleared = uncleared.Where(b => !netted.Contains(b.JournalId)).ToList();

        // On the statement by this date, but in the books only later (or not at all).
        var bookIds = book.Select(b => b.JournalLineId).ToHashSet();
        var unmatched = statement.Where(l => !l.IsMatched).Select(Item).ToList();
        var bankOnly = statement.Where(l => l.MatchedJournalLineId is { } id && !bookIds.Contains(id)).Select(Item).ToList();

        var bookBalance = book.Sum(b => b.Amount);
        var receipts = uncleared.Where(b => b.Amount > 0).Select(Item).ToList();
        var payments = uncleared.Where(b => b.Amount < 0).Select(b => Item(b) with { Amount = -b.Amount }).ToList();
        var adjusted = bookBalance - receipts.Sum(r => r.Amount) + payments.Sum(p => p.Amount)
            + unmatched.Sum(u => u.Amount) + bankOnly.Sum(b => b.Amount);

        return new ReconciliationPreview(bank.Id, bank.CurrencyCode, asOf, bookBalance, receipts, payments, unmatched, bankOnly,
            adjusted, statementBalance, statementBalance - adjusted);
    }

    public async Task<BankReconciliation> CompleteAsync(Guid companyId, Guid bankAccountId, CompleteReconciliationRequest request, CancellationToken ct)
    {
        var preview = await PreviewAsync(companyId, bankAccountId, request.StatementDate, request.StatementBalance, ct);
        var bank = await banks.GetAsync(companyId, bankAccountId, ct);
        var cutOverDate = (await statements.CutOverAsync(companyId, bank.Id, ct))?.Date;
        var lines = await db.BankStatementLines
            .Where(l => l.BankAccountId == bank.Id && l.Date <= request.StatementDate && l.ReconciliationId == null
                && (l.MatchedJournalLineId != null || l.MatchedOpeningItemId != null) && (cutOverDate == null || l.Date > cutOverDate))
            .ToListAsync(ct);

        var reconciliation = BankReconciliation.Complete(bank, request.StatementDate, request.StatementBalance, preview.BookBalance,
            preview.UnclearedReceipts.Sum(r => r.Amount), preview.UnclearedPayments.Sum(p => p.Amount), preview.BankOnlyItems.Sum(b => b.Amount),
            lines, preview.UnmatchedStatementLines.Count, user.UserId, clock.GetUtcNow());
        db.BankReconciliations.Add(reconciliation);
        await db.SaveChangesAsync(ct);
        return reconciliation;
    }

    public async Task<List<BankReconciliation>> ListAsync(Guid companyId, Guid bankAccountId, CancellationToken ct)
    {
        await banks.GetAsync(companyId, bankAccountId, ct);
        return await db.BankReconciliations.AsNoTracking().Where(r => r.BankAccountId == bankAccountId).OrderByDescending(r => r.StatementDate).ToListAsync(ct);
    }

    private static ReconciliationItem Item(BookLine b) => new(b.JournalLineId, b.Date, b.Number, b.Reference, b.Description, b.Amount, b.IsOpeningItem);

    private static ReconciliationItem Item(BankStatementLine l) => new(l.Id, l.Date, null, l.Reference, l.Description, l.Amount);
}
