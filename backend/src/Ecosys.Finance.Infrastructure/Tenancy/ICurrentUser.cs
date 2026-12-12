namespace Ecosys.Finance.Infrastructure.Tenancy;

/// <summary>Who is acting, and in which tenant. Every query and every write is scoped to <see cref="TenantId"/>.</summary>
public interface ICurrentUser
{
    /// <summary>The current tenant. Throws when there is none.</summary>
    Guid TenantId { get; }

    /// <summary>The current tenant, or null when the request has none (anonymous endpoints, migrations).</summary>
    Guid? TenantIdOrNull { get; }

    string UserId { get; }

    /// <summary>The user's roles from the identity provider, used for role approval limits. Empty when none are known.</summary>
    IReadOnlyCollection<string> Roles => [];
}

/// <summary>A fixed identity for migrations, seeding and background jobs that act for one tenant.</summary>
public sealed class SystemUser(Guid tenantId, string userId = "system") : ICurrentUser
{
    public Guid TenantId { get; } = tenantId;
    public Guid? TenantIdOrNull => TenantId == Guid.Empty ? null : TenantId;
    public string UserId { get; } = userId;
}
