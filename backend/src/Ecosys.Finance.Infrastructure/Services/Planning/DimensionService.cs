using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Dimensions;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services.Planning;

public sealed record DimensionRequest(DimensionType Type, string Code, string Name, Guid? ParentId = null, string? ManagerUserId = null, bool IsActive = true);

public sealed record DimensionUpdateRequest(string Name, Guid? ParentId, string? ManagerUserId, bool IsActive);

public sealed record ProjectDetailsRequest(Guid? CustomerId, DateOnly? StartDate, DateOnly? EndDate, decimal? ContractValue, ProjectStatus Status,
    ProjectKind Kind = ProjectKind.Project, decimal? EstimatedTotalCost = null);

public sealed record DimensionRulesRequest(Guid AccountId, IReadOnlyList<DimensionType> Required);

/// <summary>Cost centres, departments and projects, and the accounts that need them.</summary>
public sealed class DimensionService(FinanceDbContext db, CompanyContext companies)
{
    public async Task<List<Dimension>> ListAsync(Guid companyId, DimensionType? type, bool includeInactive, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var query = db.Dimensions.AsNoTracking().Where(d => d.CompanyId == companyId);
        if (type is { } t) query = query.Where(d => d.Type == t);
        if (!includeInactive) query = query.Where(d => d.IsActive);
        return await query.OrderBy(d => d.Type).ThenBy(d => d.Code).ToListAsync(ct);
    }

    public async Task<Dimension> GetAsync(Guid companyId, Guid id, CancellationToken ct) =>
        await db.Dimensions.SingleOrDefaultAsync(d => d.Id == id && d.CompanyId == companyId, ct)
        ?? throw new NotFoundException("Dimension", id);

    public async Task<Dimension> CreateAsync(Guid companyId, DimensionRequest request, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var dimension = Dimension.Create(companyId, request.Type, request.Code, request.Name, request.ParentId, request.ManagerUserId);
        if (!request.IsActive) dimension.Update(request.Name, request.ParentId, request.ManagerUserId, false);
        await EnsureParentAsync(dimension, request.ParentId, ct);
        if (await db.Dimensions.AnyAsync(d => d.CompanyId == companyId && d.Type == request.Type && d.Code == dimension.Code, ct))
            throw new ConflictException("duplicate_code", $"{dimension.Label} {dimension.Code} already exists.");
        db.Dimensions.Add(dimension);
        await db.SaveChangesAsync(ct);
        return dimension;
    }

    public async Task<Dimension> UpdateAsync(Guid companyId, Guid id, DimensionUpdateRequest request, CancellationToken ct)
    {
        var dimension = await GetAsync(companyId, id, ct);
        await EnsureParentAsync(dimension, request.ParentId, ct);
        dimension.Update(request.Name, request.ParentId, request.ManagerUserId, request.IsActive);
        await db.SaveChangesAsync(ct);
        return dimension;
    }

    public async Task<Dimension> SetProjectAsync(Guid companyId, Guid id, ProjectDetailsRequest request, CancellationToken ct)
    {
        var dimension = await GetAsync(companyId, id, ct);
        if (request.CustomerId is { } customer
            && !await db.Parties.AnyAsync(p => p.Id == customer && p.CompanyId == companyId && p.Ledger == TradeLedger.Receivables, ct))
            throw new NotFoundException("Customer", customer);
        dimension.SetProject(request.CustomerId, request.StartDate, request.EndDate, request.ContractValue, request.Status, request.Kind, request.EstimatedTotalCost);
        await db.SaveChangesAsync(ct);
        return dimension;
    }

    public async Task<List<DimensionRule>> RulesAsync(Guid companyId, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        return await db.DimensionRules.AsNoTracking().Where(r => r.CompanyId == companyId).ToListAsync(ct);
    }

    /// <summary>Replaces the dimensions an account requires.</summary>
    public async Task<List<DimensionRule>> SetRulesAsync(Guid companyId, DimensionRulesRequest request, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        if (!await db.Accounts.AnyAsync(a => a.Id == request.AccountId && a.CompanyId == companyId, ct))
            throw new NotFoundException("Account", request.AccountId);
        var existing = await db.DimensionRules.Where(r => r.CompanyId == companyId && r.AccountId == request.AccountId).ToListAsync(ct);
        db.DimensionRules.RemoveRange(existing.Where(r => !request.Required.Contains(r.Type)));
        foreach (var type in request.Required.Distinct().Where(t => existing.All(r => r.Type != t)))
            db.DimensionRules.Add(new DimensionRule(companyId, request.AccountId, type));
        await db.SaveChangesAsync(ct);
        return await db.DimensionRules.AsNoTracking().Where(r => r.CompanyId == companyId && r.AccountId == request.AccountId).ToListAsync(ct);
    }

    private async Task EnsureParentAsync(Dimension dimension, Guid? parentId, CancellationToken ct)
    {
        if (parentId is not { } id) return;
        var all = await db.Dimensions.AsNoTracking().Where(d => d.CompanyId == dimension.CompanyId && d.Type == dimension.Type)
            .Select(d => new { d.Id, d.ParentId }).ToDictionaryAsync(d => d.Id, d => d.ParentId, ct);
        if (!all.ContainsKey(id)) throw new NotFoundException($"Parent {dimension.Label.ToLowerInvariant()}", id);
        // Walk up from the new parent: reaching this dimension would make a loop.
        for (Guid? at = id; at is { } current; at = all.GetValueOrDefault(current))
        {
            if (current == dimension.Id) throw new DomainException("validation", "That parent would make a loop.");
        }
    }
}
