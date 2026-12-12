using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Ecosys.Finance.Infrastructure.Services.Scheduling;

/// <summary>Work done on a timetable rather than on request. Each run is for one tenant, already entered.</summary>
public interface IScheduledJob
{
    string Name { get; }

    /// <summary>Does whatever is due. Must be safe to run again at any time: every step is idempotent.</summary>
    Task RunAsync(CancellationToken ct);
}

/// <summary>
/// Runs every scheduled job for every tenant on the scheduler roster, every minute.
/// Each job and tenant gets its own scope, so one failure does not stop the others.
/// </summary>
public sealed class SchedulerService(IServiceScopeFactory scopes, ILogger<SchedulerService> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    public const string UserId = "scheduler";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await RunOnceAsync(scopes, logger, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Scheduler pass failed.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public static async Task RunOnceAsync(IServiceScopeFactory scopes, ILogger logger, CancellationToken ct)
    {
        List<Guid> tenants;
        List<string> jobNames;
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FinanceDbContext>();
            tenants = await db.JobTenants.AsNoTracking().Where(j => j.Job == JobTenant.Scheduler).Select(j => j.TenantId).ToListAsync(ct);
            jobNames = scope.ServiceProvider.GetServices<IScheduledJob>().Select(j => j.Name).ToList();
        }

        foreach (var tenant in tenants)
        foreach (var name in jobNames)
        {
            using var scope = scopes.CreateScope();
            scope.ServiceProvider.GetRequiredService<TenantScope>().Enter(tenant, UserId);
            var job = scope.ServiceProvider.GetServices<IScheduledJob>().Single(j => j.Name == name);
            try
            {
                await job.RunAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Scheduled job {Job} failed for tenant {Tenant}.", name, tenant);
            }
        }
    }
}
