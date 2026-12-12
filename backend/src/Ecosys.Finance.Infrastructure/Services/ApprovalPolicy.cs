using Ecosys.Finance.Domain.Approvals;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services;

public sealed record SetApprovalLimitRequest(string UserId, ApprovalDocumentType DocumentType, decimal MaxAmount);

public sealed record DelegationRequest(string? DelegatorId, string DelegateId, IReadOnlyList<ApprovalDocumentType>? DocumentTypes,
    DateOnly StartsOn, DateOnly EndsOn, string? Reason);

/// <summary>Approval limits by user and document type, in base currency, and delegations of them.</summary>
public sealed class ApprovalPolicy(
    FinanceDbContext db,
    CompanyContext companies,
    TimeProvider clock,
    Tenancy.ICurrentUser currentUser,
    Messaging.Notifier notifier)
{
    /// <summary>
    /// With no limits configured for the document type, the approve permission alone suffices.
    /// Once any limit exists, the approver needs one at least the document's value.
    /// </summary>
    /// <remarks>
    /// When the approver's own limit is not enough, an active delegation from someone whose limit is enough lets them
    /// approve; the approval is then recorded as made on that person's behalf, saved with the caller's changes.
    /// </remarks>
    public async Task EnsureCanApproveAsync(Guid companyId, ApprovalDocumentType type, string userId, decimal baseAmount, string currency,
        CancellationToken ct, Guid? documentId = null)
    {
        var limits = await db.ApprovalLimits.AsNoTracking()
            .Where(l => l.CompanyId == companyId && l.DocumentType == type)
            .ToListAsync(ct);
        if (limits.Count == 0) return;

        var mine = limits.FirstOrDefault(l => string.Equals(l.UserId, userId, StringComparison.OrdinalIgnoreCase));
        if (mine is not null && baseAmount <= mine.MaxAmount) return;

        var today = BusinessDate.Today(clock);
        var lowered = userId.ToLowerInvariant();
        var delegations = (await db.ApprovalDelegations.AsNoTracking()
                .Where(d => d.CompanyId == companyId && d.DelegateId.ToLower() == lowered && d.RevokedAt == null && d.StartsOn <= today && d.EndsOn >= today)
                .ToListAsync(ct))
            .Where(d => d.Covers(type, today));
        var cover = delegations
            .Select(d => (Delegation: d, Limit: limits.FirstOrDefault(l => string.Equals(l.UserId, d.DelegatorId, StringComparison.OrdinalIgnoreCase))))
            .Where(x => x.Limit is not null && baseAmount <= x.Limit.MaxAmount)
            .OrderBy(x => x.Limit!.MaxAmount)
            .FirstOrDefault();
        if (cover.Delegation is { } delegation)
        {
            db.DelegatedApprovals.Add(new DelegatedApproval(companyId, delegation.Id, type, documentId, baseAmount, userId, delegation.DelegatorId, clock.GetUtcNow()));
            return;
        }

        if (mine is null)
            throw new DomainException("approval_limit", $"You have no approval limit for {type} documents.");
        throw new DomainException("approval_limit", $"The amount {baseAmount:N2} {currency} exceeds your approval limit of {mine.MaxAmount:N2} {currency}.");
    }

    public async Task<List<ApprovalDelegation>> DelegationsAsync(Guid companyId, bool activeOnly, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var query = db.ApprovalDelegations.AsNoTracking().Where(d => d.CompanyId == companyId);
        if (activeOnly)
        {
            var today = BusinessDate.Today(clock);
            query = query.Where(d => d.RevokedAt == null && d.EndsOn >= today);
        }
        return await query.OrderByDescending(d => d.StartsOn).Take(500).ToListAsync(ct);
    }

    /// <summary>Users delegate their own authority; a setup manager may record a delegation for anyone.</summary>
    public async Task<ApprovalDelegation> DelegateAsync(Guid companyId, DelegationRequest request, bool canManageOthers, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var delegator = string.IsNullOrWhiteSpace(request.DelegatorId) ? currentUser.UserId : request.DelegatorId.Trim();
        if (!canManageOthers && !string.Equals(delegator, currentUser.UserId, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Only a setup manager can delegate another user's approvals.");
        var types = request.DocumentTypes ?? [];
        var lowered = delegator.ToLowerInvariant();
        var limited = await db.ApprovalLimits.Where(l => l.CompanyId == companyId && l.UserId.ToLower() == lowered)
            .Select(l => l.DocumentType).ToListAsync(ct);
        if (limited.Count == 0)
            throw new DomainException("no_authority", $"{delegator} has no approval limits to delegate.");
        if (types.Except(limited).Any())
            throw new DomainException("no_authority", $"{delegator} has no approval limit for {string.Join(", ", types.Except(limited))}.");

        var delegation = ApprovalDelegation.Create(companyId, delegator, request.DelegateId, types, request.StartsOn, request.EndsOn,
            request.Reason, currentUser.UserId, BusinessDate.Today(clock), clock.GetUtcNow());
        db.ApprovalDelegations.Add(delegation);
        notifier.ToUser(companyId, delegation.DelegateId, "Approvals", $"You are covering approvals for {delegation.DelegatorId}",
            $"From {delegation.StartsOn:dd MMM yyyy} to {delegation.EndsOn:dd MMM yyyy}.", "/settings/delegations");
        await db.SaveChangesAsync(ct);
        return delegation;
    }

    public async Task<ApprovalDelegation> RevokeAsync(Guid companyId, Guid delegationId, bool canManageOthers, CancellationToken ct)
    {
        var delegation = await db.ApprovalDelegations.SingleOrDefaultAsync(d => d.Id == delegationId && d.CompanyId == companyId, ct)
            ?? throw new NotFoundException("Delegation", delegationId);
        var me = currentUser.UserId;
        if (!canManageOthers && !string.Equals(delegation.DelegatorId, me, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(delegation.DelegateId, me, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Only the delegator, the delegate or a setup manager can revoke a delegation.");
        delegation.Revoke(me, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return delegation;
    }

    public async Task<List<DelegatedApproval>> DelegatedApprovalsAsync(Guid companyId, Guid? delegationId, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var query = db.DelegatedApprovals.AsNoTracking().Where(a => a.CompanyId == companyId);
        if (delegationId is { } id) query = query.Where(a => a.DelegationId == id);
        return await query.OrderByDescending(a => a.ApprovedAt).Take(500).ToListAsync(ct);
    }

    public async Task<List<ApprovalLimit>> ListAsync(Guid companyId, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        return await db.ApprovalLimits.AsNoTracking().Where(l => l.CompanyId == companyId)
            .OrderBy(l => l.DocumentType).ThenBy(l => l.UserId).ToListAsync(ct);
    }

    public async Task<ApprovalLimit> SetAsync(Guid companyId, SetApprovalLimitRequest request, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var existing = await db.ApprovalLimits.SingleOrDefaultAsync(l =>
            l.CompanyId == companyId && l.DocumentType == request.DocumentType && l.UserId == request.UserId, ct);
        if (existing is null)
        {
            existing = ApprovalLimit.Create(companyId, request.UserId, request.DocumentType, request.MaxAmount);
            db.ApprovalLimits.Add(existing);
        }
        else
        {
            existing.Change(request.MaxAmount);
        }
        await db.SaveChangesAsync(ct);
        return existing;
    }

    public async Task RemoveAsync(Guid companyId, Guid limitId, CancellationToken ct)
    {
        var limit = await db.ApprovalLimits.SingleOrDefaultAsync(l => l.Id == limitId && l.CompanyId == companyId, ct)
            ?? throw new NotFoundException("Approval limit", limitId);
        db.ApprovalLimits.Remove(limit);
        await db.SaveChangesAsync(ct);
    }
}
