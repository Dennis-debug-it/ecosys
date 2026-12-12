using Ecosys.Finance.Infrastructure.Tenancy;

namespace Ecosys.Finance.Api.Auth;

/// <summary>
/// Reads the tenant and user from the access token, unless server code has entered a <see cref="TenantScope"/>
/// (M-Pesa callbacks, background jobs). Requests without either are refused.
/// </summary>
public sealed class HttpCurrentUser(IHttpContextAccessor accessor, TenantScope scope) : ICurrentUser
{
    public const string TenantClaim = "tenant_id";
    public const string SubjectClaim = "sub";

    public Guid TenantId =>
        TenantIdOrNull ?? throw new UnauthorizedAccessException("The access token carries no valid tenant.");

    public Guid? TenantIdOrNull => scope.TenantId ??
        (Guid.TryParse(accessor.HttpContext?.User.FindFirst(TenantClaim)?.Value, out var id) && id != Guid.Empty ? id : null);

    public string UserId => scope.UserId ??
        accessor.HttpContext?.User.FindFirst(SubjectClaim)?.Value
        ?? throw new UnauthorizedAccessException("The access token carries no subject.");
}
