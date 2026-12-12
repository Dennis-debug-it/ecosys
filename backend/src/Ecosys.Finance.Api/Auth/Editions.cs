using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;

namespace Ecosys.Finance.Api.Auth;

/// <summary>Ecosys Finance editions, each including everything in the ones before it.</summary>
public enum Edition
{
    Essentials = 0,
    Professional = 1,
    Enterprise = 2,
}

public sealed class EntitlementOptions
{
    public const string Section = "Entitlements";

    /// <summary>The edition of a token that carries none. Essentials unless configured.</summary>
    public Edition DefaultEdition { get; set; } = Edition.Essentials;
}

/// <summary>
/// The tenant's edition comes from its Ecosys subscription, carried in the access token issued by Ecosys
/// authentication, so billing has one source and an upgrade applies at the next token renewal.
/// </summary>
public static class Entitlements
{
    public const string ClaimType = "ecosys_edition";

    public static readonly IReadOnlyDictionary<Edition, string[]> Features = new Dictionary<Edition, string[]>
    {
        [Edition.Essentials] =
        [
            "ledger", "receivables", "payables", "banking", "mpesa", "etims", "tax-reports", "recurring", "revaluation", "exports",
            "attachments", "approvals", "migration", "suggestions",
        ],
        [Edition.Professional] = ["dimensions", "budgets", "fixed-assets", "expense-claims", "project-accounting", "variance-analysis", "assistant"],
        [Edition.Enterprise] = ["intercompany", "consolidation", "integration-inbox", "intelligence"],
    };

    public static Edition Of(ClaimsPrincipal user, Edition fallback) =>
        Enum.TryParse<Edition>(user.FindFirstValue(ClaimType), ignoreCase: true, out var edition) && Enum.IsDefined(edition) ? edition : fallback;

    public static IEnumerable<string> FeaturesOf(Edition edition) =>
        Features.Where(f => f.Key <= edition).SelectMany(f => f.Value);
}

/// <summary>Refuses the request with 403 "edition_required" when the tenant's edition does not include the feature.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class RequiresEditionAttribute(Edition edition) : Attribute, IAuthorizationFilter
{
    public Edition Edition { get; } = edition;

    public void OnAuthorization(AuthorizationFilterContext context)
    {
        // Unauthenticated requests are left to authentication, which answers 401.
        if (context.HttpContext.User.Identity?.IsAuthenticated != true) return;
        var options = context.HttpContext.RequestServices.GetRequiredService<IOptions<EntitlementOptions>>().Value;
        var current = Entitlements.Of(context.HttpContext.User, options.DefaultEdition);
        if (current >= Edition) return;
        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status403Forbidden,
            Title = "Not in your edition",
            Detail = $"This needs Ecosys Finance {Edition}; your organisation has {current}.",
            Type = "urn:ecosys:finance:problem:edition_required",
            Extensions = { ["code"] = "edition_required", ["required"] = Edition.ToString(), ["current"] = current.ToString() },
        };
        context.Result = new ObjectResult(problem) { StatusCode = StatusCodes.Status403Forbidden, ContentTypes = { "application/problem+json" } };
    }
}

public sealed record EntitlementsResponse(Edition Edition, IReadOnlyList<string> Features);

[ApiController]
[Route("api/v1/entitlements")]
public sealed class EntitlementsController(IOptions<EntitlementOptions> options) : ControllerBase
{
    /// <summary>The signed-in tenant's edition and the features it includes, so the web app can show what is available.</summary>
    [HttpGet]
    [Microsoft.AspNetCore.Authorization.Authorize]
    public EntitlementsResponse Get()
    {
        var edition = Entitlements.Of(User, options.Value.DefaultEdition);
        return new EntitlementsResponse(edition, Entitlements.FeaturesOf(edition).ToList());
    }
}
