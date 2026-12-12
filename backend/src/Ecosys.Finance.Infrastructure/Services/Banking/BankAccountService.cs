using Ecosys.Finance.Domain.Banking;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services.Banking;

public sealed record BankAccountBalance(BankAccount Account, decimal Balance, decimal BaseBalance);

public sealed class BankAccountService(FinanceDbContext db, CompanyContext companies)
{
    public async Task<List<BankAccount>> ListAsync(Guid companyId, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        return await db.BankAccounts.AsNoTracking().Where(b => b.CompanyId == companyId).OrderBy(b => b.Code).ToListAsync(ct);
    }

    public async Task<BankAccount> GetAsync(Guid companyId, Guid bankAccountId, CancellationToken ct) =>
        await db.BankAccounts.SingleOrDefaultAsync(b => b.Id == bankAccountId && b.CompanyId == companyId, ct)
        ?? throw new NotFoundException("Bank account", bankAccountId);

    public async Task<BankAccount> CreateAsync(Guid companyId, CreateBankAccountRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var gl = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == request.GlAccountId && a.CompanyId == companyId, ct)
            ?? throw new NotFoundException("Account", request.GlAccountId);
        var account = BankAccount.Create(companyId, request.Code, request.Name, request.Kind, gl, company.BaseCurrency,
            request.BankName, request.AccountNumber, request.BranchCode);
        if (await db.BankAccounts.AnyAsync(b => b.CompanyId == companyId && (b.Code == account.Code || b.GlAccountId == gl.Id), ct))
            throw new ConflictException("duplicate", $"Bank account {account.Code} or ledger account {gl.Code} is already set up.");
        db.BankAccounts.Add(account);
        await db.SaveChangesAsync(ct);
        return account;
    }

    public async Task<BankAccount> UpdateAsync(Guid companyId, Guid bankAccountId, UpdateBankAccountRequest request, CancellationToken ct)
    {
        var account = await GetAsync(companyId, bankAccountId, ct);
        account.Update(request.Name, request.BankName, request.AccountNumber, request.BranchCode, request.IsActive);
        await db.SaveChangesAsync(ct);
        return account;
    }

    /// <summary>The cash position: every account's balance in its own currency and in base currency.</summary>
    public async Task<List<BankAccountBalance>> PositionAsync(Guid companyId, DateOnly asOf, CancellationToken ct)
    {
        var accounts = await ListAsync(companyId, ct);
        var glIds = accounts.Select(a => a.GlAccountId).ToList();
        var sums = await LedgerLines(companyId, asOf).Where(l => glIds.Contains(l.AccountId))
            .GroupBy(l => new { l.AccountId, l.CurrencyCode })
            .Select(g => new { g.Key.AccountId, g.Key.CurrencyCode, Amount = g.Sum(l => l.Debit - l.Credit), Base = g.Sum(l => l.BaseDebit - l.BaseCredit) })
            .ToListAsync(ct);
        return accounts.Select(a => new BankAccountBalance(a,
            sums.Where(s => s.AccountId == a.GlAccountId && s.CurrencyCode == a.CurrencyCode).Sum(s => s.Amount),
            sums.Where(s => s.AccountId == a.GlAccountId).Sum(s => s.Base))).ToList();
    }

    /// <summary>Posted journal lines up to a date.</summary>
    internal IQueryable<Domain.Journals.JournalLine> LedgerLines(Guid companyId, DateOnly asOf) =>
        from line in db.JournalLines.AsNoTracking()
        join journal in db.JournalEntries on line.JournalEntryId equals journal.Id
        where journal.CompanyId == companyId && journal.Status == Domain.Journals.JournalStatus.Posted && journal.EntryDate <= asOf
        select line;
}
