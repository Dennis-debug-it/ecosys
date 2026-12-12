using Ecosys.Finance.Domain.Budgets;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services.Insights;

public sealed record VarianceCommentRequest(Guid AccountId, DateOnly From, DateOnly To, string Text, Guid? DimensionId = null, DateOnly? FollowUpBy = null);

public sealed record VarianceCommentEdit(string Text, DateOnly? FollowUpBy = null);

/// <summary>Explanations of variances kept with the period's figures.</summary>
public sealed class VarianceCommentService(FinanceDbContext db, CompanyContext companies, ICurrentUser user, TimeProvider clock)
{
    /// <summary>Comments for periods that overlap the range, newest first; optionally for one account.</summary>
    public async Task<List<VarianceComment>> ListAsync(Guid companyId, DateOnly from, DateOnly to, Guid? accountId, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var query = db.VarianceComments.AsNoTracking().Where(c => c.CompanyId == companyId && c.From <= to && c.To >= from);
        if (accountId is { } a) query = query.Where(c => c.AccountId == a);
        return await query.OrderByDescending(c => c.CreatedAt).Take(500).ToListAsync(ct);
    }

    public async Task<VarianceComment> AddAsync(Guid companyId, VarianceCommentRequest request, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == request.AccountId && a.CompanyId == companyId, ct)
            ?? throw new NotFoundException("Account", request.AccountId);
        if (account.Type is not (AccountType.Revenue or AccountType.Expense))
            throw new DomainException("validation", "Variance comments are for income and expense accounts.");
        if (request.DimensionId is { } d && !await db.Dimensions.AnyAsync(x => x.Id == d && x.CompanyId == companyId, ct))
            throw new NotFoundException("Dimension", d);
        var comment = new VarianceComment(companyId, account.Id, request.From, request.To, request.DimensionId, request.Text, user.UserId, request.FollowUpBy,
            clock.GetUtcNow());
        db.VarianceComments.Add(comment);
        await db.SaveChangesAsync(ct);
        return comment;
    }

    public async Task<VarianceComment> EditAsync(Guid companyId, Guid id, VarianceCommentEdit request, CancellationToken ct)
    {
        var comment = await FindAsync(companyId, id, ct);
        comment.EnsureAuthor(user.UserId);
        comment.Edit(request.Text, request.FollowUpBy, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return comment;
    }

    public async Task DeleteAsync(Guid companyId, Guid id, CancellationToken ct)
    {
        var comment = await FindAsync(companyId, id, ct);
        comment.EnsureAuthor(user.UserId);
        db.VarianceComments.Remove(comment);
        await db.SaveChangesAsync(ct);
    }

    private async Task<VarianceComment> FindAsync(Guid companyId, Guid id, CancellationToken ct) =>
        await db.VarianceComments.SingleOrDefaultAsync(c => c.Id == id && c.CompanyId == companyId, ct) ?? throw new NotFoundException("Variance comment", id);
}
