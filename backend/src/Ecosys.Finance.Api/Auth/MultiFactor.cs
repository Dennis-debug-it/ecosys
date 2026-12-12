using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Ecosys.Finance.Api.Auth;

/// <summary>
/// Privileged permissions need a token from a multi-factor sign-in (development plan, section 8). Ecosys authentication
/// records how the user signed in in the standard "amr" claim (RFC 8176); "mfa" means more than one factor. A token without
/// it is refused with 403 "mfa_required", so the web app can send the user back to sign in with their second factor.
/// </summary>
public static class MultiFactor
{
    public const string AmrClaim = "amr";
    public const string FailureCode = "mfa_required";

    /// <summary>
    /// Permissions that move money, post or undo postings, change controls, or expose personal data. System postings are left
    /// out: integrations sign in as services, without a person to give a second factor.
    /// </summary>
    public static readonly IReadOnlyList<string> DefaultPrivileged =
    [
        Permissions.SetupManage, Permissions.AccountsManage, Permissions.TaxManage,
        Permissions.JournalsApprove, Permissions.JournalsReverse,
        Permissions.PeriodsClose, Permissions.PeriodsReopen, Permissions.YearEndClose,
        Permissions.ReceivablesCreditOverride, Permissions.PayablesApprove, Permissions.CashReconcile,
        Permissions.MigrationManage, Permissions.RevaluationRun, Permissions.BudgetsApprove, Permissions.ClaimsFinance,
        Permissions.IntegrationManage, Permissions.IntercompanyManage, Permissions.ConsolidationManage,
        Permissions.AllocationsManage, Permissions.PrivacyManage,
    ];

    public static bool IsPrivileged(AuthOptions options, string permission) =>
        options.RequireMfa && (options.MfaPermissions ?? DefaultPrivileged).Contains(permission, StringComparer.Ordinal);

    public static bool SignedInWithMfa(AuthOptions options, System.Security.Claims.ClaimsPrincipal user) =>
        user.FindAll(AmrClaim).Any(c => (options.MfaAmrValues ?? ["mfa"]).Contains(c.Value, StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// For permission checks made in code rather than by an endpoint's policy: false without the permission; refused with
    /// "mfa_required" when the permission is privileged and the sign-in had one factor.
    /// </summary>
    public static bool Has(HttpContext context, string permission)
    {
        if (!Permissions.Has(context.User, permission)) return false;
        var options = context.RequestServices.GetRequiredService<IOptions<AuthOptions>>().Value;
        if (IsPrivileged(options, permission) && !SignedInWithMfa(options, context.User))
            throw new MfaRequiredException();
        return true;
    }
}

public sealed class MfaRequiredException()
    : UnauthorizedAccessException("This action needs a sign-in with a second factor. Sign in again with your authenticator, then retry.");

/// <summary>The token must show a multi-factor sign-in.</summary>
public sealed class MfaRequirement(string permission) : IAuthorizationRequirement
{
    public string Permission { get; } = permission;
}

public sealed class MfaHandler(IOptions<AuthOptions> options) : AuthorizationHandler<MfaRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, MfaRequirement requirement)
    {
        // A user without the permission is refused by the permission check; this check speaks only to those who have it.
        if (!MultiFactor.IsPrivileged(options.Value, requirement.Permission)
            || !Permissions.Has(context.User, requirement.Permission)
            || MultiFactor.SignedInWithMfa(options.Value, context.User))
            context.Succeed(requirement);
        else
            context.Fail(new AuthorizationFailureReason(this, MultiFactor.FailureCode));
        return Task.CompletedTask;
    }
}

/// <summary>Answers a refusal for want of a second factor with a problem the web app can act on; other refusals as usual.</summary>
public sealed class MfaResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler fallback = new();

    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult result)
    {
        if (result.Forbidden && result.AuthorizationFailure?.FailureReasons.Any(r => r.Message == MultiFactor.FailureCode) == true)
        {
            var problem = new ProblemDetails
            {
                Status = StatusCodes.Status403Forbidden,
                Title = "Second factor needed",
                Detail = "This action needs a sign-in with a second factor. Sign in again with your authenticator, then retry.",
                Type = "urn:ecosys:finance:problem:" + MultiFactor.FailureCode,
                Extensions = { ["code"] = MultiFactor.FailureCode },
            };
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(problem, (System.Text.Json.JsonSerializerOptions?)null, "application/problem+json");
            return;
        }
        await fallback.HandleAsync(next, context, policy, result);
    }
}
