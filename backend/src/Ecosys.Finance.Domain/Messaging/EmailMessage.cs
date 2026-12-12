using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Messaging;

public enum EmailStatus
{
    Pending,
    Sent,

    /// <summary>Gave up after repeated failures. A user can retry.</summary>
    Failed,

    Cancelled,
}

/// <summary>A document rendered and attached when the message is sent, for example "invoice" or "statement".</summary>
public sealed record EmailAttachment(string Kind, Guid Id, string FileName, DateOnly? From = null, DateOnly? To = null);

/// <summary>
/// An email waiting in the outbox. It is queued in the same transaction as the work that causes it, and sent afterwards by
/// a background job that retries with backoff, so a mail server outage never loses or blocks business work.
/// </summary>
public sealed class EmailMessage : ITenantOwned
{
    public const int MaxAttempts = 8;

    private EmailMessage() { }

    public static EmailMessage Queue(Guid companyId, string to, string subject, string body, string category, Guid? relatedId,
        IReadOnlyList<EmailAttachment>? attachments, string userId, DateTimeOffset now)
    {
        var address = Guard.Required(to, "Email address", 200).Trim();
        if (!IsEmail(address))
            throw new DomainException("validation", $"'{address}' is not an email address.");
        return new EmailMessage
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            To = address,
            Subject = Guard.Required(subject, "Subject", 300),
            Body = Guard.Required(body, "Body", 20_000),
            Category = Guard.Required(category, "Category", 30),
            RelatedId = relatedId,
            Attachments = [.. attachments ?? []],
            Status = EmailStatus.Pending,
            NextAttemptAt = now,
            CreatedBy = Guard.Required(userId, "User", 100),
            CreatedAt = now,
        };
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public string To { get; private set; } = null!;
    public string Subject { get; private set; } = null!;
    public string Body { get; private set; } = null!;

    /// <summary>What caused the message: Reminder, Statement, Invoice.</summary>
    public string Category { get; private set; } = null!;

    public Guid? RelatedId { get; private set; }
    public List<EmailAttachment> Attachments { get; private set; } = [];
    public EmailStatus Status { get; private set; }
    public int Attempts { get; private set; }
    public DateTimeOffset NextAttemptAt { get; private set; }
    public string? LastError { get; private set; }
    public string CreatedBy { get; private set; } = null!;
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? SentAt { get; private set; }
    public uint Version { get; private set; }

    public void RecordSent(DateTimeOffset now)
    {
        EnsurePending();
        Attempts++;
        Status = EmailStatus.Sent;
        SentAt = now;
        LastError = null;
    }

    /// <summary>Retries after 1, 2, 4 … minutes, then gives up.</summary>
    public void RecordFailure(string error, DateTimeOffset now)
    {
        EnsurePending();
        Attempts++;
        LastError = error.Length <= 1000 ? error : error[..1000];
        if (Attempts >= MaxAttempts) Status = EmailStatus.Failed;
        else NextAttemptAt = now + TimeSpan.FromMinutes(Math.Pow(2, Attempts - 1));
    }

    public void Retry(DateTimeOffset now)
    {
        if (Status is not (EmailStatus.Failed or EmailStatus.Pending))
            throw new ConflictException("email_not_retryable", $"The email is {Status.ToString().ToLowerInvariant()}.");
        Status = EmailStatus.Pending;
        Attempts = 0;
        NextAttemptAt = now;
    }

    /// <summary>For data subject erasure: keeps that a message was sent and when, but not to whom or what it said.</summary>
    public void Redact()
    {
        if (Status == EmailStatus.Pending) Status = EmailStatus.Cancelled;
        To = Erased;
        Subject = Erased;
        Body = Erased;
        Attachments = [];
        LastError = null;
    }

    public const string Erased = "[erased]";

    public void Cancel()
    {
        if (Status is not (EmailStatus.Pending or EmailStatus.Failed))
            throw new ConflictException("email_not_cancellable", $"The email is {Status.ToString().ToLowerInvariant()}.");
        Status = EmailStatus.Cancelled;
    }

    private void EnsurePending()
    {
        if (Status != EmailStatus.Pending)
            throw new ConflictException("email_not_pending", "The email is not waiting to be sent.");
    }

    public static bool IsEmail(string value) =>
        value.Length <= 200 && value.IndexOf('@') is > 0 and var at && at < value.Length - 3 && value.IndexOf('.', at) > at + 1
        && !value.Any(char.IsWhiteSpace) && value.Count(c => c == '@') == 1;
}
