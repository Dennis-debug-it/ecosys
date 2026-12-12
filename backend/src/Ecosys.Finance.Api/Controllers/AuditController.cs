using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Api.Controllers;

[ApiController]
[Route("api/v1/audit")]
public sealed class AuditController(FinanceDbContext db) : ControllerBase
{
    /// <summary>Audit history for the tenant, newest first. Filter by entity type (for example JournalEntry) and id.</summary>
    [HttpGet]
    [Authorize(Permissions.AuditView)]
    public async Task<IEnumerable<AuditEntryResponse>> List(
        [FromQuery] string? entityType,
        [FromQuery] string? entityId,
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        [FromQuery] int take = 100,
        CancellationToken ct = default)
    {
        var query = db.AuditEntries.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(entityType)) query = query.Where(a => a.EntityType == entityType);
        if (!string.IsNullOrWhiteSpace(entityId)) query = query.Where(a => a.EntityId == entityId);
        if (from is { } f) query = query.Where(a => a.OccurredAt >= f);
        if (to is { } t) query = query.Where(a => a.OccurredAt <= t);

        var entries = await query.OrderByDescending(a => a.OccurredAt).Take(Math.Clamp(take, 1, 1000)).ToListAsync(ct);
        return entries.Select(AuditEntryResponse.From);
    }
}
