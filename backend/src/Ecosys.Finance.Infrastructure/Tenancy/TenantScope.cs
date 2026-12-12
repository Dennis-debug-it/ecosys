namespace Ecosys.Finance.Infrastructure.Tenancy;

/// <summary>
/// Sets the tenant for work that arrives without a user token: M-Pesa callbacks and background jobs.
/// Only server code that has already proved which tenant the work belongs to may enter a scope.
/// </summary>
public sealed class TenantScope
{
    public Guid? TenantId { get; private set; }
    public string? UserId { get; private set; }

    public void Enter(Guid tenantId, string userId)
    {
        if (TenantId is { } current && current != tenantId)
            throw new InvalidOperationException("This request already acts for another tenant.");
        TenantId = tenantId;
        UserId = userId;
    }
}
