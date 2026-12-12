using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.Tokens;

namespace Ecosys.Finance.Api.Auth;

public sealed class AuthOptions
{
    public const string Section = "Auth";

    /// <summary>OpenID Connect authority of Ecosys authentication. When set, tokens are validated against its keys.</summary>
    public string? Authority { get; set; }

    public string Audience { get; set; } = "ecosys-finance";

    /// <summary>Issuer and symmetric key for development and tests, used only when no authority is set.</summary>
    public string Issuer { get; set; } = "ecosys-dev";

    public string? SigningKey { get; set; }

    /// <summary>Privileged permissions need a multi-factor sign-in ("amr" claim). On unless turned off.</summary>
    public bool RequireMfa { get; set; } = true;

    /// <summary>The permissions that count as privileged. Unset: <see cref="MultiFactor.DefaultPrivileged"/>.</summary>
    public string[]? MfaPermissions { get; set; }

    /// <summary>"amr" values that show a multi-factor sign-in. Unset: "mfa".</summary>
    public string[]? MfaAmrValues { get; set; }
}

public static class AuthSetup
{
    public static IServiceCollection AddFinanceAuth(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(AuthOptions.Section).Get<AuthOptions>() ?? new AuthOptions();
        services.Configure<AuthOptions>(configuration.GetSection(AuthOptions.Section));

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(jwt =>
        {
            jwt.MapInboundClaims = false;
            jwt.Audience = options.Audience;
            if (!string.IsNullOrWhiteSpace(options.Authority))
            {
                jwt.Authority = options.Authority;
            }
            else
            {
                if (string.IsNullOrWhiteSpace(options.SigningKey) || options.SigningKey.Length < 32)
                    throw new InvalidOperationException("Set Auth:Authority, or Auth:SigningKey (at least 32 characters) for development.");
                jwt.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = options.Issuer,
                    ValidAudience = options.Audience,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(options.SigningKey)),
                    ClockSkew = TimeSpan.FromMinutes(1),
                };
            }
            jwt.TokenValidationParameters.NameClaimType = HttpCurrentUser.SubjectClaim;
        });

        services.AddAuthorization(auth =>
        {
            // Every endpoint needs a signed-in user of a tenant, unless it opts out.
            auth.FallbackPolicy = new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .RequireClaim(HttpCurrentUser.TenantClaim)
                .Build();

            foreach (var permission in Permissions.Every)
            {
                auth.AddPolicy(permission, policy => policy
                    .RequireAuthenticatedUser()
                    .RequireClaim(HttpCurrentUser.TenantClaim)
                    .RequireAssertion(ctx =>
                        ctx.User.HasClaim(Permissions.ClaimType, permission) ||
                        ctx.User.HasClaim(Permissions.ClaimType, Permissions.All))
                    .AddRequirements(new MfaRequirement(permission)));
            }
        });
        services.AddSingleton<IAuthorizationHandler, MfaHandler>();
        services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationMiddlewareResultHandler, MfaResultHandler>();

        return services;
    }
}
