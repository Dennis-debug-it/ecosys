using System.Globalization;
using System.Threading.RateLimiting;
using Ecosys.Finance.Api.Auth;
using Microsoft.AspNetCore.RateLimiting;

namespace Ecosys.Finance.Api;

/// <summary>Limits, per minute, for <see cref="RateLimits"/>. Zero switches a limit off.</summary>
public sealed class RateLimitOptions
{
    public const string Section = "RateLimiting";

    public bool Enabled { get; set; } = true;

    /// <summary>Requests a minute for one user of one tenant (people and integrations alike).</summary>
    public int PerUserPerMinute { get; set; } = 600;

    /// <summary>Requests a minute for a whole tenant, across all its users, so one tenant cannot starve the others.</summary>
    public int PerTenantPerMinute { get; set; } = 3000;

    /// <summary>Anonymous requests a minute from one address (M-Pesa callbacks, health checks).</summary>
    public int AnonymousPerMinute { get; set; } = 300;

    /// <summary>Heavy requests a minute for one user: PDF and Excel exports, imports, consolidation, AI questions.</summary>
    public int HeavyPerUserPerMinute { get; set; } = 30;
}

/// <summary>
/// API rate limits: a token bucket per user and another per tenant, a fixed window per address for anonymous calls,
/// and a tighter bucket for expensive endpoints (<see cref="Heavy"/>). Refusals are 429 problem responses with
/// Retry-After, so well-behaved clients back off.
/// </summary>
public static class RateLimits
{
    public const string Heavy = "heavy";

    public static IServiceCollection AddFinanceRateLimits(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(RateLimitOptions.Section).Get<RateLimitOptions>() ?? new RateLimitOptions();
        services.AddRateLimiter(limiter =>
        {
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            limiter.OnRejected = async (context, ct) =>
            {
                var retryAfter = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) ? wait : TimeSpan.FromSeconds(60);
                var seconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
                context.HttpContext.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
                await Results.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: "Too many requests. Try again shortly.",
                        type: "urn:ecosys:finance:problem:rate_limited", detail: $"Retry after {seconds} seconds.",
                        extensions: new Dictionary<string, object?> { ["code"] = "rate_limited" })
                    .ExecuteAsync(context.HttpContext);
            };
            if (!options.Enabled)
            {
                limiter.AddPolicy(Heavy, _ => RateLimitPartition.GetNoLimiter("off"));
                return;
            }

            limiter.GlobalLimiter = PartitionedRateLimiter.CreateChained(
                PartitionedRateLimiter.Create<HttpContext, string>(http =>
                {
                    var (tenant, user) = Identity(http);
                    if (tenant is null)
                        return Fixed($"anon:{http.Connection.RemoteIpAddress}", options.AnonymousPerMinute);
                    return Bucket($"user:{tenant}:{user}", options.PerUserPerMinute);
                }),
                PartitionedRateLimiter.Create<HttpContext, string>(http =>
                {
                    var (tenant, _) = Identity(http);
                    return tenant is null ? RateLimitPartition.GetNoLimiter("anon") : Bucket($"tenant:{tenant}", options.PerTenantPerMinute);
                }));

            limiter.AddPolicy(Heavy, http =>
            {
                var (tenant, user) = Identity(http);
                return Bucket($"heavy:{tenant}:{user ?? http.Connection.RemoteIpAddress?.ToString()}", options.HeavyPerUserPerMinute);
            });
        });
        return services;
    }

    private static (string? Tenant, string? User) Identity(HttpContext http) =>
        (http.User.FindFirst(HttpCurrentUser.TenantClaim)?.Value, http.User.FindFirst(HttpCurrentUser.SubjectClaim)?.Value);

    private static RateLimitPartition<string> Bucket(string key, int perMinute) =>
        perMinute <= 0
            ? RateLimitPartition.GetNoLimiter(key)
            : RateLimitPartition.GetTokenBucketLimiter(key, _ => new TokenBucketRateLimiterOptions
            {
                TokenLimit = perMinute,
                TokensPerPeriod = Math.Max(1, perMinute / 6),
                ReplenishmentPeriod = TimeSpan.FromSeconds(10),
                QueueLimit = 0,
                AutoReplenishment = true,
            });

    private static RateLimitPartition<string> Fixed(string key, int perMinute) =>
        perMinute <= 0
            ? RateLimitPartition.GetNoLimiter(key)
            : RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = perMinute,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            });
}
