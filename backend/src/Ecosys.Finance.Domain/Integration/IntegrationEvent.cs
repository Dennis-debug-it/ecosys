using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Integration;

public enum IntegrationEventStatus
{
    /// <summary>Received; not yet processed, or waiting to be retried.</summary>
    Pending,
    Posted,

    /// <summary>Could not be posted; needs attention (a missing account mapping, a closed period).</summary>
    Failed,

    /// <summary>Nothing to post, or set aside by a person with a reason.</summary>
    Ignored,

    /// <summary>
    /// Handled by a typed adapter that created or updated a record instead of posting a journal: a customer, a supplier,
    /// a project or work order, or a draft invoice or bill that then follows the normal approval.
    /// </summary>
    Applied,
}

/// <summary>
/// A business event received from another Ecosys product or a third party, kept exactly as received. Each source's
/// event id is accepted once: a repeat with the same content is acknowledged, with different content refused.
/// </summary>
public sealed class IntegrationEvent : ITenantOwned
{
    public const int MaxAttempts = 6;
    public const int MaxPayloadBytes = 256 * 1024;

    private IntegrationEvent() { }

    public static IntegrationEvent Receive(Guid companyId, string source, string eventId, string eventType, DateTimeOffset? occurredAt,
        string payload, string payloadHash, DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid(),
        CompanyId = companyId,
        Source = Guard.Required(source, "Source", 50).ToLowerInvariant(),
        EventId = Guard.Required(eventId, "Event id", 200),
        EventType = Guard.Required(eventType, "Event type", 100),
        OccurredAt = occurredAt,
        Payload = payload,
        PayloadHash = payloadHash,
        Status = IntegrationEventStatus.Pending,
        ReceivedAt = now,
        NextAttemptAt = now,
    };

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public string Source { get; private set; } = null!;
    public string EventId { get; private set; } = null!;
    public string EventType { get; private set; } = null!;
    public DateTimeOffset? OccurredAt { get; private set; }
    public string Payload { get; private set; } = null!;
    public string PayloadHash { get; private set; } = null!;
    public IntegrationEventStatus Status { get; private set; }
    public int Attempts { get; private set; }
    public string? LastError { get; private set; }
    public string? ErrorCode { get; private set; }
    public DateTimeOffset ReceivedAt { get; private set; }
    public DateTimeOffset? NextAttemptAt { get; private set; }
    public DateTimeOffset? ProcessedAt { get; private set; }
    public Guid? JournalEntryId { get; private set; }

    /// <summary>What an adapter created or updated: Customer, Supplier, Project, SalesInvoice, PurchaseBill.</summary>
    public string? TargetType { get; private set; }

    public Guid? TargetId { get; private set; }
    public string? IgnoredBy { get; private set; }
    public string? IgnoreReason { get; private set; }
    public uint Version { get; private set; }

    /// <summary>For data subject erasure: the event stays as a record of what arrived (and its hash still stops replays), without its content.</summary>
    public void RedactPayload() => Payload = "{}";

    public void MarkPosted(Guid journalId, DateTimeOffset now)
    {
        Attempts++;
        Status = IntegrationEventStatus.Posted;
        JournalEntryId = journalId;
        ProcessedAt = now;
        NextAttemptAt = null;
        LastError = null;
        ErrorCode = null;
    }

    /// <summary>A typed adapter created or updated a record. A journal is set when the adapter also posted.</summary>
    public void MarkApplied(string targetType, Guid targetId, Guid? journalId, DateTimeOffset now)
    {
        Attempts++;
        Status = journalId is null ? IntegrationEventStatus.Applied : IntegrationEventStatus.Posted;
        TargetType = Guard.Required(targetType, "Target type", 50);
        TargetId = targetId;
        JournalEntryId = journalId;
        ProcessedAt = now;
        NextAttemptAt = null;
        LastError = null;
        ErrorCode = null;
    }

    /// <summary>Records a failure. It is retried automatically with backoff, then waits for a person.</summary>
    public void MarkFailed(string code, string message, DateTimeOffset now)
    {
        Attempts++;
        Status = IntegrationEventStatus.Failed;
        ErrorCode = code;
        LastError = message.Length > 1000 ? message[..1000] : message;
        NextAttemptAt = Attempts >= MaxAttempts ? null : now.AddMinutes(5 * Math.Pow(2, Attempts - 1));
    }

    public void Ignore(string userId, string reason, DateTimeOffset now)
    {
        if (Status == IntegrationEventStatus.Posted) throw new DomainException("event_posted", "The event is already posted; reverse its journal instead.");
        if (Status == IntegrationEventStatus.Applied) throw new DomainException("event_applied", "The event has already been applied; change the record it created instead.");
        Status = IntegrationEventStatus.Ignored;
        IgnoredBy = userId;
        IgnoreReason = Guard.Required(reason, "Reason", 500);
        ProcessedAt = now;
        NextAttemptAt = null;
    }

    /// <summary>Informational events with nothing to post.</summary>
    public void MarkNothingToPost(DateTimeOffset now)
    {
        Attempts++;
        Status = IntegrationEventStatus.Ignored;
        IgnoreReason = "No lines: nothing to post.";
        ProcessedAt = now;
        NextAttemptAt = null;
    }

    public void EnsureCanRetry()
    {
        if (Status is not (IntegrationEventStatus.Failed or IntegrationEventStatus.Pending or IntegrationEventStatus.Ignored))
            throw new DomainException("event_posted", "The event is already posted.");
    }
}

/// <summary>
/// Maps an account key used by a source system (for example "pos.cash" or "payroll.salaries") to this company's account,
/// so other products need not know the chart of accounts.
/// </summary>
public sealed class IntegrationAccountMap : ITenantOwned
{
    private IntegrationAccountMap() { }

    public IntegrationAccountMap(Guid companyId, string source, string key, Guid accountId)
    {
        Id = Guid.NewGuid();
        CompanyId = companyId;
        Source = Guard.Required(source, "Source", 50).ToLowerInvariant();
        Key = Guard.Required(key, "Key", 100);
        AccountId = accountId;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public string Source { get; private set; } = null!;
    public string Key { get; private set; } = null!;
    public Guid AccountId { get; private set; }

    public void Remap(Guid accountId) => AccountId = accountId;
}
