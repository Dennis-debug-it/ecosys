using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services;

public sealed class AccountService(FinanceDbContext db, CompanyContext companies)
{
    public async Task<List<Account>> ListAsync(Guid companyId, bool includeInactive, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var query = db.Accounts.AsNoTracking().Where(a => a.CompanyId == companyId);
        if (!includeInactive) query = query.Where(a => a.IsActive);
        return await query.OrderBy(a => a.Code).ToListAsync(ct);
    }

    public async Task<Account> GetAsync(Guid companyId, Guid accountId, CancellationToken ct) =>
        await db.Accounts.SingleOrDefaultAsync(a => a.Id == accountId && a.CompanyId == companyId, ct)
        ?? throw new NotFoundException("Account", accountId);

    public async Task<Account> CreateAsync(Guid companyId, CreateAccountRequest request, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var account = Account.Create(companyId, request.Code, request.Name, request.Type, request.ParentId,
            request.IsPostable, request.IsControlAccount, request.CurrencyCode, request.Category);
        account.SetCostType(request.CostType);

        if (await db.Accounts.AnyAsync(a => a.CompanyId == companyId && a.Code == account.Code, ct))
            throw new ConflictException("duplicate_code", $"An account with code {account.Code} already exists.");
        if (account.CurrencyCode is not null && !await db.Currencies.AnyAsync(c => c.Code == account.CurrencyCode, ct))
            throw new DomainException("unknown_currency", $"Currency {account.CurrencyCode} is not set up.");
        await EnsureValidParentAsync(companyId, account, request.ParentId, ct);

        db.Accounts.Add(account);
        await db.SaveChangesAsync(ct);
        return account;
    }

    public async Task<Account> UpdateAsync(Guid companyId, Guid accountId, UpdateAccountRequest request, CancellationToken ct)
    {
        var account = await GetAsync(companyId, accountId, ct);
        account.Rename(request.Name);
        account.SetParent(request.ParentId);
        if (request.Category is not null) account.SetCategory(request.Category);
        account.SetCostType(request.CostType);
        await EnsureValidParentAsync(companyId, account, request.ParentId, ct);
        if (request.IsActive) account.Activate();
        else account.Deactivate();

        await db.SaveChangesAsync(ct);
        return account;
    }

    /// <summary>A parent must be a header account of the same company and type, and the hierarchy must not loop.</summary>
    private async Task EnsureValidParentAsync(Guid companyId, Account account, Guid? parentId, CancellationToken ct)
    {
        if (parentId is null) return;

        var parents = await db.Accounts.AsNoTracking()
            .Where(a => a.CompanyId == companyId)
            .Select(a => new { a.Id, a.ParentId, a.IsPostable, a.Type, a.Code })
            .ToDictionaryAsync(a => a.Id, ct);

        if (!parents.TryGetValue(parentId.Value, out var parent))
            throw new NotFoundException("Parent account", parentId.Value);
        if (parent.IsPostable)
            throw new DomainException("validation", $"Parent account {parent.Code} must be a header (non-postable) account.");
        if (parent.Type != account.Type)
            throw new DomainException("validation", $"Parent account {parent.Code} is {parent.Type}; it cannot hold a {account.Type} account.");

        var depth = 0;
        for (Guid? cursor = parentId; cursor is { } id; cursor = parents.TryGetValue(id, out var p) ? p.ParentId : null)
        {
            if (id == account.Id || ++depth > parents.Count)
                throw new DomainException("validation", "That parent would make the account hierarchy loop.");
        }
    }
}
