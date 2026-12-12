using Ecosys.Finance.Domain.Banking;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services.Banking;

public sealed record BankOpeningItemRequest(DateOnly Date, string Description, decimal Amount, string? Reference = null);

/// <summary>
/// The bank reconciliation at cut-over. Items are receipts not yet credited (positive) and payments not yet
/// presented (negative), as at the cut-over date, in the bank account's currency.
/// </summary>
public sealed record SetBankOpeningRequest(DateOnly CutOverDate, decimal StatementBalance, IReadOnlyList<BankOpeningItemRequest>? Items = null);

/// <summary>Records the opening reconciliation of a bank account migrated from another system.</summary>
public sealed class BankOpeningService(
    FinanceDbContext db,
    BankAccountService banks,
    StatementService statements,
    CompanyContext companies,
    ICurrentUser user,
    TimeProvider clock)
{
    public async Task<BankOpeningPosition?> GetAsync(Guid companyId, Guid bankAccountId, CancellationToken ct)
    {
        var bank = await banks.GetAsync(companyId, bankAccountId, ct);
        return await FindAsync(bank.Id, tracked: false, ct);
    }

    /// <summary>Sets or replaces the opening position. Replacing is allowed until an item is matched or a reconciliation is completed.</summary>
    public async Task<BankOpeningPosition> SetAsync(Guid companyId, Guid bankAccountId, SetBankOpeningRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var bank = await banks.GetAsync(companyId, bankAccountId, ct);
        var currencies = await companies.CurrenciesAsync(company, ct);

        var items = (request.Items ?? []).Select(i => new BankOpeningItemSpec(i.Date, i.Description, i.Amount, i.Reference)).ToList();
        var position = BankOpeningPosition.Create(bank, request.CutOverDate, request.StatementBalance, items,
            currencies.DecimalsOf(bank.CurrencyCode), user.UserId, clock.GetUtcNow());

        var existing = await FindAsync(bank.Id, tracked: true, ct);
        if (existing is not null)
        {
            var itemIds = existing.Items.Select(i => i.Id).ToList();
            if (await db.BankStatementLines.AnyAsync(l => l.MatchedOpeningItemId != null && itemIds.Contains(l.MatchedOpeningItemId.Value), ct))
                throw new ConflictException("opening_in_use", "A statement line is already matched to an opening item. Unmatch it before replacing the opening position.");
            db.BankOpeningPositions.Remove(existing);
        }

        // The books at cut-over: everything dated up to it, plus the migrated opening balances journal.
        var cutOver = new CutOver(position.CutOverDate, await statements.OpeningJournalIdAsync(companyId, ct));
        var book = await statements.BookLinesQuery(companyId, bank, null, null).ToListAsync(ct);
        position.EnsureAgreesWith(book.Where(cutOver.Covers).Sum(b => b.Amount), bank.CurrencyCode);

        db.BankOpeningPositions.Add(position);
        await db.SaveChangesAsync(ct);
        return position;
    }

    internal async Task<BankOpeningPosition?> FindAsync(Guid bankAccountId, bool tracked, CancellationToken ct)
    {
        var query = db.BankOpeningPositions.Include(p => p.Items).Where(p => p.BankAccountId == bankAccountId);
        return await (tracked ? query : query.AsNoTracking()).SingleOrDefaultAsync(ct);
    }
}
