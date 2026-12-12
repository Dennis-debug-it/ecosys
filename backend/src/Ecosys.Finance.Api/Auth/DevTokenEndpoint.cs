using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Ecosys.Finance.Api.Auth;

/// <summary>
/// Development only: issues a signed token so the API can be tried without Ecosys authentication.
/// Never mapped outside the Development environment.
/// </summary>
public static class DevTokenEndpoint
{
    public sealed record DevTokenRequest(Guid TenantId, string UserId, string[]? Permissions, Edition? Edition = null);

    public static void MapDevTokenEndpoint(this WebApplication app) =>
        app.MapPost("/dev/token", (DevTokenRequest request, IOptions<AuthOptions> options) =>
            Results.Ok(new { access_token = Issue(options.Value, request.TenantId, request.UserId, request.Permissions ?? [Permissions.All], request.Edition ?? Edition.Enterprise) }))
        .AllowAnonymous()
        .ExcludeFromDescription();

    public static string Issue(AuthOptions options, Guid tenantId, string userId, IEnumerable<string> permissions, Edition? edition = null)
    {
        var claims = new List<Claim>
        {
            new(HttpCurrentUser.SubjectClaim, userId),
            new(HttpCurrentUser.TenantClaim, tenantId.ToString()),
        };
        claims.AddRange(permissions.Select(p => new Claim(Permissions.ClaimType, p)));
        if (edition is { } e) claims.Add(new Claim(Entitlements.ClaimType, e.ToString()));

        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = options.Issuer,
            Audience = options.Audience,
            Subject = new ClaimsIdentity(claims),
            Expires = DateTime.UtcNow.AddHours(8),
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(options.SigningKey!)), SecurityAlgorithms.HmacSha256),
        });
    }
}
