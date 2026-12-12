namespace Ecosys.Finance.Infrastructure.Persistence;

/// <summary>
/// Which tenants a background job must visit. Background jobs start without a tenant, and row-level security
/// hides every tenant table from them, so this small table (no tenant policy, no financial data) lists them.
/// </summary>
public sealed class JobTenant
{
    public const string Etims = "etims";

    /// <summary>Scheduled work: recurring journals and invoices, reminders, depreciation.</summary>
    public const string Scheduler = "scheduler";

    private JobTenant() { }

    public JobTenant(string job, Guid tenantId)
    {
        Job = job;
        TenantId = tenantId;
    }

    public string Job { get; private set; } = null!;
    public Guid TenantId { get; private set; }

    /// <summary>Adds the tenant to a job's roster, once. Saved with the caller's next SaveChanges.</summary>
    public static async Task EnsureAsync(FinanceDbContext db, string job, Guid tenantId, CancellationToken ct)
    {
        if (db.JobTenants.Local.Any(j => j.Job == job && j.TenantId == tenantId)) return;
        if (!await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AnyAsync(db.JobTenants, j => j.Job == job && j.TenantId == tenantId, ct))
            db.JobTenants.Add(new JobTenant(job, tenantId));
    }
}
