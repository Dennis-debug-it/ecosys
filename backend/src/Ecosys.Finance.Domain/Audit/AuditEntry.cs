using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Audit;

/// <summary>Append-only record of every change to financial data. Written automatically on save.</summary>
public sealed class AuditEntry : ITenantOwned
{
    private AuditEntry() { }

    public static AuditEntry Create(string entityType, string entityId, string action, string changes, string userId, DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid(),
        EntityType = entityType,
        EntityId = entityId,
        Action = action,
        Changes = changes,
        UserId = userId,
        OccurredAt = now,
    };

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public string EntityType { get; private set; } = null!;
    public string EntityId { get; private set; } = null!;

    /// <summary>Added, Modified or Deleted.</summary>
    public string Action { get; private set; } = null!;

    /// <summary>JSON of changed properties: old and new values.</summary>
    public string Changes { get; private set; } = null!;

    public string UserId { get; private set; } = null!;
    public DateTimeOffset OccurredAt { get; private set; }
}
