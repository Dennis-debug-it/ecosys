using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Ecosys.Finance.Infrastructure.Services.Banking;

/// <summary>
/// Posts M-Pesa payments that were stored but could not be posted when they arrived (a closed period, a
/// missing setting, a database hiccup). Runs each tenant in its own scope.
/// </summary>
public sealed class MpesaRetryService(IServiceScopeFactory scopes, ILogger<MpesaRetryService> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    /// <summary>Left alone for this long after arrival, so the inline attempt finishes first.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                List<Guid> tenants;
                using (var scope = scopes.CreateScope())
                    tenants = await scope.ServiceProvider.GetRequiredService<MpesaService>().TenantsWithEndpointsAsync(stoppingToken);

                foreach (var tenant in tenants)
                {
                    using var scope = scopes.CreateScope();
                    scope.ServiceProvider.GetRequiredService<TenantScope>().Enter(tenant, "mpesa-retry");
                    var retried = await scope.ServiceProvider.GetRequiredService<MpesaService>().RetryPendingAsync(Grace, stoppingToken);
                    if (retried > 0) logger.LogInformation("Retried {Count} M-Pesa payment(s) for tenant {Tenant}.", retried, tenant);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "M-Pesa retry pass failed.");
            }
        }
    }
}
