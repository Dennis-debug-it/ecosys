using Ecosys.Finance.Domain.Banking;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services.Banking;

public sealed record ReconciliationItem(Guid Id, DateOnly Date, string? Number, string? Reference, string? Description, decimal Amount);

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
        var statement = await db.BankStatementLines.AsNoTracking().Where(l => l.BankAccountId == bank.Id && l.Date <= asOf).ToListAsync(ct);

        var clearedIds = statement.Where(l => l.MatchedJournalLineId is not null).Select(l => l.MatchedJournalLineId!.Value).ToHashSet();
        var uncleared = book.Where(b => !clearedIds.Contains(b.JournalLineId)).ToList();

        // A voided receipt or payment that never reached the bank: the original and its reversal cancel out.
        var unclearedJournals = uncleared.Select(b => b.JournalId).ToHashSet();
        var netted = uncleared.Where(b => b.ReversesJournalId is { } original && unclearedJournals.Contains(original))
            .SelectMany(b => new[] { b.JournalId, b.ReversesJournalId!.Value }).ToHashSet();
        uncleared = uncleared.Where(b => !netted.Contains(b.JournalId)).ToList();

        // On the statement by this date, but in the books only later (or not at all).
        var bookIds = book.Select(b => b.JournalLineId).ToHashSet();
        var unmatched = statement.Where(l => l.MatchedJournalLineId is null).Select(Item).ToList();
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
        var lines = await db.BankStatementLines
            .Where(l => l.BankAccountId == bank.Id && l.Date <= request.StatementDate && l.ReconciliationId == null && l.MatchedJournalLineId != null)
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

    private static ReconciliationItem Item(BookLine b) => new(b.JournalLineId, b.Date, b.Number, b.Reference, b.Description, b.Amount);

    private static ReconciliationItem Item(BankStatementLine l) => new(l.Id, l.Date, null, l.Reference, l.Description, l.Amount);
}
