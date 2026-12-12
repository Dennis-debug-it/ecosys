using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Ecosys.Finance.Infrastructure.Services.Etims;

/// <summary>Sends queued eTIMS requests every 30 seconds, tenant by tenant.</summary>
public sealed class EtimsOutboxService(IServiceScopeFactory scopes, ILogger<EtimsOutboxService> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                List<Guid> tenants;
                using (var scope = scopes.CreateScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<FinanceDbContext>();
                    tenants = await db.JobTenants.AsNoTracking().Where(j => j.Job == JobTenant.Etims).Select(j => j.TenantId).ToListAsync(stoppingToken);
                }

                foreach (var tenant in tenants)
                {
                    using var scope = scopes.CreateScope();
                    scope.ServiceProvider.GetRequiredService<TenantScope>().Enter(tenant, "etims-outbox");
                    await scope.ServiceProvider.GetRequiredService<EtimsService>().ProcessDueAsync(stoppingToken);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "eTIMS outbox pass failed.");
            }
        }
    }
}
